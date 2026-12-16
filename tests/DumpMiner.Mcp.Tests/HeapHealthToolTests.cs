// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Mcp;

namespace DumpMiner.Tests.Mcp;

/// <summary>
/// <c>list_strings</c>, <c>list_sync_blocks</c>, <c>verify_heap</c> and <c>get_out_of_memory</c>, and the liveness,
/// generation and method table filters of <c>list_types</c> and <c>list_objects</c>, on dumps of the corpus: each pages
/// what Core reads, and the text of strings stays withheld unless the server is started with
/// <c>--include-object-contents</c>.
/// </summary>
public sealed class HeapHealthToolTests
{
    private const string Case = "deadlock.net11.0";

    [Fact]
    public async Task Duplicate_strings_are_paged_with_their_text_withheld()
    {
        string dump = Dump(Case);
        StringReport expected = Read(dump, session => StringReport.Read(session, new StringOptions { Liveness = Liveness.All, MaxLength = 0, Top = 0 }, TestContext.Current.CancellationToken));

        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();
        string handle = await OpenAsync(server, dump);
        var (values, pages) = await PageAllAsync(server, "list_strings", "values", new JsonObject { ["handle"] = handle, ["liveness"] = "all", ["maxItems"] = 5 });

        Assert.Equal(Compact(JsonSerializer.Serialize(expected.Values!.Items, McpJsonContext.Default.IReadOnlyListStringValue)), values.ToJsonString());
        Assert.All(pages, page => Assert.Equal(
            page.GetProperty("values").EnumerateArray().Count(v => v.GetProperty("length").GetInt32() > 0),
            page.GetProperty("redactions").GetProperty("objectContents").GetInt32()));
        Assert.All(pages, page => Assert.Equal(0, page.GetProperty("thresholds").GetProperty("maxLength").GetInt32()));
        Assert.All(pages, page => Assert.DoesNotContain(page.GetProperty("next").EnumerateArray(), n => n.GetProperty("tool").GetString() == "find_roots"));
        Assert.True(pages.Count > 1);
    }

    [Fact]
    public async Task Duplicate_strings_show_their_text_when_object_contents_are_included()
    {
        string dump = Dump(Case);
        StringReport expected = Read(dump, session => StringReport.Read(session, new StringOptions { Top = 3 }, TestContext.Current.CancellationToken));

        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--include-object-contents"]);
        string handle = await OpenAsync(server, dump);
        JsonElement page = await server.CallOkAsync("list_strings", new { handle, maxItems = 3 });

        Assert.Equal(Compact(JsonSerializer.Serialize(expected.Values!.Items, McpJsonContext.Default.IReadOnlyListStringValue)), Compact(page.GetProperty("values").GetRawText()));
        Assert.All(expected.Values.Items, v => Assert.NotNull(v.Value));
        Assert.Equal(0, page.GetProperty("redactions").GetProperty("objectContents").GetInt32());
        JsonElement roots = Assert.Single(page.GetProperty("next").EnumerateArray(), n => n.GetProperty("tool").GetString() == "find_roots");
        Assert.Equal(expected.Values.Items[0].Example, roots.GetProperty("arguments").GetProperty("address").GetString());
    }

    [Fact]
    public async Task The_sync_block_table_is_paged_as_core_reads_it()
    {
        string dump = Dump("busy-lock.net11.0");
        SyncBlockReport expected = Read(dump, session => SyncBlockReport.Read(session, new SyncBlockOptions { Top = 0 }));

        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();
        string handle = await OpenAsync(server, dump);
        var (entries, pages) = await PageAllAsync(server, "list_sync_blocks", "entries", new JsonObject { ["handle"] = handle, ["maxItems"] = 1 });
        JsonElement held = await server.CallOkAsync("list_sync_blocks", new { handle, heldOnly = true, maxItems = 200 });

        Assert.Equal(Compact(JsonSerializer.Serialize(expected.Entries!.Items, McpJsonContext.Default.IReadOnlyListSyncBlockEntry)), entries.ToJsonString());
        // The runtime's library of .NET 11 on macOS lists no sync block, where the runtime's data descriptor lists them.
        string source = OperatingSystem.IsMacOS() ? "data-descriptor" : "data-access-library";
        Assert.Equal((expected.Total, expected.Held, source), (pages[^1].GetProperty("total").GetInt32(), pages[^1].GetProperty("held").GetInt32(), pages[^1].GetProperty("source").GetString()));
        Assert.Equal(expected.Entries.Items.Count(e => e.Held), held.GetProperty("entries").GetArrayLength());
        Assert.Contains(expected.Entries.Items, e => e.Waiting > 0);
    }

