// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using DumpMiner.Symbols;
using DumpMiner.Tests.TestSupport;

namespace DumpMiner.Tests.Symbols;

public sealed class SymbolStoreTests : IDisposable
{
    private static readonly Uri Primary = new("https://symbols.example/primary/");
    private static readonly Uri Secondary = new("https://symbols.example/secondary/");
    private static readonly SymbolKey Key = SymbolKey.ForElf("libmscordaccore.so", [0xAB, 0xCD], ofRuntime: true);
    private static readonly byte[] Good = "good"u8.ToArray();

    private readonly string _cache = Directory.CreateTempSubdirectory("dumpminer-symbols-").FullName;
    private readonly FakeSymbolServer _server = new();

    public void Dispose()
    {
        _server.Dispose();
        Directory.Delete(_cache, recursive: true);
    }

    [Fact]
    public void Miss_downloads_into_the_ssqp_cache_layout_and_the_next_fetch_is_a_cache_hit()
    {
        _server.Serve(Url(Primary), Good);
        using var store = Store(Primary);

        var first = store.Fetch(Key, AcceptGood, TestContext.Current.CancellationToken);
        var second = store.Fetch(Key, AcceptGood, TestContext.Current.CancellationToken);

        Assert.Equal(SymbolFetchStatus.Downloaded, first.Status);
        Assert.Equal(Path.Combine(_cache, "libmscordaccore.so", "elf-buildid-coreclr-abcd", "libmscordaccore.so"), first.Path);
        Assert.Equal(Good, File.ReadAllBytes(first.Path!));
        Assert.Equal(SymbolFetchStatus.Cached, second.Status);
        Assert.Equal(first.Path, second.Path);
        Assert.Single(_server.Requests);
    }

    [Fact]
    public void Servers_are_queried_in_order_until_one_has_the_file()
    {
        _server.Serve(Url(Secondary), Good);
        using var store = Store(Primary, Secondary);

        var result = store.Fetch(Key, AcceptGood, TestContext.Current.CancellationToken);

        Assert.Equal(SymbolFetchStatus.Downloaded, result.Status);
        Assert.Equal([Url(Primary), Url(Secondary)], _server.Requests);
        Assert.Contains(result.Notes, n => n.Contains("does not have", StringComparison.Ordinal));
    }

    [Fact]
    public void File_on_no_server_is_not_found()
    {
        using var store = Store(Primary, Secondary);

        var result = store.Fetch(Key, AcceptGood, TestContext.Current.CancellationToken);

        Assert.Equal(SymbolFetchStatus.NotFound, result.Status);
        Assert.Null(result.Path);
        Assert.Empty(CacheFiles());
    }

    [Fact]
    public void Download_that_fails_the_check_is_rejected_and_not_cached()
    {
        _server.Serve(Url(Primary), "wrong build"u8.ToArray());
        using var store = Store(Primary);

        var result = store.Fetch(Key, AcceptGood, TestContext.Current.CancellationToken);

        Assert.Equal(SymbolFetchStatus.Failed, result.Status);
        Assert.Contains(result.Notes, n => n.StartsWith("Rejected", StringComparison.Ordinal) && n.Contains("not the expected file", StringComparison.Ordinal));
        Assert.Empty(CacheFiles());
    }

    [Fact]
    public void Cached_file_that_fails_the_check_is_replaced_by_a_fresh_download()
    {
        using var store = Store(Primary);
        string cached = store.CachePath(Key);
        Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
        File.WriteAllBytes(cached, "corrupt"u8.ToArray());
        _server.Serve(Url(Primary), Good);

        var result = store.Fetch(Key, AcceptGood, TestContext.Current.CancellationToken);

        Assert.Equal(SymbolFetchStatus.Downloaded, result.Status);
        Assert.Equal(Good, File.ReadAllBytes(cached));
        Assert.Contains(result.Notes, n => n.StartsWith("Ignored the cached", StringComparison.Ordinal));
    }

