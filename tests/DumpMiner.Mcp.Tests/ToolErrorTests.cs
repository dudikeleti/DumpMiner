// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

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
    [InlineData("not a dump")]
    [InlineData("")]
    public async Task A_file_that_is_not_a_dump_is_dump_unreadable(string content)
    {
        string file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.dmp");
        await File.WriteAllTextAsync(file, content, TestContext.Current.CancellationToken);
        try
        {
            Assert.Equal("dump-unreadable", await _server.CallFailingAsync("open_dump", new { path = file }));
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
    public async Task A_call_that_runs_past_the_time_limit_is_stopped_and_the_handle_still_works()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(
            // The limit also bounds open_dump, and reopening the dump after the engine is ended, which can take
            // seconds on a slow runner.
            ["--call-time-limit", "15"],
            environment: new Dictionary<string, string?> { [DumpMiner.Engine.EngineProtocol.HangOnVariable] = DumpMiner.Engine.EngineProtocol.Analyze });
        string handle = (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;

        // The hung engine ignores the cancellation, so the server ends it after the grace period.
        CallToolResult result = await server.CallAsync("analyze_dump", new { handle }).WaitAsync(TimeSpan.FromSeconds(120), TestContext.Current.CancellationToken);

        JsonElement error = JsonElement.Parse(McpServerProcess.TextOf(result)).GetProperty("error");
        Assert.Equal("engine-crashed", error.GetProperty("code").GetString());
        Assert.Contains("limit of 15 seconds", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        await server.CallOkAsync("list_modules", new { handle });
    }

    [Fact]
    public async Task A_handle_outlives_a_crash_of_its_engine()
    {
        string dump = CorpusToolTests.CorpusDumps().FirstOrDefault() ?? throw CorpusToolTests.SkipNoCorpus();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(
            environment: new Dictionary<string, string?> { [DumpMiner.Engine.EngineProtocol.CrashOnVariable] = DumpMiner.Engine.EngineProtocol.Analyze });
        string handle = (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;

        Assert.Equal("engine-crashed", await server.CallFailingAsync("analyze_dump", new { handle }));

        // The next call starts a new engine for the same handle.
        await server.CallOkAsync("list_modules", new { handle });
    }
}
