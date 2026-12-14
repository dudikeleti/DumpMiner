// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using DumpMiner.Mcp;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace DumpMiner.Tests.Mcp;

/// <summary><c>reproduce_exception</c> through a real server started with <c>--allow-reproduce</c>.</summary>
public sealed class ReproduceToolTests
{
    private const string Case = "unhandled-exception.net11.0";

    [Fact]
    public async Task Only_a_server_started_with_allow_reproduce_offers_the_tool()
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--allow-reproduce"]);

        IList<McpClientTool> tools = await server.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);

        McpClientTool tool = tools.Single(t => t.Name == "reproduce_exception");
        using var published = JsonDocument.Parse(McpSchemas.ReproductionView.Open());
        Assert.True(JsonElement.DeepEquals(published.RootElement, tool.ProtocolTool.OutputSchema!.Value));
        Assert.True(tool.ProtocolTool.Annotations is { ReadOnlyHint: true, DestructiveHint: false, IdempotentHint: true, OpenWorldHint: false });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_tool_returns_what_reproduce_returns_with_exception_messages_withheld_unless_included(bool includeMessages)
    {
        string dump = CorpusToolTests.CorpusDumps().SingleOrDefault(d => Path.GetFileName(Path.GetDirectoryName(d)) == Case) ?? throw CorpusToolTests.SkipNoCorpus();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(
            ["--allow-reproduce", "--offline", .. includeMessages ? ["--include-exception-messages"] : Array.Empty<string>()]);
        string handle = (await Call(server, "open_dump", new { path = dump })).GetProperty("handle").GetString()!;

        JsonElement result = await Call(server, "reproduce_exception", new { handle });

        ReproduceReport cli = Cli("reproduce", dump, "--offline");
        var redactor = new McpRedactor(includePaths: false, includeExceptionMessages: includeMessages);
        string expected = redactor.Finish(JsonSerializer.SerializeToNode<IReadOnlyList<ReproducedFrame>>([.. cli.Frames.Select(redactor.Reproduced)], McpJsonContext.Default.IReadOnlyListReproducedFrame)!).ToJsonString();
        Assert.Equal(expected, JsonNode.Parse(result.GetProperty("frames").GetRawText())!.ToJsonString());
        Assert.Equal(cli.Reproduced, result.GetProperty("reproduced").GetBoolean());
        Assert.True(cli.Reproduced || Environment.GetEnvironmentVariable("DUMPMINER_REQUIRE_SANDBOX") != "1", $"This machine must make the sandbox: {cli.Sandbox.Unavailable}");
        Assert.Equal(includeMessages ? cli.Exception?.Message : null, result.GetProperty("exception").GetProperty("message").GetString());
        Assert.Equal(includeMessages ? 0 : 1 + cli.Frames.Count(f => f.Thrown?.Message is not null), result.GetProperty("redactions").GetProperty("exceptionMessages").GetInt32());
        Assert.All(result.GetProperty("program").EnumerateArray(), a => Assert.DoesNotContain('/', a.GetProperty("path").GetString() ?? string.Empty));
        if (cli.Reproduced)
        {
            JsonElement next = Assert.Single(result.GetProperty("next").EnumerateArray());
            Assert.Equal("decompile", next.GetProperty("tool").GetString());
        }
    }

    [Fact]
    public async Task A_folder_that_is_not_a_full_path_is_refused()
    {
        string dump = CorpusToolTests.CorpusDumps().SingleOrDefault(d => Path.GetFileName(Path.GetDirectoryName(d)) == Case) ?? throw CorpusToolTests.SkipNoCorpus();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--allow-reproduce", "--offline"]);
        string handle = (await Call(server, "open_dump", new { path = dump })).GetProperty("handle").GetString()!;

        CallToolResult result = await server.CallAsync("reproduce_exception", new { handle, @fixed = "build" });

        string text = McpServerProcess.TextOf(result);
        Assert.True(result.IsError == true, text);
        Assert.Equal(ErrorCode.InvalidArguments, JsonSerializer.Deserialize(text, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    private static async Task<JsonElement> Call(McpServerProcess server, string tool, object arguments)
    {
        CallToolResult result = await server.CallAsync(tool, arguments);
        Assert.False(result.IsError == true, McpServerProcess.TextOf(result));
        return result.StructuredContent!.Value;
    }

    private static ReproduceReport Cli(params string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run([.. arguments, "--json"], output, error, TestContext.Current.CancellationToken);
        // Where no sandbox can be made the frames are not run, and reproduce says so with its exit code.
        Assert.True(exitCode is CliApp.Success or CliApp.Incomplete, error.ToString());
        return JsonSerializer.Deserialize(output.ToString(), AnalysisJsonContext.Default.ReproduceReport)!;
    }
}
