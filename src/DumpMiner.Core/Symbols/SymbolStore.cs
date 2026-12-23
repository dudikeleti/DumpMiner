// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using DumpMiner.Native;

namespace DumpMiner.Symbols;

/// <summary>Where symbol files come from and where they are kept.</summary>
public sealed record SymbolStoreOptions
{
    /// <summary>Gets Microsoft's public symbol server, which hosts the DACs and binaries of every released .NET runtime.</summary>
    public static Uri MicrosoftSymbolServer { get; } = new("https://msdl.microsoft.com/download/symbols/");

    /// <summary>Gets the symbol servers to query, in order. HTTPS is required, except for a server on this machine.</summary>
    public IReadOnlyList<Uri> Servers { get; init; } = [MicrosoftSymbolServer];

    /// <summary>Gets the cache directory; <see langword="null"/> selects <see cref="DefaultCacheDirectory"/>.</summary>
    public string? CacheDirectory { get; init; }

    /// <summary>Gets a value indicating whether only the cache is used, with no network access at all.</summary>
    public bool Offline { get; init; }

    /// <summary>Gets the largest file that is downloaded.</summary>
    internal long MaxFileBytes { get; init; } = 512L * 1024 * 1024;

    /// <summary>Gets the time one download may take, from request to the last byte, with its second try.</summary>
    internal TimeSpan DownloadTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Gets the pause before a download that failed in a way that may pass is tried a second time.</summary>
    internal TimeSpan PauseBeforeSecondTry { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Returns the per-user default cache directory.</summary>
    public static string DefaultCacheDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "DumpMiner", "symbols");

    /// <summary>Returns why <paramref name="server"/> cannot be used as a symbol server, or <see langword="null"/> when it can.</summary>
    public static string? ValidateServer(Uri server)
    {
        ArgumentNullException.ThrowIfNull(server);
        if (!server.IsAbsoluteUri)
        {
            return "A symbol server must be an absolute HTTPS URI.";
        }

        string shown = server.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped);
        if (server.UserInfo.Length > 0)
        {
            return $"Symbol server '{shown}' must not have a user name or password in its URI.";
        }

        return server.Scheme == Uri.UriSchemeHttps || (server.Scheme == Uri.UriSchemeHttp && server.IsLoopback)
            ? null
            : $"Symbol server '{shown}' must be an absolute HTTPS URI (plain HTTP only on this machine).";
    }
}

/// <summary>Outcome of a <see cref="SymbolStore.Fetch"/>.</summary>
public enum SymbolFetchStatus
{
    /// <summary>The file was in the cache and passed the check.</summary>
    Cached,

    /// <summary>The file was downloaded, passed the check and was added to the cache.</summary>
    Downloaded,

    /// <summary>No server has the file.</summary>
    NotFound,

    /// <summary>The file is not in the cache and no server may be queried for it (offline, no server configured, or only the cache was asked).</summary>
    NotCachedOffline,

    /// <summary>
    /// A server could not be reached, refused the request, or sent a file that failed the check; or the cached file
    /// could not be trusted or replaced.
    /// </summary>
    Failed,
}

/// <summary>Result of a <see cref="SymbolStore.Fetch"/>.</summary>
/// <param name="Key">The requested key.</param>
/// <param name="Status">What happened.</param>
/// <param name="Path">Full path of the verified file in the cache, or <see langword="null"/> when there is none.</param>
/// <param name="Notes">What was tried and why it failed, for diagnostics.</param>
public sealed record SymbolFetchResult(SymbolKey Key, SymbolFetchStatus Status, string? Path, IReadOnlyList<string> Notes);

/// <summary>Checks a candidate file before it is used.</summary>
/// <param name="path">Full path of the candidate.</param>
/// <returns>Why the file must not be used, or <see langword="null"/> when it is acceptable.</returns>
public delegate string? SymbolFileCheck(string path);

/// <summary>A file on a server, read in parts.</summary>
internal interface IServerFile
{
    /// <summary>Gets the file's size.</summary>
    long Length { get; }

    /// <summary>Reads <paramref name="count"/> bytes at <paramref name="offset"/>.</summary>
    /// <exception cref="InvalidDataException">The server sent other bytes than those asked for.</exception>
    byte[] Read(long offset, int count);
}