    [Fact]
    public void Offline_store_uses_the_cache_without_any_request()
    {
        using (var online = Store(Primary))
        {
            _server.Serve(Url(Primary), Good);
            online.Fetch(Key, AcceptGood, TestContext.Current.CancellationToken);
        }

        _server.Requests.Clear();
        using var offline = Store(offline: true, Primary);

        var result = offline.Fetch(Key, AcceptGood, TestContext.Current.CancellationToken);

        Assert.Equal(SymbolFetchStatus.Cached, result.Status);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void Offline_miss_says_where_to_put_the_file_and_makes_no_request()
    {
        using var store = Store(offline: true, Primary);

        var result = store.Fetch(Key, AcceptGood, TestContext.Current.CancellationToken);

        Assert.Equal(SymbolFetchStatus.NotCachedOffline, result.Status);
        Assert.Empty(_server.Requests);
        string note = Assert.Single(result.Notes);
        Assert.Contains(store.CachePath(Key), note, StringComparison.Ordinal);
        Assert.Contains(Url(Primary).AbsoluteUri, note, StringComparison.Ordinal);
    }

    [Fact]
    public void Store_without_servers_behaves_like_an_offline_store()
    {
        using var store = new SymbolStore(new SymbolStoreOptions { CacheDirectory = _cache, Servers = [] }, _server);

        Assert.Equal(SymbolFetchStatus.NotCachedOffline, store.Fetch(Key, AcceptGood, TestContext.Current.CancellationToken).Status);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Forbidden)]
    public void Server_error_is_a_failure_not_a_miss(HttpStatusCode status)
    {
        _server.Answer(Url(Primary), status);
        using var store = Store(Primary);

        var result = store.Fetch(Key, AcceptGood, TestContext.Current.CancellationToken);

        Assert.Equal(SymbolFetchStatus.Failed, result.Status);
        Assert.Contains(result.Notes, n => n.Contains(((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    [Fact]
    public void Unreachable_server_is_a_failure_and_the_next_server_is_still_tried()
    {
        _server.Fail(Url(Primary), new HttpRequestException("connection refused"));
        _server.Serve(Url(Secondary), Good);
        using var store = Store(Primary, Secondary);

        var result = store.Fetch(Key, AcceptGood, TestContext.Current.CancellationToken);

        Assert.Equal(SymbolFetchStatus.Downloaded, result.Status);
        Assert.Contains(result.Notes, n => n.Contains("connection refused", StringComparison.Ordinal));
    }

    public static TheoryData<string, Func<HttpResponseMessage>> FailuresThatMayPass => new()
    {
        { "connection refused", static () => throw new HttpRequestException("connection refused") },
        { "response ended", static () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new CutStream(Good[..2])) } },
        { "answered 408", static () => new HttpResponseMessage(HttpStatusCode.RequestTimeout) },
        { "answered 429", static () => new HttpResponseMessage(HttpStatusCode.TooManyRequests) },
        { "answered 503", static () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) },
    };

    [Theory]
    [MemberData(nameof(FailuresThatMayPass), DisableDiscoveryEnumeration = true)]
    public void A_failure_that_may_pass_is_tried_a_second_time_and_the_notes_say_so(string reason, Func<HttpResponseMessage> fail)
    {
        _server.Respond(Url(Primary), () => _server.Requests.Count == 1 ? fail() : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Good) });
        using var store = Store(Primary);

        var result = store.Fetch(Key, AcceptGood, TestContext.Current.CancellationToken);

        Assert.Equal(SymbolFetchStatus.Downloaded, result.Status);
        Assert.Equal([Url(Primary), Url(Primary)], _server.Requests);
        Assert.Equal(2, result.Notes.Count);
        Assert.StartsWith($"Tried to download {Key} from {Primary.Host} again after a failure: ", result.Notes[0], StringComparison.Ordinal);
        Assert.Contains(reason, result.Notes[0], StringComparison.Ordinal);
        Assert.StartsWith("Downloaded ", result.Notes[1], StringComparison.Ordinal);
        Assert.Equal(result.Path, Assert.Single(CacheFiles()));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.OK)]
    public void An_answer_that_a_second_request_would_get_again_is_asked_for_once(HttpStatusCode answer)
    {
        _server.Respond(Url(Primary), () => new HttpResponseMessage(answer) { Content = new ByteArrayContent("wrong build"u8.ToArray()) });
        using var store = Store(Primary);

        store.Fetch(Key, AcceptGood, TestContext.Current.CancellationToken);

        Assert.Single(_server.Requests);
    }

    [Fact]
    public void After_a_second_try_failed_too_files_are_tried_once_until_a_download_succeeds()
    {
        bool down = true;
        SymbolKey[] keys = [.. Enumerable.Range(0, 4).Select(static i => SymbolKey.ForElf("libcoreclr.so", [(byte)i], ofRuntime: false))];
        Array.ForEach(keys, key => _server.Respond(new Uri(Primary, key.RelativePath), () =>
            down ? throw new HttpRequestException("Network is unreachable") : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Good) }));
        using var store = Store(Primary);

        Assert.Equal(2, RequestsFor(keys[0]));
        Assert.Equal(1, RequestsFor(keys[1]));
        down = false;
        Assert.Equal(1, RequestsFor(keys[2]));
        down = true;
        Assert.Equal(2, RequestsFor(keys[3]));

        int RequestsFor(SymbolKey key)
        {
            int before = _server.Requests.Count;
            store.Fetch(key, AcceptGood, TestContext.Current.CancellationToken);
            return _server.Requests.Count - before;
        }
    }

    [Fact]
    public void Cancelling_the_pause_before_the_second_try_cancels_the_fetch()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        _server.Respond(Url(Primary), () =>
        {
            cancel.CancelAfter(TimeSpan.FromMilliseconds(50));
            throw new HttpRequestException("connection refused");
        });
        using var store = new SymbolStore(new SymbolStoreOptions { CacheDirectory = _cache, Servers = [Primary], PauseBeforeSecondTry = Timeout.InfiniteTimeSpan }, _server);

        Assert.ThrowsAny<OperationCanceledException>(() => store.Fetch(Key, AcceptGood, cancel.Token));
        Assert.Single(_server.Requests);
    }

    [Fact]
    public void A_failed_download_says_where_to_put_the_file_as_an_offline_miss_does()
    {
        _server.Fail(Url(Primary), new HttpRequestException("Network is unreachable"));
        using var store = Store(Primary);

        var result = store.Fetch(Key, AcceptGood, TestContext.Current.CancellationToken);

        Assert.Equal(SymbolFetchStatus.Failed, result.Status);
        Assert.Contains(result.Notes, n => n.EndsWith($": Network is unreachable. To provide it, copy the file to {store.CachePath(Key)}.", StringComparison.Ordinal));
    }

    [Fact]
    public void Download_over_the_size_limit_is_dropped_without_leaving_a_partial_file()
    {
        _server.Serve(Url(Primary), new byte[100]);
        using var store = new SymbolStore(new SymbolStoreOptions { CacheDirectory = _cache, Servers = [Primary], MaxFileBytes = 10 }, _server);

        var result = store.Fetch(Key, _ => null, TestContext.Current.CancellationToken);

        Assert.Equal(SymbolFetchStatus.Failed, result.Status);
        Assert.Empty(CacheFiles());
    }

    [Fact]
    public void Request_path_escapes_the_file_name()
    {
        var key = SymbolKey.ForPE("My App#1.dll", 1, 2);
        using var store = Store(Primary);

        store.Fetch(key, AcceptGood, TestContext.Current.CancellationToken);

        Assert.Equal("/primary/my%20app%231.dll/000000012/my%20app%231.dll", Assert.Single(_server.Requests).AbsolutePath);
    }

    [Theory]
    [InlineData("http://symbols.example/")]
    [InlineData("ftp://symbols.example/")]
    public void Plain_http_is_refused_except_on_this_machine(string server)
    {
        Assert.Throws<ArgumentException>(() => new SymbolStore(new SymbolStoreOptions { CacheDirectory = _cache, Servers = [new Uri(server)] }, _server));
        using var local = new SymbolStore(new SymbolStoreOptions { CacheDirectory = _cache, Servers = [new Uri("http://127.0.0.1:5000/")] }, _server);
    }

    [Theory]
    [InlineData("https://user:secret@symbols.example/")]
    [InlineData("http://user:secret@symbols.example/")]
    [InlineData("ftp://user:secret@symbols.example/")]
    public void A_server_uri_with_credentials_is_refused_without_repeating_them(string server)
    {
        string? problem = SymbolStoreOptions.ValidateServer(new Uri(server));

        Assert.NotNull(problem);
        Assert.DoesNotContain("secret", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Fetching_from_the_cache_only_never_asks_a_server()
    {
        _server.Serve(Url(Primary), Good);
        using var store = Store(Primary);

        var result = store.FetchCached(Key, AcceptGood, "the test says so.");

        Assert.Equal(SymbolFetchStatus.NotCachedOffline, result.Status);
        Assert.Contains(result.Notes, n => n.EndsWith("because the test says so.", StringComparison.Ordinal));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void A_download_into_a_folder_every_user_can_write_to_is_refused()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix permissions only.");
            return;
        }

        _server.Serve(Url(Primary), Good);
        using var store = Store(Primary);
        string directory = Path.GetDirectoryName(store.CachePath(Key))!;
        Directory.CreateDirectory(directory);
        File.SetUnixFileMode(directory, File.GetUnixFileMode(directory) | UnixFileMode.OtherWrite);

        var result = store.Fetch(Key, AcceptGood, TestContext.Current.CancellationToken);

        Assert.Equal(SymbolFetchStatus.Failed, result.Status);
        Assert.Contains(result.Notes, n => n.Contains("every user can write", StringComparison.Ordinal));
        Assert.Empty(CacheFiles());
    }

    [Fact]
    public void Cache_directories_are_private_to_the_user_on_unix()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix permissions only.");
            return;
        }

        _server.Serve(Url(Primary), Good);
        using var store = Store(Primary);

        string path = store.Fetch(Key, AcceptGood, TestContext.Current.CancellationToken).Path!;

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.GetDirectoryName(path)!));
    }

    [Fact]
    public void A_download_that_stalls_is_abandoned_at_the_deadline()
    {
        using var stalled = new StalledStream();
        _server.Respond(Url(Primary), () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stalled) });
        using var store = new SymbolStore(new SymbolStoreOptions { CacheDirectory = _cache, Servers = [Primary], DownloadTimeout = TimeSpan.FromMilliseconds(200) }, _server);

        var result = store.Fetch(Key, AcceptGood, TestContext.Current.CancellationToken);

        Assert.Equal(SymbolFetchStatus.Failed, result.Status);
        Assert.Contains(result.Notes, n => n.Contains("no complete answer within", StringComparison.Ordinal));
        Assert.Empty(CacheFiles());
    }

    [Fact]
    public void Processes_that_share_a_cache_download_a_file_once_and_each_can_open_it_at_once()
    {
        const int Processes = 8;
        for (byte file = 0; file < 25; file++)
        {
            var key = SymbolKey.ForElf("libcoreclr.so", [file], ofRuntime: false);
            using var server = new SlowServer();
            using var start = new Barrier(Processes);
            var results = new (SymbolFetchStatus Status, string? Problem)[Processes];
            Thread[] processes = [.. Enumerable.Range(0, Processes).Select(i => new Thread(() =>
            {
                using var store = new SymbolStore(new SymbolStoreOptions { CacheDirectory = _cache, Servers = [Primary] }, server);
                start.SignalAndWait();
                SymbolFetchResult result = store.Fetch(key, AcceptReadable);
                results[i] = (result.Status, result.Path is null ? string.Join(' ', result.Notes) : AcceptReadable(result.Path));
            }))];
            Array.ForEach(processes, static p => p.Start());
            Array.ForEach(processes, static p => p.Join());

            Assert.All(results, static r => Assert.Null(r.Problem));
            Assert.Single(results, static r => r.Status == SymbolFetchStatus.Downloaded);
            Assert.Equal(1, server.Requests);
        }

        static string? AcceptReadable(string path)
        {
            try
            {
                return AcceptGood(path);
            }
            catch (IOException ex)
            {
                return ex.Message;
            }
        }
    }

    [Fact]
    public void A_process_that_does_not_finish_its_download_holds_others_up_no_longer_than_a_download_may_take()
    {
        _server.Serve(Url(Primary), Good);
        using SymbolStore patient = Store(offline: false, Primary);
        File.Delete(patient.Fetch(Key, AcceptGood, TestContext.Current.CancellationToken).Path!);
        using var other = new FileStream(Assert.Single(Directory.GetFiles(Path.Combine(_cache, ".locks"))), FileMode.Open, FileAccess.Write, FileShare.None);

        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancel.CancelAfter(TimeSpan.FromMilliseconds(50));
        Assert.ThrowsAny<OperationCanceledException>(() => patient.Fetch(Key, AcceptGood, cancel.Token));

        using var impatient = new SymbolStore(new SymbolStoreOptions { CacheDirectory = _cache, Servers = [Primary], DownloadTimeout = TimeSpan.FromSeconds(1) }, _server);
        Assert.Equal(SymbolFetchStatus.Downloaded, impatient.Fetch(Key, AcceptGood, TestContext.Current.CancellationToken).Status);
    }

    [Fact]
    public void A_cached_file_that_every_user_can_replace_is_not_trusted()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix permissions only.");
            return;
        }

        _server.Serve(Url(Primary), Good);
        using var store = Store(Primary);
        string path = store.Fetch(Key, AcceptGood, TestContext.Current.CancellationToken).Path!;
        string directory = Path.GetDirectoryName(path)!;
        File.SetUnixFileMode(directory, File.GetUnixFileMode(directory) | UnixFileMode.OtherWrite);

        var result = store.Fetch(Key, AcceptGood, TestContext.Current.CancellationToken);

        Assert.Equal(SymbolFetchStatus.Failed, result.Status);
        Assert.Contains(result.Notes, n => n.Contains("every user can write", StringComparison.Ordinal));
    }

    [Fact]
    public void Cancelling_a_stalled_download_cancels_the_fetch()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var stalled = new StalledStream(onRead: cancel.Cancel);
        _server.Respond(Url(Primary), () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stalled) });
        using var store = Store(Primary);

        Assert.ThrowsAny<OperationCanceledException>(() => store.Fetch(Key, AcceptGood, cancel.Token));
        Assert.Empty(CacheFiles());
    }

    [Fact]
    public void A_cache_root_that_every_user_can_write_to_is_not_trusted_however_it_is_spelled()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix permissions only.");
            return;
        }

        _server.Serve(Url(Primary), Good);
        using (var first = Store(Primary))
        {
            first.Fetch(Key, AcceptGood, TestContext.Current.CancellationToken);
        }

        File.SetUnixFileMode(_cache, File.GetUnixFileMode(_cache) | UnixFileMode.OtherWrite);
        using var store = new SymbolStore(new SymbolStoreOptions { CacheDirectory = _cache + Path.DirectorySeparatorChar, Offline = true });

        var result = store.Fetch(Key, AcceptGood, TestContext.Current.CancellationToken);

        Assert.Equal(SymbolFetchStatus.Failed, result.Status);
        Assert.Contains(result.Notes, n => n.Contains($"every user can write to {_cache},", StringComparison.Ordinal));
    }

    private static string? AcceptGood(string path) => File.ReadAllBytes(path).AsSpan().SequenceEqual(Good) ? null : "not the expected file.";

    private static Uri Url(Uri server) => new(server, Key.RelativePath);

    private SymbolStore Store(params Uri[] servers) => Store(offline: false, servers);

    private SymbolStore Store(bool offline, params Uri[] servers) =>
        new(new SymbolStoreOptions { CacheDirectory = _cache, Servers = servers, Offline = offline, PauseBeforeSecondTry = TimeSpan.Zero }, _server);

    // The files kept, without the locks of those that write them.
    private string[] CacheFiles() => [.. Directory.GetFiles(_cache, "*", SearchOption.AllDirectories).Where(f => !f.StartsWith(Path.Combine(_cache, ".locks"), StringComparison.Ordinal))];

    /// <summary>A server that takes a moment to send the file, so that others ask for it meanwhile.</summary>
    private sealed class SlowServer : HttpMessageHandler
    {
        private int _requests;

        public int Requests => _requests;

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requests);
            Thread.Sleep(5);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Good) };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    /// <summary>A response body that never delivers a byte until it is disposed.</summary>
    private sealed class StalledStream(Action? onRead = null) : Stream
    {
        private readonly ManualResetEventSlim _disposed = new();

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            onRead?.Invoke();
            _disposed.Wait();
            throw new ObjectDisposedException(nameof(StalledStream));
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            _disposed.Set();
            base.Dispose(disposing);
        }
    }
}
