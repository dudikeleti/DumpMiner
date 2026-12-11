// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Net.Http.Headers;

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

    /// <summary>Gets the time one download may take, from request to the last byte.</summary>
    internal TimeSpan DownloadTimeout { get; init; } = TimeSpan.FromMinutes(5);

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

/// <summary>
/// Fetches files such as DACs and module images from symbol servers into a local cache.
/// </summary>
/// <remarks>
/// A file enters the cache only after it has been downloaded completely and has passed the caller's check, so an
/// interrupted or rejected download never leaves a file that a later run would trust. Cached files are checked
/// again on every use. The API is synchronous because its callers (ClrMD's file locator and DAC loading) are.
/// </remarks>
public sealed class SymbolStore : IDisposable
{
    private const int CopyBufferSize = 81920;

    private static readonly FileStreamOptions TempFileOptions = CreateTempFileOptions();

    private readonly IReadOnlyList<Uri> _servers;
    private readonly HttpClient? _http;
    private readonly long _maxFileBytes;
    private readonly TimeSpan _downloadTimeout;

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
    public SymbolFetchResult Fetch(SymbolKey key, SymbolFileCheck check, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(check);
        string target = CachePath(key);
        var notes = new List<string>();
        if (FromCache(key, check, target, notes) is { } cached)
        {
            return cached;
        }

        if (_http is not { } http)
        {
            string reason = Offline ? "DumpMiner is offline" : "no symbol server is configured";
            string source = _servers.Count > 0 ? $" It is {new Uri(_servers[0], EscapedPath(key))} on the symbol server." : string.Empty;
            notes.Add($"{key} is not in the symbol cache and {reason}. To provide it, copy the file to {target}.{source}");
            return new SymbolFetchResult(key, SymbolFetchStatus.NotCachedOffline, null, notes);
        }

        var status = SymbolFetchStatus.NotFound;
        foreach (Uri server in _servers)
        {
            var outcome = Download(http, new Uri(server, EscapedPath(key)), key, target, check, notes, cancellationToken);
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
        if (FromCache(key, check, target, notes) is { } cached)
        {
            return cached;
        }

        notes.Add($"{key} is not in the symbol cache. It is not requested from symbol servers because {why}");
        return new SymbolFetchResult(key, SymbolFetchStatus.NotCachedOffline, null, notes);
    }

    /// <inheritdoc/>
    public void Dispose() => _http?.Dispose();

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

    private SymbolFetchStatus Download(HttpClient http, Uri uri, SymbolKey key, string target, SymbolFileCheck check, List<string> notes, CancellationToken cancellationToken)
    {
        string temp = $"{target}.{Guid.NewGuid():N}.partial";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_downloadTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = http.Send(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);

            // Synchronous reads ignore the token, so a stalled body is aborted by disposing the response.
            using var abort = deadline.Token.Register(response.Dispose);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                notes.Add($"{uri.Host} does not have {key}.");
                return SymbolFetchStatus.NotFound;
            }

            if (!response.IsSuccessStatusCode)
            {
                notes.Add($"{uri.Host} answered {(int)response.StatusCode} {response.ReasonPhrase} for {key}.");
                return SymbolFetchStatus.Failed;
            }

            if (response.Content.Headers.ContentLength > _maxFileBytes)
            {
                notes.Add($"{uri.Host} offered {key} with {response.Content.Headers.ContentLength} bytes, over the {_maxFileBytes} byte limit.");
                return SymbolFetchStatus.Failed;
            }

            string directory = Path.GetDirectoryName(target)!;
            CreateUserOnlyDirectory(directory);
            if (WritableByOthers(directory) is { } exposed)
            {
                notes.Add($"Did not download {key}: every user can write to {exposed}, so the file could be replaced before it is used.");
                return SymbolFetchStatus.Failed;
            }

            using (var source = response.Content.ReadAsStream(deadline.Token))
            using (var file = new FileStream(temp, TempFileOptions))
            {
                CopyAtMost(source, file, _maxFileBytes, deadline.Token);
            }

            if (check(temp) is { } reason)
            {
                notes.Add($"Rejected {key} from {uri.Host}: {reason}");
                return SymbolFetchStatus.Failed;
            }

            File.Move(temp, target, overwrite: true);
            notes.Add($"Downloaded {key} from {uri.Host}.");
            return SymbolFetchStatus.Downloaded;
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

    private static FileStreamOptions CreateTempFileOptions()
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, BufferSize = CopyBufferSize };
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
