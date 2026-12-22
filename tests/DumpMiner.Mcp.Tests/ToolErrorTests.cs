// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace DumpMiner.Tests.Mcp;

/// <summary>Errors an agent can cause, each a tool result with a stable code rather than a protocol failure.</summary>
public sealed class ToolErrorTests : IAsyncLifetime
{
    private McpServerProcess _server = null!;

    public async ValueTask InitializeAsync() => _server = await DumpMinerProcess.StartServerAsync();

    public ValueTask DisposeAsync() => _server.DisposeAsync();

    [Fact]
    public async Task A_missing_dump_is_dump_not_found() =>
        Assert.Equal("dump-not-found", await _server.CallFailingAsync("open_dump", new { path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.dmp") }));

    [Fact]
    public async Task A_relative_path_is_rejected() =>
        Assert.Equal("invalid-arguments", await _server.CallFailingAsync("open_dump", new { path = "dump.dmp" }));

    // Reading a path on another machine would make Windows sign in to it with the user's credentials. Paths that
    // start with a backslash are not absolute outside Windows, and are refused for that.
    [Theory]
    [InlineData("//server/share/x.dmp")]
    [InlineData(@"\\server\share\x.dmp")]
    [InlineData(@"\\?\UNC\server\share\x.dmp")]
    [InlineData(@"\??\UNC\server\share\x.dmp")]
    [InlineData(@"\\.\UNC\server\share\x.dmp")]
    public async Task A_network_path_is_rejected(string path)
    {
        var result = await _server.CallAsync("open_dump", new { path });

        string text = McpServerProcess.TextOf(result);
        Assert.True(result.IsError, text);
        Assert.Equal("invalid-arguments", JsonElement.Parse(text).GetProperty("error").GetProperty("code").GetString());
        if (OperatingSystem.IsWindows() || path.StartsWith("//", StringComparison.Ordinal))
        {
            Assert.Contains("network", text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("shop", "absolute")]
    [InlineData("//server/share/shop", "network")]
    [InlineData("/no-such-folder/shop", "There is no folder ")]
    public async Task A_program_folder_that_cannot_be_read_is_rejected_before_the_dump_is_opened(string programFolder, string expected)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() && programFolder.StartsWith("/no", StringComparison.Ordinal), "Windows has no such absolute path.");

        // Any file that is there: the folder is checked before the dump is read.
        JsonElement error = ErrorOf(await _server.CallAsync("open_dump", new { path = typeof(ToolErrorTests).Assembly.Location, programFolder }));

        Assert.Equal("invalid-arguments", error.GetProperty("code").GetString());
        Assert.Contains(expected, error.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not a dump", "This file is not a memory dump: it does not start with a minidump, ELF core or Mach-O core header.")]
    [InlineData("", "This file is empty.")]
    public async Task A_file_that_is_not_a_dump_is_dump_unreadable_and_says_why(string content, string message)
    {
        string file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.dmp");
        await File.WriteAllTextAsync(file, content, TestContext.Current.CancellationToken);
        try
        {
            JsonElement error = ErrorOf(await _server.CallAsync("open_dump", new { path = file }));

            Assert.Equal(("dump-unreadable", message), (error.GetProperty("code").GetString(), error.GetProperty("message").GetString()));
            Assert.False(string.IsNullOrEmpty(error.GetProperty("hint").GetString()));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task An_unknown_handle_is_unknown_handle() =>
        Assert.Equal("unknown-handle", await _server.CallFailingAsync("analyze_dump", new { handle = "zzzz-1" }));

    [Fact]
    public async Task An_unknown_argument_is_rejected_instead_of_ignored() =>
        Assert.Equal("invalid-arguments", await _server.CallFailingAsync("analyze_dump", new { handle = "zzzz-1", maxcost = "stacks" }));

    [Fact]
    public async Task A_missing_required_argument_is_rejected() =>
        Assert.Equal("invalid-arguments", await _server.CallFailingAsync("get_finding", new { handle = "zzzz-1" }));

    [Fact]
    public async Task An_out_of_range_page_size_is_rejected() =>
        Assert.Equal("invalid-arguments", await _server.CallFailingAsync("list_modules", new { handle = "zzzz-1", maxItems = 0 }));

    [Theory]
    [InlineData(0, 30)]
    [InlineData(201, 30)]
    [InlineData(20, 0)]
    [InlineData(20, 201)]
    public async Task An_out_of_range_thread_page_is_rejected(int maxItems, int maxFrames) =>
        Assert.Equal("invalid-arguments", await _server.CallFailingAsync("list_threads", new { handle = "zzzz-1", maxItems, maxFrames }));

    [Fact]
    public async Task A_negative_type_size_is_rejected() =>
        Assert.Equal("invalid-arguments", await _server.CallFailingAsync("list_types", new { handle = "zzzz-1", minBytes = -1 }));

    [Theory]
    [InlineData("", 20)]
    [InlineData("System.String", 0)]
    [InlineData("System.String", 201)]
    public async Task An_empty_type_or_an_out_of_range_object_list_page_is_rejected(string type, int maxItems) =>
        Assert.Equal("invalid-arguments", await _server.CallFailingAsync("list_objects", new { handle = "zzzz-1", type, maxItems }));

    [Theory]
    [InlineData("1000")]
    [InlineData("0x")]
    [InlineData("0x12345678901234567")]
    [InlineData("0xzz")]
    public async Task An_address_that_is_not_0x_and_hex_digits_is_rejected(string address)
    {
        Assert.Equal("invalid-arguments", await _server.CallFailingAsync("get_object", new { handle = "zzzz-1", address }));
        Assert.Equal("invalid-arguments", await _server.CallFailingAsync("find_roots", new { handle = "zzzz-1", address }));
    }

    [Theory]
    [InlineData(0, 1024)]
    [InlineData(201, 1024)]
    [InlineData(20, 0)]
    [InlineData(20, 65_537)]
    public async Task An_out_of_range_object_page_is_rejected(int maxItems, int maxTextLength) =>
        Assert.Equal("invalid-arguments", await _server.CallFailingAsync("get_object", new { handle = "zzzz-1", address = "0x1000", maxItems, maxTextLength }));

    [Theory]
    [InlineData(0, 30)]
    [InlineData(201, 30)]
    [InlineData(10, 0)]
    [InlineData(10, 201)]
    public async Task An_out_of_range_roots_page_is_rejected(int maxItems, int maxSteps) =>
        Assert.Equal("invalid-arguments", await _server.CallFailingAsync("find_roots", new { handle = "zzzz-1", address = "0x1000", maxItems, maxSteps }));

    [Fact]
    public async Task Get_memory_checks_its_arguments_before_the_handle()
    {
        Assert.Equal("invalid-arguments", await _server.CallFailingAsync("get_memory", new { handle = "zzzz-1", freeSpace = "no" }));
        Assert.Equal("unknown-handle", await _server.CallFailingAsync("get_memory", new { handle = "zzzz-1", freeSpace = false }));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(201, 0)]
    [InlineData(20, -1)]
    public async Task An_out_of_range_retained_page_is_rejected(int maxItems, long minBytes) =>
        Assert.Equal("invalid-arguments", await _server.CallFailingAsync("get_retained", new { handle = "zzzz-1", maxItems, minBytes }));

    [Fact]
    public async Task An_unknown_retained_list_is_rejected() =>
        Assert.Equal("invalid-arguments", await _server.CallFailingAsync("get_retained", new { handle = "zzzz-1", list = "types" }));

    // 5 is more dumps than the server keeps open (4 by default), so they cannot all be open.
    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(9)]
    public async Task Diff_dumps_refuses_too_few_or_too_many_handles(int count) =>
        Assert.Equal("invalid-arguments", await _server.CallFailingAsync("diff_dumps", new { handles = Enumerable.Range(1, count).Select(i => $"zzzz-{i}").ToArray() }));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Diff_dumps_refuses_an_empty_handle(string? handle) =>
        Assert.Equal("invalid-arguments", await _server.CallFailingAsync("diff_dumps", new { handles = (string?[])["zzzz-1", handle] }));

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(201, 0, 0)]
    [InlineData(20, -1, 0)]
    [InlineData(20, 0, -1)]
    public async Task An_out_of_range_diff_page_is_rejected(int maxItems, long minBytes, long minCount) =>
        Assert.Equal("invalid-arguments", await _server.CallFailingAsync("diff_dumps", new { handles = (string[])["zzzz-1", "zzzz-2"], maxItems, minBytes, minCount }));

    [Fact]
    public async Task An_unknown_diff_list_is_rejected() =>
        Assert.Equal("invalid-arguments", await _server.CallFailingAsync("diff_dumps", new { handles = (string[])["zzzz-1", "zzzz-2"], list = "roots" }));

    [Fact]
    public async Task Owners_that_are_not_measured_cannot_be_listed() =>
        Assert.Equal("invalid-arguments", await _server.CallFailingAsync("diff_dumps", new { handles = (string[])["zzzz-1", "zzzz-2"], list = "owners", owners = false }));

    [Fact]
    public async Task A_diff_of_handles_that_are_not_open_fails() =>
        Assert.Equal("unknown-handle", await _server.CallFailingAsync("diff_dumps", new { handles = (string[])["zzzz-1", "zzzz-2"] }));

    [Theory]
    [InlineData(0)]
    [InlineData(17)]
    public async Task What_if_takes_1_to_16_cuts(int count) =>
        Assert.Equal("invalid-arguments", await _server.CallFailingAsync("what_if", new { handle = "zzzz-1", cuts = Enumerable.Repeat("root:Shop.Cache.Entries", count).ToArray() }));

    [Theory]
    [InlineData("Shop.Cache.Entries")]
    [InlineData("root:")]
    [InlineData("field:Entries")]
    [InlineData("owner:05A8BE1074AD9528")]
    [InlineData("owner:05a8")]
    [InlineData(" ")]
    [InlineData(null)]
    public async Task A_cut_that_is_not_root_field_or_owner_text_is_rejected(string? cut) =>
        Assert.Equal("invalid-arguments", await _server.CallFailingAsync("what_if", new { handle = "zzzz-1", cuts = (string?[])[cut] }));

    [Theory]
    [InlineData(0, 0)]
    [InlineData(201, 0)]
    [InlineData(20, -1)]
    public async Task An_out_of_range_what_if_list_is_rejected(int maxItems, long minBytes) =>
        Assert.Equal("invalid-arguments", await _server.CallFailingAsync("what_if", new { handle = "zzzz-1", cuts = (string[])["root:Shop.Cache.Entries"], maxItems, minBytes }));

    [Fact]
    public async Task An_unknown_tool_is_a_protocol_error()
    {
        var error = await Assert.ThrowsAsync<McpProtocolException>(() => _server.CallAsync("delete_dump", new { handle = "zzzz-1" }));
        Assert.Equal(McpErrorCode.InvalidParams, error.ErrorCode);
    }

    [Fact]
    public async Task The_server_keeps_running_after_errors()
    {
        await _server.CallFailingAsync("analyze_dump", new { handle = "zzzz-1" });

        await _server.CallOkAsync("list_rules");
    }

    internal static JsonElement ErrorOf(CallToolResult result)
    {
        string text = McpServerProcess.TextOf(result);
        Assert.True(result.IsError, text);
        return JsonElement.Parse(text).GetProperty("error");
    }
}

/// <summary>Running out of memory is reported as a limit of the machine, not a bug, and the server lives on.</summary>
public sealed class ResourceLimitTests
{
    [Fact]
    public async Task Running_out_of_memory_while_a_dump_is_opened_is_a_resource_limit_and_the_server_keeps_serving()
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(
            environment: new Dictionary<string, string?> { [DumpMiner.Engine.EngineProtocol.OutOfMemoryOnVariable] = DumpMiner.Engine.EngineProtocol.Open });

        JsonElement error = ToolErrorTests.ErrorOf(await server.CallAsync("open_dump", new { path = typeof(ResourceLimitTests).Assembly.Location }));

        Assert.Equal(("resource-limit", "DumpMiner ran out of memory while it worked on the open request."), (error.GetProperty("code").GetString(), error.GetProperty("message").GetString()));
        Assert.StartsWith("This is a limit of the machine, not a bug:", error.GetProperty("hint").GetString(), StringComparison.Ordinal);
        await server.CallOkAsync("list_rules");
    }

    [Fact]
    public async Task Running_out_of_memory_while_the_heap_is_measured_leaves_the_handle_usable()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(
            environment: new Dictionary<string, string?> { [DumpMiner.Engine.EngineProtocol.OutOfMemoryOnVariable] = DumpMiner.Engine.EngineProtocol.Retained });
        string handle = (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;

        JsonElement error = ToolErrorTests.ErrorOf(await server.CallAsync("get_retained", new { handle }));

        Assert.Equal(("resource-limit", "DumpMiner ran out of memory while it worked on the retained request."), (error.GetProperty("code").GetString(), error.GetProperty("message").GetString()));
        await server.CallOkAsync("list_modules", new { handle });
    }
}

/// <summary>A dump file cut short says so, and never reads as a missing DAC.</summary>
public sealed class TruncatedDumpTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dumpminer-truncated-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task A_dump_cut_short_opens_without_its_runtime_and_is_not_analysed()
    {
        string source = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        long length = new FileInfo(source).Length;
        string dump = Cut(source, length / 2);
        string incomplete = string.Create(CultureInfo.InvariantCulture, $"This dump file is incomplete: it has {length / 2:N0} of the {length:N0} bytes its headers describe.");
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--offline"]);

        CallToolResult open = await server.CallAsync("open_dump", new { path = dump });
        if (open.IsError == true)
        {
            // A Mach-O core cut short may not open at all: then the file itself is the error, in the same words. Linux
            // and Windows dumps open, and their runtime is what cannot be read.
            JsonElement error = ToolErrorTests.ErrorOf(open);
            Assert.True(OperatingSystem.IsMacOS(), McpServerProcess.TextOf(open));
            Assert.Equal(("dump-truncated", incomplete), (error.GetProperty("code").GetString(), error.GetProperty("message").GetString()));
            return;
        }

        JsonElement opened = Assert.NotNull(open.StructuredContent);
        JsonElement analysis = await server.CallOkAsync("analyze_dump", new { handle = opened.GetProperty("handle").GetString() });

        JsonElement runtime = Assert.Single(opened.GetProperty("dump").GetProperty("runtimes").EnumerateArray());
        Assert.Equal("dump-truncated", runtime.GetProperty("errorCode").GetString());
        Assert.Equal(incomplete, runtime.GetProperty("error").GetString());
        JsonElement verdict = analysis.GetProperty("verdict");
        Assert.Equal("not-analyzed", verdict.GetProperty("kind").GetString());
        Assert.StartsWith("The dump was not analysed: the dump file is incomplete", verdict.GetProperty("text").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_dump_cut_inside_its_headers_is_a_dump_truncated_error()
    {
        string source = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        // A minidump's stream directory follows its 32-byte header and fits in a page, so a cut inside it keeps one entry
        // of it; the headers of an ELF or Mach-O core take more than a page.
        long at = IsMinidump(source) ? 32 + 12 + 4 : 4096;
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();

        JsonElement error = ToolErrorTests.ErrorOf(await server.CallAsync("open_dump", new { path = Cut(source, at) }));

        Assert.Equal("dump-truncated", error.GetProperty("code").GetString());
        Assert.StartsWith(
            string.Create(CultureInfo.InvariantCulture, $"This dump file is incomplete: it has {at:N0} bytes, but its headers describe at least "),
            error.GetProperty("message").GetString(),
            StringComparison.Ordinal);
        Assert.Equal("Copy it again, or take a new dump.", error.GetProperty("hint").GetString());
    }

    private static bool IsMinidump(string path)
    {
        Span<byte> magic = stackalloc byte[4];
        using FileStream file = File.OpenRead(path);
        file.ReadExactly(magic);
        return magic.SequenceEqual("MDMP"u8);
    }

    private string Cut(string source, long length)
    {
        string path = Path.Combine(_folder, "dump.dmp");
        File.Copy(source, path);
        using FileStream stream = File.Open(path, FileMode.Open, FileAccess.ReadWrite);
        stream.SetLength(length);
        return path;
    }
}

/// <summary>An engine that dies is reported, and the server lives on.</summary>
public sealed class EngineCrashTests
{
    [Fact]
    public async Task A_crashed_engine_is_an_engine_crashed_error_and_the_server_keeps_serving()
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(
            environment: new Dictionary<string, string?> { [DumpMiner.Engine.EngineProtocol.CrashOnVariable] = DumpMiner.Engine.EngineProtocol.Open });

        Assert.Equal("engine-crashed", await server.CallFailingAsync("open_dump", new { path = typeof(EngineCrashTests).Assembly.Location }));

        await server.CallOkAsync("list_rules");
    }

    [Fact]
    public async Task An_engine_that_crashes_reading_the_threads_leaves_the_handle_usable()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(
            environment: new Dictionary<string, string?> { [DumpMiner.Engine.EngineProtocol.CrashOnVariable] = DumpMiner.Engine.EngineProtocol.Threads });
        string handle = (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;

        Assert.Equal("engine-crashed", await server.CallFailingAsync("list_threads", new { handle }));

        await server.CallOkAsync("list_modules", new { handle });
    }

    [Fact]
    public async Task Closing_a_busy_dump_ends_its_request_instead_of_waiting_for_it()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(
            environment: new Dictionary<string, string?> { [DumpMiner.Engine.EngineProtocol.HangOnVariable] = DumpMiner.Engine.EngineProtocol.Analyze });
        string handle = (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;
        Task<string> analysis = server.CallFailingAsync("analyze_dump", new { handle });
        await Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);

        await server.CallOkAsync("close_dump", new { handle }).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal("unknown-handle", await analysis.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        Assert.Equal("unknown-handle", await server.CallFailingAsync("list_modules", new { handle }));
    }

    [Fact]
    public async Task Quick_tools_answer_while_an_analysis_keeps_the_dumps_engine_busy()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(
            environment: new Dictionary<string, string?> { [DumpMiner.Engine.EngineProtocol.HangOnVariable] = DumpMiner.Engine.EngineProtocol.Analyze });
        string handle = (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;
        Task<string> analysis = server.CallFailingAsync("analyze_dump", new { handle });
        await Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        Task<string> types = server.CallFailingAsync("list_types", new { handle });

        JsonElement threads = await server.CallOkAsync("list_threads", new { handle }).WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        await server.CallOkAsync("list_modules", new { handle }).WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

        Assert.NotEmpty(threads.GetProperty("groups").EnumerateArray());
        Assert.False(analysis.IsCompleted);
        Assert.False(types.IsCompleted);
        await server.CallOkAsync("close_dump", new { handle }).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Equal("unknown-handle", await analysis.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        Assert.Equal("unknown-handle", await types.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task An_analysis_that_runs_past_the_time_limit_reports_its_rules_as_cut_off_and_the_handle_still_works()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(
            // The limit also bounds open_dump, and reopening the dump after the engine is ended, which can take
            // seconds on a slow runner.
            ["--call-time-limit", "15"],
            environment: new Dictionary<string, string?> { [DumpMiner.Engine.EngineProtocol.HangOnVariable] = DumpMiner.Engine.EngineProtocol.Analyze });
        string handle = (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;

        // The hung engine ignores the cancellation, so the server ends it after the grace period.
        JsonElement overview = await server.CallOkAsync("analyze_dump", new { handle }).WaitAsync(TimeSpan.FromSeconds(120), TestContext.Current.CancellationToken);

        Assert.Equal("partial", overview.GetProperty("status").GetString());
        Assert.Equal("inconclusive", overview.GetProperty("verdict").GetProperty("kind").GetString());
        JsonElement[] rules = [.. overview.GetProperty("rules").EnumerateArray()];
        Assert.All(rules, rule => Assert.Equal(("cancelled", "time-limit"), (rule.GetProperty("outcome").GetString(), rule.GetProperty("reasonCode").GetString())));
        Assert.Contains("the engine process that ran it was ended", rules[0].GetProperty("message").GetString(), StringComparison.Ordinal);
        await server.CallOkAsync("list_modules", new { handle });
    }

    [Fact]
    public async Task Opening_a_dump_that_runs_past_the_time_limit_fails_with_time_limit()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(
            ["--call-time-limit", "1"],
            environment: new Dictionary<string, string?> { [DumpMiner.Engine.EngineProtocol.HangOnVariable] = DumpMiner.Engine.EngineProtocol.Open });

        Assert.Equal("time-limit", await server.CallFailingAsync("open_dump", new { path = dump }).WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_handle_outlives_a_crash_of_its_engine()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(
            environment: new Dictionary<string, string?> { [DumpMiner.Engine.EngineProtocol.CrashOnVariable] = "DM0001" });
        string handle = (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;

        // DM0001 completed, the rule after it was running when the engine crashed, and the others never started; the
        // message of the failed rule is DumpMiner's own, so it is kept.
        JsonElement[] rules = [.. (await server.CallOkAsync("analyze_dump", new { handle })).GetProperty("rules").EnumerateArray()];
        Assert.Equal("DM0001", rules[0].GetProperty("ruleId").GetString());
        Assert.DoesNotContain(rules[0].GetProperty("outcome").GetString(), (string[])["failed", "cancelled"]);
        Assert.Equal(("failed", "engine-crashed"), (rules[1].GetProperty("outcome").GetString(), rules[1].GetProperty("reasonCode").GetString()));
        Assert.StartsWith("The analysis engine stopped while the check ran", rules[1].GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.All(rules[2..], rule => Assert.Equal(("cancelled", "engine-crashed"), (rule.GetProperty("outcome").GetString(), rule.GetProperty("reasonCode").GetString())));

        // The next call starts a new engine for the same handle.
        await server.CallOkAsync("list_modules", new { handle });
    }
}
