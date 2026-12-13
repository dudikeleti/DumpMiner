// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using ModelContextProtocol.Protocol;

namespace DumpMiner.Tests.Mcp;

/// <summary>
/// <c>get_stack</c> on a deadlock from the corpus: the frames the command-line tool reads, a page at a time, with source
/// files reduced to their names unless the server is started with <c>--include-paths</c>.
/// </summary>
public sealed class StackToolTests
{
    private const string Case = "deadlock.net11.0";

    [Fact]
    public async Task The_thread_list_leads_to_a_stack_read_a_page_at_a_time_with_source_files_reduced_to_their_names()
    {
        string dump = Dump();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--offline"]);
        string handle = (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;
        int thread = Hint(await server.CallOkAsync("list_threads", new { handle }), "get_stack").GetProperty("thread").GetInt32();
        StackReport expected = CliStack(dump, thread);

        List<JsonElement> frames = [];
        JsonElement page = await server.CallOkAsync("get_stack", new { handle, thread, maxItems = 3 });
        Assert.Equal((thread, true), (page.GetProperty("thread").GetProperty("managedThreadId").GetInt32(), page.GetProperty("redactions").GetProperty("paths").GetBoolean()));
        while (true)
        {
            frames.AddRange(page.GetProperty("frames").EnumerateArray());
            Assert.Equal(expected.Frames!.Total, page.GetProperty("page").GetProperty("total").GetInt32());
            if (page.GetProperty("page").GetProperty("nextCursor").GetString() is not { } cursor)
            {
                break;
            }

            JsonElement more = Hint(page, "get_stack");
            Assert.Equal((thread, cursor), (more.GetProperty("thread").GetInt32(), more.GetProperty("cursor").GetString()));
            page = await server.CallOkAsync("get_stack", new { handle, thread, maxItems = 3, cursor });
        }

        Assert.Equal(expected.Frames!.Items.Select(f => (f.Index, f.StackPointer, f.Name)), frames.Select(f => (f.GetProperty("index").GetInt32(), f.GetProperty("stackPointer").GetString()!, f.GetProperty("name").GetString()!)));
        Assert.Equal(expected.Frames.Items.Select(f => f.Source is { } s ? $"{Path.GetFileName(s.File)}:{s.Line}" : null), frames.Select(SourceOf));
        Assert.Contains(frames, f => SourceOf(f) is not null);
    }

    [Fact]
    public async Task The_user_can_start_the_server_to_include_source_paths()
    {
        string dump = Dump();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--offline", "--include-paths"]);
        string handle = (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;
        int thread = Hint(await server.CallOkAsync("list_threads", new { handle }), "get_stack").GetProperty("thread").GetInt32();

        JsonElement stack = await server.CallOkAsync("get_stack", new { handle, thread, maxItems = 100 });

        Assert.False(stack.GetProperty("redactions").GetProperty("paths").GetBoolean());
        Assert.Equal(
            CliStack(dump, thread).Frames!.Items.Select(f => f.Source is { } s ? $"{s.File}:{s.Line}" : null),
            stack.GetProperty("frames").EnumerateArray().Select(SourceOf));
    }

    [Fact]
    public async Task A_thread_the_dump_does_not_have_is_an_error_that_says_where_ids_come_from()
    {
        string dump = Dump();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--offline"]);
        string handle = (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;

        CallToolResult result = await server.CallAsync("get_stack", new { handle, thread = 999_999 });

        Assert.True(result.IsError);
        JsonElement error = JsonElement.Parse(McpServerProcess.TextOf(result)).GetProperty("error");
        Assert.Equal("unknown-thread", error.GetProperty("code").GetString());
        Assert.Contains("list_threads", error.GetProperty("hint").GetString(), StringComparison.Ordinal);
    }

    private static string? SourceOf(JsonElement frame) =>
        frame.GetProperty("source") is { ValueKind: JsonValueKind.Object } source
            ? string.Create(CultureInfo.InvariantCulture, $"{source.GetProperty("file").GetString()}:{source.GetProperty("line").GetInt32()}")
            : null;

    // The arguments of the one call of this tool that a result suggests next.
    private static JsonElement Hint(JsonElement view, string tool) =>
        view.GetProperty("next").EnumerateArray().Single(h => h.GetProperty("tool").GetString() == tool).GetProperty("arguments");

    private static StackReport CliStack(string dump, int thread)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(["stack", dump, "--thread", thread.ToString(CultureInfo.InvariantCulture), "--top", "0", "--offline", "--json"], output, error, TestContext.Current.CancellationToken);
        Assert.True(exitCode == CliApp.Success, error.ToString());
        return JsonSerializer.Deserialize(output.ToString(), AnalysisJsonContext.Default.StackReport)!;
    }

    private static string Dump() =>
        CorpusToolTests.CorpusDumps().SingleOrDefault(d => Path.GetFileName(Path.GetDirectoryName(d)) == Case) ?? throw CorpusToolTests.SkipNoCorpus();
}