/// <summary>Writes the file to keep from the parts of a server's file that it reads.</summary>
/// <exception cref="InvalidDataException">The server's file is not of the expected kind.</exception>
internal delegate void SymbolFileParts(IServerFile file, Stream destination);

/// <summary>
/// Fetches files such as DACs and module images from symbol servers into a local cache.
/// </summary>
/// <remarks>
/// A file enters the cache only after it has been downloaded completely and has passed the caller's check, so an
/// interrupted or rejected download never leaves a file that a later run would trust. Cached files are checked
/// again on every use. Processes that share a cache take turns to write to it, so that one of them downloads a file for
/// all, and a file in use is never replaced: Windows lets nobody open a file while another process puts it in place. The
/// API is synchronous because its callers (ClrMD's file locator and DAC loading) are.
/// </remarks>
public sealed class SymbolStore : IDisposable
{
    private const int CopyBufferSize = 81920;

    // What FetchParts reads of one file, in all. The .NET runtime's largest debug file needs about 2 MB.
    private const long MaxPartBytes = 64L * 1024 * 1024;

    // How many files of the cache can be written at a time. Which one of the locks a file has follows from its key.
    private const uint Locks = 64;

    private static readonly FileStreamOptions TempFileOptions = UserOnlyFile(FileMode.CreateNew);
    private static readonly FileStreamOptions LockFileOptions = UserOnlyFile(FileMode.OpenOrCreate);

    // Where nuget.org keeps the packages themselves: <id>/<version>/<id>.<version>.nupkg.
    private static readonly Uri PackageServer = new("https://api.nuget.org/v3-flatcontainer/");

    private readonly IReadOnlyList<Uri> _servers;
    private readonly HttpClient? _http;
    private readonly long _maxFileBytes;
    private readonly TimeSpan _downloadTimeout;
    private readonly TimeSpan _pauseBeforeSecondTry;

    // Whether each server is down: a second try that failed too tells of that, not of a moment's trouble. Until the server
    // answers again, its files are tried once, so that the many files of a dump do not each wait for a second try.
    private readonly ConcurrentDictionary<string, bool> _down = new(StringComparer.Ordinal);