    [Fact]
    public async Task The_heap_check_and_the_out_of_memory_records_are_those_core_reads()
    {
        string healthy = Dump(Case);
        string failed = Dump("loh-fragmentation-oom.net11.0");
        HeapVerificationReport verification = Read(healthy, session => HeapVerificationReport.Read(session, new HeapVerificationOptions(), TestContext.Current.CancellationToken));
        OutOfMemoryReport oom = Read(failed, OutOfMemoryReport.Read);

        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();
        string healthyHandle = await OpenAsync(server, healthy);
        string failedHandle = await OpenAsync(server, failed);
        JsonElement check = await server.CallOkAsync("verify_heap", new { handle = healthyHandle });
        JsonElement records = await server.CallOkAsync("get_out_of_memory", new { handle = failedHandle });
        JsonElement none = await server.CallOkAsync("get_out_of_memory", new { handle = healthyHandle });

        Assert.Equal(("complete", verification.Objects, verification.Segments, verification.SyncBlocks), (check.GetProperty("status").GetString(), check.GetProperty("objects").GetInt64(), check.GetProperty("segments").GetInt32(), check.GetProperty("syncBlocks").GetInt32()));
        Assert.Empty(check.GetProperty("corruptions").EnumerateArray());
        Assert.Equal(0, check.GetProperty("page").GetProperty("total").GetInt32());
        Assert.Equal(Compact(JsonSerializer.Serialize(oom.Records, McpJsonContext.Default.IReadOnlyListOutOfMemoryRecord)), Compact(records.GetProperty("records").GetRawText()));
        Assert.Single(oom.Records);
        Assert.Empty(none.GetProperty("records").EnumerateArray());
    }

    [Fact]
    public async Task Types_by_method_table_lead_to_the_objects_of_one_and_carry_the_filters_along()
    {
        string dump = Dump(Case);

        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();
        string handle = await OpenAsync(server, dump);
        JsonElement types = await server.CallOkAsync("list_types", new { handle, liveness = "dead", generation = "gen0", byMethodTable = true, maxItems = 2 });
        JsonElement hint = types.GetProperty("next").EnumerateArray().Single(n => n.GetProperty("tool").GetString() == "list_objects");
        JsonElement more = types.GetProperty("next").EnumerateArray().Single(n => n.GetProperty("tool").GetString() == "list_types");
        JsonElement objects = await server.CallOkAsync("list_objects", hint.GetProperty("arguments"));
        JsonElement live = await server.CallOkAsync("list_types", new { handle, maxItems = 1 });

        JsonElement first = types.GetProperty("types")[0];
        Assert.Equal("dead", hint.GetProperty("arguments").GetProperty("liveness").GetString());
        Assert.Equal("gen0", hint.GetProperty("arguments").GetProperty("generation").GetString());
        Assert.Equal(first.GetProperty("methodTable").GetString(), hint.GetProperty("arguments").GetProperty("methodTable").GetString());
        Assert.True(more.GetProperty("arguments").GetProperty("byMethodTable").GetBoolean());
        Assert.Equal(first.GetProperty("count").GetInt64(), objects.GetProperty("page").GetProperty("total").GetInt64());
        Assert.All(objects.GetProperty("objects").EnumerateArray(), o => Assert.Equal("gen0", o.GetProperty("generation").GetString()));
        Assert.Equal(JsonValueKind.Object, types.GetProperty("allObjects").ValueKind);
        Assert.Equal(JsonValueKind.Null, live.GetProperty("allObjects").ValueKind);
        Assert.All(live.GetProperty("next").EnumerateArray(), n => Assert.False(n.GetProperty("arguments").TryGetProperty("liveness", out _)));
        Assert.Equal("invalid-arguments", await server.CallFailingAsync("list_objects", new { handle, type = "System.String", maxBytes = 10, minBytes = 20 }));
    }

    private static async Task<string> OpenAsync(McpServerProcess server, string dump) =>
        (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;

    // Every item of a paged list, a page at a time, and each page.
    private static async Task<(JsonArray Items, List<JsonElement> Pages)> PageAllAsync(McpServerProcess server, string tool, string property, JsonObject arguments)
    {
        var items = new JsonArray();
        var pages = new List<JsonElement>();
        string? next = null;
        do
        {
            var call = (JsonObject)arguments.DeepClone();
            if (next is not null)
            {
                call["cursor"] = next;
            }

            JsonElement page = await server.CallOkAsync(tool, call);
            pages.Add(page);
            foreach (JsonElement item in page.GetProperty(property).EnumerateArray())
            {
                items.Add(JsonNode.Parse(item.GetRawText()));
            }

            next = page.GetProperty("page").GetProperty("nextCursor").GetString();
        }
        while (next is not null);
        return (items, pages);
    }

    private static string Compact(string json) => JsonNode.Parse(json)!.ToJsonString();

    private static T Read<T>(string dump, Func<DumpSession, T> read)
    {
        using DumpSession session = DumpSession.Open(dump, cancellationToken: TestContext.Current.CancellationToken);
        return read(session);
    }

    private static string Dump(string corpusCase) =>
        CorpusToolTests.CorpusDumps().SingleOrDefault(d => Path.GetFileName(Path.GetDirectoryName(d)) == corpusCase) ?? throw CorpusToolTests.SkipNoCorpus();
}
