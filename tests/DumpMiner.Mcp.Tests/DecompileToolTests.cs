// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Dumps;

namespace DumpMiner.Tests.Mcp;

/// <summary>
/// <c>decompile</c> on the corpus's deadlock: the C# the CLI's <c>decompile</c> command writes, paged by lines, string
/// literals withheld unless the server is started with <c>--include-object-contents</c>, and targets that are no method,
/// no type or a whole module.
/// </summary>
public sealed class DecompileToolTests
{
    private const string Case = "deadlock.net11.0";
    private const string ScenarioType = "DumpMiner.Corpus.Scenarios.DeadlockScenario";

    [Fact]
    public async Task A_frame_decompiles_into_the_csharp_of_its_method()
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();
        string handle = (await server.CallOkAsync("open_dump", new { path = Dump() })).GetProperty("handle").GetString()!;
        JsonElement threads = await server.CallOkAsync("list_threads", new { handle, maxItems = 200, maxFrames = 200 });
        string address = threads.GetProperty("groups").EnumerateArray()
            .SelectMany(static g => g.GetProperty("frames").EnumerateArray())
            .First(static f => f.GetProperty("name").GetString()!.EndsWith("Ledger.Transfer", StringComparison.Ordinal))
            .GetProperty("instructionPointer").GetString()!;

        JsonElement view = await server.CallOkAsync("decompile", new { handle, target = address });

        Assert.Equal("method", view.GetProperty("item").GetProperty("kind").GetString());
        string code = view.GetProperty("code").GetString()!;
        Assert.Contains("lock (from)", code, StringComparison.Ordinal);
        Assert.Contains("lock (to)", code, StringComparison.Ordinal);
        Assert.Contains(view.GetProperty("next").EnumerateArray(), static n => n.GetProperty("tool").GetString() == "get_method");

        // Each page lists the ranges of IL that became its lines, counted from its own first line.
        JsonElement first = await server.CallOkAsync("decompile", new { handle, target = address, maxLines = 9 });
        string cursor = first.GetProperty("page").GetProperty("nextCursor").GetString()!;
        JsonElement second = await server.CallOkAsync("decompile", new { handle, target = address, maxLines = 9, cursor });
        string[] marked = [.. new[] { first, second }.SelectMany(static page =>
        {
            string[] lines = page.GetProperty("code").GetString()!.Split('\n');
            return page.GetProperty("sequencePoints").EnumerateArray().Select(p => p.GetProperty("line").GetInt32()).Select(line =>
            {
                Assert.InRange(line, 1, lines.Length);
                return lines[line - 1].Trim();
            }).ToArray();
        })];
        Assert.Contains("lock (from)", marked);
        Assert.Contains("lock (to)", marked);
        Assert.Contains("allHoldFirstLock.SignalAndWait();", marked);
    }

    [Fact]
    public async Task A_type_is_paged_by_lines_with_its_string_literals_withheld()
    {
        string dump = Dump();
        DecompileReport expected;
        using (DumpSession session = DumpSession.Open(dump, cancellationToken: TestContext.Current.CancellationToken))
        {
            expected = DecompileReport.Read(session, ScenarioType, new DecompileOptions { WithholdStrings = true }, TestContext.Current.CancellationToken);
        }

        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();
        string handle = (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;
        List<string> lines = [];
        string? cursor = null;
        do
        {
            JsonElement view = await server.CallOkAsync("decompile", cursor is null ? new { handle, target = ScenarioType, maxLines = 20 } : new { handle, target = ScenarioType, maxLines = 20, cursor });
            Assert.Equal(expected.WithheldStrings, view.GetProperty("redactions").GetProperty("objectContents").GetInt32());
            lines.AddRange(view.GetProperty("code").GetString()!.Split('\n'));
            cursor = view.GetProperty("page").TryGetProperty("nextCursor", out JsonElement next) && next.ValueKind == JsonValueKind.String ? next.GetString() : null;
        }
        while (cursor is not null);

        Assert.True(expected.WithheldStrings > 0);
        Assert.Equal(expected.Code!.TrimEnd('\n').Split('\n'), lines);
        Assert.DoesNotContain(lines, static l => l.Contains("\"checking\"", StringComparison.Ordinal));
        Assert.Contains(lines, static l => l.Contains($"\"{DecompileReport.WithheldString}\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task String_literals_are_shown_when_object_contents_are_included()
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--include-object-contents"]);
        string handle = (await server.CallOkAsync("open_dump", new { path = Dump() })).GetProperty("handle").GetString()!;

        JsonElement view = await server.CallOkAsync("decompile", new { handle, target = ScenarioType, maxLines = 2000 });

        Assert.Contains("\"checking\"", view.GetProperty("code").GetString()!, StringComparison.Ordinal);
        Assert.Equal(0, view.GetProperty("redactions").GetProperty("objectContents").GetInt32());
    }

    [Theory]
    [InlineData("0x10", "unknown-method")]
    [InlineData("DumpMiner.Corpus.Scenarios.NoSuchType", "unknown-type")]
    [InlineData("NoSuchModule.dll!DumpMiner.Corpus.Scenarios.DeadlockScenario", "unknown-type")]
    [InlineData("DumpMiner.Corpus.dll", "invalid-arguments")]
    public async Task A_target_that_is_no_method_or_type_fails(string target, string code)
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();
        string handle = (await server.CallOkAsync("open_dump", new { path = Dump() })).GetProperty("handle").GetString()!;

        Assert.Equal(code, await server.CallFailingAsync("decompile", new { handle, target }));
    }

    private static string Dump() =>
        CorpusToolTests.CorpusDumps().SingleOrDefault(d => Path.GetFileName(Path.GetDirectoryName(d)) == Case) ?? throw CorpusToolTests.SkipNoCorpus();
}