    /// <summary>Creates a store.</summary>
    /// <param name="options">Servers, cache and offline mode; defaults to Microsoft's server and the default cache.</param>
    /// <param name="handler">HTTP handler to use instead of the default one; the caller keeps ownership.</param>
    /// <exception cref="ArgumentException">A server is not an absolute HTTPS URI.</exception>
    public SymbolStore(SymbolStoreOptions? options = null, HttpMessageHandler? handler = null)
    {
        options ??= new SymbolStoreOptions();
        foreach (Uri server in options.Servers)
        {
            if (SymbolStoreOptions.ValidateServer(server) is { } error)
            {
                throw new ArgumentException(error, nameof(options));
            }
        }

        CacheDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.CacheDirectory ?? SymbolStoreOptions.DefaultCacheDirectory()));
        Offline = options.Offline;
        _servers = [.. options.Servers.Select(EnsureTrailingSlash)];
        _maxFileBytes = options.MaxFileBytes;
        _downloadTimeout = options.DownloadTimeout;
        _pauseBeforeSecondTry = options.PauseBeforeSecondTry;
        if (!Offline && _servers.Count > 0)
        {
            _http = handler is null ? new HttpClient(CreateHandler()) : new HttpClient(handler, disposeHandler: false);
            _http.Timeout = Timeout.InfiniteTimeSpan; // Each download has its own deadline, which also covers the body.
            _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("DumpMiner", typeof(SymbolStore).Assembly.GetName().Version?.ToString(3)));
        }
    }

    /// <summary>Gets the full path of the cache directory.</summary>
    public string CacheDirectory { get; }

    /// <summary>Gets a value indicating whether the store only reads its cache.</summary>
    public bool Offline { get; }

    /// <summary>Returns where <paramref name="key"/> is kept in the cache.</summary>
    public string CachePath(SymbolKey key) => Path.Combine(CacheDirectory, key.FileName, key.Index, key.FileName);

    /// <summary>Returns the cached file for <paramref name="key"/>, downloading it first when needed.</summary>
    /// <param name="key">The file to fetch.</param>
    /// <param name="check">Decides whether a cached or downloaded file can be used.</param>
    /// <param name="cancellationToken">Cancels a download.</param>
    public SymbolFetchResult Fetch(SymbolKey key, SymbolFileCheck check, CancellationToken cancellationToken = default) =>
        FetchOrMake(key, check, parts: null, OnServers(key), cancellationToken);

    /// <summary>
    /// Returns the cached file for <paramref name="key"/>, first making it, when needed, from the parts of the server's
    /// file that <paramref name="parts"/> reads, so that a large file is not downloaded for a small part of it. A server
    /// that sends only whole files is not used.
    /// </summary>
    /// <param name="key">The file to fetch.</param>
    /// <param name="check">Decides whether a cached or made file can be used.</param>
    /// <param name="parts">Reads the parts it needs of the server's file and writes the file to keep.</param>
    /// <param name="cancellationToken">Cancels a download.</param>
    internal SymbolFetchResult FetchParts(SymbolKey key, SymbolFileCheck check, SymbolFileParts parts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parts);
        return FetchOrMake(key, check, parts, OnServers(key), cancellationToken);
    }

    /// <summary>
    /// Returns the cached file for <paramref name="key"/>, first taking it, when needed, out of a package that Microsoft
    /// publishes on nuget.org. Only who asks Microsoft's symbol server is taken to agree to ask nuget.org.
    /// </summary>
    /// <param name="key">The file to fetch.</param>
    /// <param name="check">Decides whether a cached or downloaded file can be used.</param>
    /// <param name="id">The package's ID.</param>
    /// <param name="version">The package's version.</param>
    /// <param name="parts">Reads the file out of the package.</param>
    /// <param name="cancellationToken">Cancels a download.</param>
    internal SymbolFetchResult FetchFromPackage(SymbolKey key, SymbolFileCheck check, string id, string version, SymbolFileParts parts, CancellationToken cancellationToken = default)
    {
        (id, version) = (id.ToLowerInvariant(), version.ToLowerInvariant());
        Uri package = new(PackageServer, $"{id}/{version}/{id}.{version}.nupkg");
        return _servers.Contains(SymbolStoreOptions.MicrosoftSymbolServer)
            ? FetchOrMake(key, check, parts, [new Source(package, $"{id} {version}")], cancellationToken)
            : FetchCached(key, check, $"it is in a package on {package.Host}, which is asked only along with {SymbolStoreOptions.MicrosoftSymbolServer.Host}.");
    }

    private Source[] OnServers(SymbolKey key) => [.. _servers.Select(server => new Source(new Uri(server, EscapedPath(key)), key.ToString()))];

    private SymbolFetchResult FetchOrMake(SymbolKey key, SymbolFileCheck check, SymbolFileParts? parts, Source[] sources, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(check);
        string target = CachePath(key);
        var notes = new List<string>();
        using FileStream? turn = File.Exists(target) || _http is not null ? WaitToWrite(key, check, target, cancellationToken) : null;
        if (FromCache(key, check, target, notes) is { } cached)
        {
            return cached;
        }

        if (_http is not { } http)
        {
            string reason = Offline ? "DumpMiner is offline" : "no symbol server is configured";
            string source = sources is [{ Uri: var uri }, ..] ? $" It is {(parts is null || uri.Host != PackageServer.Host ? $"{uri} on the symbol server" : $"in {uri}")}." : string.Empty;
            notes.Add($"{key} is not in the symbol cache and {reason}. To provide it, copy the file to {target}.{source}");
            return new SymbolFetchResult(key, SymbolFetchStatus.NotCachedOffline, null, notes);
        }

        var status = SymbolFetchStatus.NotFound;
        foreach (Source source in sources)
        {
            var outcome = Download(http, source, key, target, check, parts, notes, cancellationToken);
            if (outcome == SymbolFetchStatus.Downloaded)
            {
                return new SymbolFetchResult(key, outcome, target, notes);
            }

            if (outcome == SymbolFetchStatus.Failed)
            {
                status = SymbolFetchStatus.Failed;
            }
        }

        return new SymbolFetchResult(key, status, null, notes);
    }

    /// <summary>Returns the cached file for <paramref name="key"/> without asking any server.</summary>
    /// <param name="key">The file to look up.</param>
    /// <param name="check">Decides whether the cached file can be used.</param>
    /// <param name="why">Why no server is asked, completing "It is not requested from symbol servers because ...".</param>
    public SymbolFetchResult FetchCached(SymbolKey key, SymbolFileCheck check, string why)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(check);
        string target = CachePath(key);
        var notes = new List<string>();
        using FileStream? turn = File.Exists(target) ? WaitToWrite(key, check, target, CancellationToken.None) : null;
        if (FromCache(key, check, target, notes) is { } cached)
        {
            return cached;
        }

        notes.Add($"{key} is not in the symbol cache. It is not requested from symbol servers because {why}");
        return new SymbolFetchResult(key, SymbolFetchStatus.NotCachedOffline, null, notes);
    }

    /// <inheritdoc/>
    public void Dispose() => _http?.Dispose();

    /// <summary>
    /// Waits until no other process or thread writes the file for <paramref name="key"/>, or removes it, and keeps them
    /// from it until the result is disposed. Returns <see langword="null"/> at once when the cached file can be used as it
    /// is, and when there is no such lock to have: the cache cannot be written to, or a download went on for too long.
    /// </summary>
    private FileStream? WaitToWrite(SymbolKey key, SymbolFileCheck check, string target, CancellationToken cancellationToken)
    {
        string folder = Path.Combine(CacheDirectory, ".locks");
        string file = Path.Combine(folder, $"{Crc32.Of(Encoding.UTF8.GetBytes(key.RelativePath)) % Locks:x2}");
        long start = Stopwatch.GetTimestamp();
        while (!File.Exists(target) || check(target) is not null)
        {
            try
            {
                CreateUserOnlyDirectory(folder);
                return new FileStream(file, LockFileOptions);
            }
            catch (IOException ex) when (IsInUse(ex) && Stopwatch.GetElapsedTime(start) < _downloadTimeout)
            {
                cancellationToken.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(50));
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        return null;
    }

    // ERROR_SHARING_VIOLATION on Windows; EWOULDBLOCK from flock on Linux and on macOS.
    private static bool IsInUse(IOException ex) => ex.HResult == (OperatingSystem.IsWindows() ? unchecked((int)0x80070020) : OperatingSystem.IsMacOS() ? 35 : 11);

    /// <summary>Returns the result for a usable cached file or a cached file that cannot be removed, or <see langword="null"/> to go on.</summary>
    private SymbolFetchResult? FromCache(SymbolKey key, SymbolFileCheck check, string target, List<string> notes)
    {
        if (!File.Exists(target))
        {
            return null;
        }

        if (WritableByOthers(target) is { } exposed)
        {
            notes.Add($"Did not use the cached {target}: every user can write to {exposed}, so the file cannot be trusted.");
            return new SymbolFetchResult(key, SymbolFetchStatus.Failed, null, notes);
        }

        if (check(target) is not { } reason)
        {
            notes.Add($"Found {key} in the symbol cache.");
            return new SymbolFetchResult(key, SymbolFetchStatus.Cached, target, notes);
        }

        notes.Add($"Ignored the cached {target}: {reason}");
        return TryDelete(target, notes) ? null : new SymbolFetchResult(key, SymbolFetchStatus.Failed, null, notes);
    }

    /// <summary>Downloads the file from <paramref name="source"/>, with a second try when the first one failed in a way that may pass.</summary>
    private SymbolFetchStatus Download(HttpClient http, Source source, SymbolKey key, string target, SymbolFileCheck check, SymbolFileParts? parts, List<string> notes, CancellationToken cancellationToken)
    {
        Uri uri = source.Uri;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_downloadTimeout);
        if (!_down.GetValueOrDefault(uri.Host))
        {
            if (Try(again: true) is { } first)
            {
                return first;
            }

            deadline.Token.WaitHandle.WaitOne(_pauseBeforeSecondTry);
            cancellationToken.ThrowIfCancellationRequested();
        }

        SymbolFetchStatus last = Try(again: false)!.Value;
        _down[uri.Host] = last == SymbolFetchStatus.Failed;
        return last;

        // Returns null for a failure that may pass, when another try comes after this one.
        SymbolFetchStatus? Try(bool again)
        {
            string temp = $"{target}.{Guid.NewGuid():N}.partial";
            try
            {
                string downloaded = $"Downloaded {key} from {uri.Host}.";
                using Stream content = parts is null
                    ? OpenWhole(http, uri, key, deadline.Token)
                    : ReadParts(http, source, parts, deadline.Token, out downloaded);

                // Synchronous reads ignore the token, so a stalled body is aborted by disposing it.
                using var abort = deadline.Token.Register(content.Dispose);
                string directory = Path.GetDirectoryName(target)!;
                CreateUserOnlyDirectory(directory);
                if (WritableByOthers(directory) is { } exposed)
                {
                    notes.Add($"Did not download {key}: every user can write to {exposed}, so the file could be replaced before it is used.");
                    return SymbolFetchStatus.Failed;
                }

                using (var file = new FileStream(temp, TempFileOptions))
                {
                    CopyAtMost(content, file, _maxFileBytes, deadline.Token);
                }

                if (check(temp) is { } reason)
                {
                    notes.Add($"Rejected {key} from {uri.Host}: {reason}");
                    return SymbolFetchStatus.Failed;
                }

                File.Move(temp, target);
                notes.Add(downloaded);
                return SymbolFetchStatus.Downloaded;
            }
            catch (Exception ex) when (again && MayPass(ex) && !deadline.IsCancellationRequested && !File.Exists(target))
            {
                notes.Add($"Tried to download {key} from {uri.Host} again after a failure: {ex.Message}");
                return null;
            }
            catch (Refusal refusal)
            {
                notes.Add(refusal.Message);
                return refusal.Status;
            }
            catch (Exception ex) when (cancellationToken.IsCancellationRequested && ex is not OperationCanceledException)
            {
                throw new OperationCanceledException("The download was cancelled.", ex, cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested
                && ex is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException or ObjectDisposedException)
            {
                // Another process may have published the same file while this one downloaded it.
                if (File.Exists(target) && check(target) is null)
                {
                    notes.Add($"Found {key} in the symbol cache after another download completed.");
                    return SymbolFetchStatus.Downloaded;
                }

                string reason = deadline.IsCancellationRequested ? $"no complete answer within {_downloadTimeout.TotalSeconds:0} seconds." : ex.Message;
                // The same way out as offline: whoever can fetch the file elsewhere can put it where the next attempt looks.
                notes.Add($"Could not download {key} from {uri.Host}: {reason.TrimEnd('.')}. To provide it, copy the file to {target}.");
                return SymbolFetchStatus.Failed;
            }
            finally
            {
                if (File.Exists(temp))
                {
                    TryDelete(temp, notes);
                }
            }
        }
    }

    /// <summary>
    /// Returns whether a download that failed so can succeed a moment later: the connection was refused or cut, or the
    /// server is busy. A connection that got no answer has already waited for one, and is not tried again.
    /// </summary>
    private static bool MayPass(Exception failure) => failure switch
    {
        Refusal { Answer: HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError } => true,
        HttpRequestException or IOException => true,
        _ => false,
    };

    /// <summary>Returns the body of the server's answer for the whole file.</summary>
    /// <exception cref="Refusal">The server has no such file to give.</exception>
    private Stream OpenWhole(HttpClient http, Uri uri, SymbolKey key, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        var response = http.Send(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        string? refused = response.StatusCode == HttpStatusCode.NotFound ? $"{uri.Host} does not have {key}."
            : !response.IsSuccessStatusCode ? $"{uri.Host} answered {(int)response.StatusCode} {response.ReasonPhrase} for {key}."
            : response.Content.Headers.ContentLength > _maxFileBytes ? $"{uri.Host} offered {key} with {response.Content.Headers.ContentLength} bytes, over the {_maxFileBytes} byte limit."
            : null;
        if (refused is not null)
        {
            response.Dispose();
            throw new Refusal(response.StatusCode, refused);
        }

        return response.Content.ReadAsStream(cancellationToken);
    }

    /// <summary>Makes the file from the parts that <paramref name="parts"/> reads of the server's file, with a range request for each.</summary>
    /// <exception cref="Refusal">The server has no such file, or sends no parts of it.</exception>
    private static MemoryStream ReadParts(HttpClient http, Source source, SymbolFileParts parts, CancellationToken cancellationToken, out string downloaded)
    {
        var server = new ServerFile(http, source, cancellationToken);
        var file = new MemoryStream();
        parts(server, file);
        file.Position = 0;
        downloaded = $"Downloaded the {server.BytesRead} bytes of {source.Name} that DumpMiner reads, of its {server.Length}, from {source.Uri.Host}.";
        return file;
    }

    /// <summary>A file on a server.</summary>
    /// <param name="Uri">Where it is.</param>
    /// <param name="Name">What messages call it.</param>
    private sealed record Source(Uri Uri, string Name);

    private sealed class ServerFile(HttpClient http, Source source, CancellationToken cancellationToken) : IServerFile
    {
        private readonly string _host = source.Uri.Host;
        private Uri _current = source.Uri;
        private long? _length;

        public long BytesRead { get; private set; }

        public long Length
        {
            get
            {
                if (_length is null)
                {
                    Read(0, 1);
                }

                return _length!.Value;
            }
        }

        public byte[] Read(long offset, int count)
        {
            if (offset < 0 || count < 0 || (BytesRead += count) > MaxPartBytes)
            {
                throw new InvalidDataException($"the parts to read of {source.Name} are over the {MaxPartBytes} byte limit.");
            }

            if (count == 0)
            {
                return [];
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, _current);
            request.Headers.Range = new RangeHeaderValue(offset, offset + count - 1);
            using var response = http.Send(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            using var abort = cancellationToken.Register(response.Dispose);
            if (response.StatusCode != HttpStatusCode.PartialContent)
            {
                throw new Refusal(response.StatusCode, response.StatusCode == HttpStatusCode.NotFound ? $"{_host} does not have {source.Name}."
                    : response.IsSuccessStatusCode ? $"{_host} sends {source.Name} only whole, and it is not downloaded for the few parts that DumpMiner reads of it."
                    : $"{_host} answered {(int)response.StatusCode} {response.ReasonPhrase} for part of {source.Name}.");
            }

            if (response.Content.Headers.ContentRange is not { From: { } from, Length: { } length } || from != offset)
            {
                throw new InvalidDataException($"{_host} sent another part of {source.Name} than the one asked for.");
            }

            // Later parts go straight to where the server redirected the first request.
            _current = response.RequestMessage?.RequestUri ?? _current;
            _length = length;
            byte[] bytes = new byte[count];
            using Stream body = response.Content.ReadAsStream(cancellationToken);
            body.ReadExactly(bytes);
            return body.ReadByte() < 0 ? bytes : throw new InvalidDataException($"{_host} sent more of {source.Name} than the part asked for.");
        }
    }

    /// <summary>A server's answer that is not the file: none to give, or only in a way that is not used.</summary>
    private sealed class Refusal(HttpStatusCode answer, string message) : Exception(message)
    {
        public HttpStatusCode Answer { get; } = answer;

        public SymbolFetchStatus Status => Answer == HttpStatusCode.NotFound ? SymbolFetchStatus.NotFound : SymbolFetchStatus.Failed;
    }

    private static void CopyAtMost(Stream source, Stream destination, long limit, CancellationToken cancellationToken)
    {
        var buffer = new byte[CopyBufferSize];
        long total = 0;
        int read;
        while ((read = source.Read(buffer)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            total += read;
            if (total > limit)
            {
                throw new InvalidDataException($"the file is larger than the {limit} byte limit.");
            }

            destination.Write(buffer, 0, read);
        }
    }

    private static bool TryDelete(string path, List<string> notes)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            notes.Add($"Could not remove {path}: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Returns the first of <paramref name="path"/> and its directories up to and including the cache root that every
    /// user can write to, or <see langword="null"/>. A DAC from such a place could have been planted by someone else.
    /// Group write is allowed: with per-user groups, the default on many Linux systems, it grants nobody else access.
    /// Owners are not checked.
    /// </summary>
    private string? WritableByOthers(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return null;
        }

        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            if (File.GetUnixFileMode(current).HasFlag(UnixFileMode.OtherWrite))
            {
                return current;
            }

            if (current.Length <= CacheDirectory.Length)
            {
                break;
            }
        }

        return null;
    }

    private static FileStreamOptions UserOnlyFile(FileMode mode)
    {
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.Write, Share = FileShare.None, BufferSize = CopyBufferSize };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return options;
    }

    private static void CreateUserOnlyDirectory(string path)
    {
        // A DAC is native code that DumpMiner loads into its own process, so other users must not be able to
        // plant one in the cache.
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static string EscapedPath(SymbolKey key)
    {
        string file = Uri.EscapeDataString(key.FileName);
        return $"{file}/{Uri.EscapeDataString(key.Index)}/{file}";
    }

    private static Uri EnsureTrailingSlash(Uri server) =>
        server.AbsolutePath.EndsWith('/') ? server : new Uri(server.AbsoluteUri + "/");

    private static SocketsHttpHandler CreateHandler() => new()
    {
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(30),
        MaxAutomaticRedirections = 5,
    };
}
