// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Mcp;
using ModelContextProtocol.Protocol;

namespace DumpMiner.Tests.Mcp;

/// <summary>
/// <c>query_heap</c>, <c>list_fields</c> and <c>list_queries</c>. What Core answers is checked against the living
/// process elsewhere; these check that an agent gets the same answers, through arguments a model can write, and none of
/// the text it was not allowed to see.
/// </summary>
public sealed class HeapQueryToolTests
{
    private const string Orders = "stored-orders.net11.0";
    private const string Order = "DumpMiner.Corpus.Scenarios.Marketplace.Order";

    // A query of the whole heap matches tens of thousands of objects: its first pages are enough here.
    private const int MostPages = 3;

    public static TheoryData<string, bool> Cases
    {
        get
        {
            var data = new TheoryData<string, bool>();
            foreach (string dump in CorpusPart.Of(CorpusToolTests.CorpusDumps()).Where(static d => Facts(d).ContainsKey("queries")))
            {
                string id = Path.GetFileName(Path.GetDirectoryName(dump))!;
                data.Add(id, true);
                data.Add(id, false);
            }

            if (data.Count == 0)
            {
                data.Add("(no corpus)", true);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Every_question_asked_of_a_scenario_is_answered_as_Core_answers_it(string id, bool withContents)
    {
        string dump = Dump(id);
        using DumpSession session = DumpSession.Open(dump, cancellationToken: TestContext.Current.CancellationToken);
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(withContents ? ["--include-object-contents"] : []);
        string handle = await OpenAsync(server, dump);
        int answered = 0, refused = 0, drilled = 0;
        foreach (JsonNode? question in Facts(dump)["queries"]!.AsArray())
        {
            string name = question!["name"]!.GetValue<string>();
            (HeapQuery query, JsonObject arguments) = Asked(question["query"]!.AsObject());
            arguments["handle"] = handle;
            arguments["maxItems"] = Limits.MaxItems;
            HeapQueryReport expected;
            try
            {
                expected = HeapQueryReport.Read(session, query, new HeapQueryOptions { Top = 0, WithholdText = !withContents }, TestContext.Current.CancellationToken);
            }
            catch (WithheldTextException ex)
            {
                refused++;
                AssertRefused(await server.CallAsync("query_heap", arguments), ex.Message, "--include-object-contents");
                continue;
            }

            answered++;
            JsonObject result = JsonSerializer.SerializeToNode(expected, AnalysisJsonContext.Default.HeapQueryReport)!["result"]!.AsObject();
            string list = query.IsGrouped ? "groups" : "objects";
            JsonArray items = result[list]!["items"]!.AsArray();
            int at = 0;
            JsonElement? first = null;
            for (int page = 0; page < MostPages; page++)
            {
                JsonElement answer = await server.CallOkAsync("query_heap", arguments);
                first ??= answer;
                JsonNode actual = JsonNode.Parse(answer.GetRawText())!;
                JsonArray listed = actual[list]!.AsArray();
                string context = $"{name}, page {page}";
                Assert.True(JsonNode.DeepEquals(new JsonArray([.. items.Skip(at).Take(Limits.MaxItems).Select(static i => i!.DeepClone())]), listed), $"{context}: {listed.ToJsonString()}");
                Assert.All(["examined", "derivedNotExamined", "similarTypes", "notRead", "matched", "holders"], p => Assert.True(JsonNode.DeepEquals(result[p], actual[p]), $"{context}: {p} is {actual[p]?.ToJsonString()}"));
                Assert.True(JsonNode.DeepEquals(result["types"]!["items"], actual["types"]!["items"]), context);
                Assert.True(JsonNode.DeepEquals(result["groups"]?["distinct"], actual["distinct"]), context);
                Assert.Equal(items.Count, actual["page"]!["total"]!.GetValue<int>());
                Assert.Equal(withContents ? 0 : listed.SelectMany(i => i![query.IsGrouped ? "keys" : "values"]!.AsArray()).Count(static v => v!["kind"]!.GetValue<string>() == "text" && v["length"]!.GetValue<int>() > 0), actual["redactions"]!["objectContents"]!.GetValue<int>());
                Assert.True(withContents || !listed.ToJsonString().Contains("\"kind\":\"text\",\"text\":\"", StringComparison.Ordinal), context);

                at += listed.Count;
                if (actual["page"]!["nextCursor"] is not { } cursor)
                {
                    Assert.Equal(items.Count, at);
                    break;
                }

                arguments["cursor"] = cursor.DeepClone();
            }

            // The call offered for a group lists the objects the group counts, however the query was written.
            if (query.IsGrouped && first!.Value.GetProperty("next").EnumerateArray().FirstOrDefault(static n => n.GetProperty("reason").GetString()!.StartsWith("List the objects", StringComparison.Ordinal)) is { ValueKind: JsonValueKind.Object } offered)
            {
                drilled++;
                JsonElement members = await server.CallOkAsync(offered.GetProperty("tool").GetString()!, offered.GetProperty("arguments"));
                Assert.True(JsonNode.DeepEquals(items[0]!["objects"], JsonNode.Parse(members.GetProperty("matched").GetRawText())), $"{name}: the first group has {items[0]!["objects"]}, and the call offered for it finds {members.GetProperty("matched")}");
            }
        }

        Assert.NotEqual(0, answered);
        if (id.StartsWith("stored-orders", StringComparison.Ordinal))
        {
            Assert.NotEqual(0, drilled);
            Assert.Equal(withContents, refused == 0);
        }
    }

    [Fact]
    public async Task The_fields_of_a_type_are_paged_and_lead_to_a_query()
    {
        string dump = Dump(Orders);
        FieldListReport expected = Read(dump, session => FieldListReport.Read(session, new FieldListOptions { Type = Order }, TestContext.Current.CancellationToken));
        FieldListReport buyer = Read(dump, session => FieldListReport.Read(session, new FieldListOptions { Type = Order, Path = "Buyer.Address" }, TestContext.Current.CancellationToken));

        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();
        string handle = await OpenAsync(server, dump);
        JsonElement all = await server.CallOkAsync("list_fields", new { handle, type = Order });
        JsonElement some = await server.CallOkAsync("list_fields", new { handle, type = Order, nameContains = "total" });
        JsonElement address = await server.CallOkAsync("list_fields", new { handle, type = Order, path = "Buyer.Address" });
        List<string> paged = [];
        var arguments = new JsonObject { ["handle"] = handle, ["type"] = Order, ["maxItems"] = 7 };
        JsonElement page;
        do
        {
            page = await server.CallOkAsync("list_fields", arguments);
            paged.AddRange(page.GetProperty("fields").EnumerateArray().Select(static f => f.GetRawText()));
            arguments = page.GetProperty("next").EnumerateArray().Where(static n => n.GetProperty("tool").GetString() == "list_fields").Select(static n => JsonNode.Parse(n.GetProperty("arguments").GetRawText())!.AsObject()).SingleOrDefault();
        }
        while (arguments is not null);

        AssertSame(expected.Fields!, all.GetProperty("fields"));
        AssertSame(buyer.Fields!, address.GetProperty("fields"));
        AssertSame(expected.Fields!.Where(static f => f.Name.Contains("Total", StringComparison.Ordinal)), some.GetProperty("fields"));
        Assert.Equal(all.GetProperty("fields").EnumerateArray().Select(static f => f.GetRawText()), paged);
        Assert.Equal(expected.ComputedValues, all.GetProperty("computedValues").EnumerateArray().Select(static v => v.GetString()));
        Assert.Equal(expected.Types, all.GetProperty("types").EnumerateArray().Select(static t => t.GetString()));

        JsonElement offered = Assert.Single(all.GetProperty("next").EnumerateArray());
        JsonElement groups = await server.CallOkAsync(offered.GetProperty("tool").GetString()!, offered.GetProperty("arguments"));
        Assert.Contains("Paid", groups.GetProperty("groups").EnumerateArray().Select(static g => g.GetProperty("keys")[0].GetProperty("member").GetString()));

        static void AssertSame(IEnumerable<QueryField> fields, JsonElement listed) =>
            Assert.True(JsonNode.DeepEquals(JsonSerializer.SerializeToNode([.. fields], McpJsonContext.Default.IReadOnlyListQueryField), JsonNode.Parse(listed.GetRawText())), listed.GetRawText());
    }

    [Fact]
    public async Task A_name_the_dump_has_not_leads_to_one_it_has()
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();
        string handle = await OpenAsync(server, Dump(Orders));

        JsonElement noFields = await server.CallOkAsync("list_fields", new { handle, type = "Marketplace.Ordr" });
        JsonElement noObjects = await server.CallOkAsync("query_heap", new { handle, type = "Marketplace.Ordr" });
        JsonElement exact = await server.CallOkAsync("query_heap", new { handle, type = Order, groupBy = (string[])["Status"], sum = "Units" });
        JsonElement derived = await server.CallOkAsync("query_heap", Offered(exact, "query_heap", "derived"));

        Assert.All([noFields, noObjects], answer =>
        {
            Assert.Equal(0, answer.GetProperty("page").GetProperty("total").GetInt32());
            Assert.Contains(Order, answer.GetProperty("similarTypes").EnumerateArray().Select(static t => t.GetString()));
            Assert.Equal(answer.GetProperty("similarTypes")[0].GetString(), Offered(answer, "list_fields", "type").GetProperty("type").GetString());
        });

        // Objects of derived types were left out, which the answer says, and the call offered counts them too.
        Assert.Equal(exact.GetProperty("examined").GetInt64() + exact.GetProperty("derivedNotExamined").GetInt64(), derived.GetProperty("examined").GetInt64());
        Assert.NotEqual(0, exact.GetProperty("derivedNotExamined").GetInt64());
        Assert.Equal(exact.GetProperty("query").GetProperty("groupBy").GetRawText(), derived.GetProperty("query").GetProperty("groupBy").GetRawText());
        Assert.NotEqual(JsonValueKind.Null, derived.GetProperty("matched").GetProperty("sum").ValueKind);
    }

    [Fact]
    public async Task A_query_that_cannot_be_asked_says_what_can()
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();
        string handle = await OpenAsync(server, Dump(Orders));
        JsonElement page = await server.CallOkAsync("query_heap", new { handle, type = Order, maxItems = 1 });
        string cursor = page.GetProperty("page").GetProperty("nextCursor").GetString()!;

        AssertRefused(await server.CallAsync("query_heap", new { handle, type = Order, where = (string[])["Status = Payd"] }), "Cancelled, Draft, Submitted, Paid, Shipped", "list_fields");
        AssertRefused(await server.CallAsync("query_heap", new { handle, type = Order, groupBy = (string[])["Tenant"] }), "TenantId", "list_fields");
        AssertRefused(await server.CallAsync("query_heap", new { handle, type = Order, where = (string[])["Status"] }), "is not a condition", null);
        AssertRefused(await server.CallAsync("query_heap", new { handle, type = Order, set = (string[])["items=5"] }), "name one with ready", null);
        AssertRefused(await server.CallAsync("query_heap", new { handle, ready = "biggest-collections", type = Order }), "type writes another", null);
        AssertRefused(await server.CallAsync("query_heap", new { handle, ready = "biggest-collections", set = (string[])["size=5"] }), "items", null);
        AssertRefused(await server.CallAsync("query_heap", new { handle, ready = "repeated-keys" }), "needs type, key", null);
        AssertRefused(await server.CallAsync("query_heap", new { handle, type = Order, derived = true, maxItems = 1, cursor }), "cursor", null);
        AssertRefused(await server.CallAsync("list_fields", new { handle, type = Order, path = "Nobody" }), "Buyer", null);
    }

    /// <summary>A path the agent asks about is no secret from it, and the calls an answer offers have to ask the same.</summary>
    [Fact]
    public async Task A_path_the_agent_asks_about_stays_in_the_calls_offered()
    {
        string[] where = ["TenantId != \"/home/app/tenants/one\""];
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--include-object-contents"]);
        string handle = await OpenAsync(server, Dump(Orders));

        JsonElement orders = await server.CallOkAsync("query_heap", new { handle, type = Order, where, maxItems = 1 });
        JsonElement more = await server.CallOkAsync("query_heap", Offered(orders, "query_heap", "cursor"));
        JsonElement tenants = await server.CallOkAsync("query_heap", new { handle, type = Order, where, groupBy = (string[])["TenantId"], maxItems = 1 });
        JsonElement first = await server.CallOkAsync("query_heap", Offered(tenants, "query_heap", "show"));

        Assert.Equal("/home/app/tenants/one", orders.GetProperty("query").GetProperty("where")[0].GetProperty("value").GetString());
        Assert.NotEqual(orders.GetProperty("objects")[0].GetProperty("address").GetString(), more.GetProperty("objects")[0].GetProperty("address").GetString());
        Assert.Equal(orders.GetProperty("matched").GetRawText(), more.GetProperty("matched").GetRawText());
        Assert.Equal(tenants.GetProperty("groups")[0].GetProperty("objects").GetRawText(), first.GetProperty("matched").GetRawText());
    }

    [Fact]
    public async Task The_ready_made_queries_need_no_dump_and_are_those_a_model_can_name()
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();
        JsonElement catalog = await server.CallOkAsync("list_queries");
        JsonElement tool = (await server.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken)).Single(static t => t.Name == "query_heap").JsonSchema;

        Assert.True(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(QueryCatalog.Create(), McpJsonContext.Default.QueryCatalog), JsonNode.Parse(catalog.GetRawText())));
        Assert.Equal(
            [.. ReadyQueries.All.Select(static q => q.Name), null],
            tool.GetProperty("properties").GetProperty("ready").GetProperty("enum").EnumerateArray().Select(static v => v.GetString()));
    }

    // The arguments of the one call that an answer offers of a tool and that gives an argument.
    private static JsonElement Offered(JsonElement answer, string tool, string argument) =>
        answer.GetProperty("next").EnumerateArray().Single(n => n.GetProperty("tool").GetString() == tool && n.GetProperty("arguments").TryGetProperty(argument, out _)).GetProperty("arguments");

    // A corpus question as Core takes it, and as an agent writes it.
    private static (HeapQuery Query, JsonObject Arguments) Asked(JsonObject asked)
    {
        if (asked["ready"]?.GetValue<string>() is { } ready)
        {
            string[] settings = [.. asked["set"]!.AsObject().Select(static p => $"{p.Key}={(p.Value is JsonValue value && value.TryGetValue(out string? text) ? text : p.Value?.ToJsonString() ?? "null")}")];
            return (ReadyQueries.Get(ready).With(settings), new JsonObject { ["ready"] = ready, ["set"] = Texts(settings) });
        }

        HeapQuery query = HeapQuery.Parse(asked.ToJsonString());
        Assert.Null(query.From?.Generation);
        return (query, new JsonObject
        {
            ["type"] = query.From?.Type,
            ["derived"] = query.From?.Derived ?? false,
            ["liveness"] = AnalysisJsonContext.Wire(query.From?.Liveness ?? Liveness.Live),
            ["where"] = Texts(query.Where?.Select(static c => c.Write())),
            ["ignoreCase"] = query.Where?.Any(static c => c.IgnoreCase) ?? false,
            ["groupBy"] = Texts(query.GroupBy),
            ["minCount"] = query.MinCount,
            ["sum"] = query.Sum,
            ["orderBy"] = query.OrderBy,
            ["ascending"] = query.Descending == false,
            ["show"] = Texts(query.Show),
            ["holders"] = query.Holders,
        });

        static JsonArray? Texts(IEnumerable<string>? texts) => texts is null ? null : new JsonArray([.. texts.Select(static t => (JsonNode?)t)]);
    }

    private static void AssertRefused(CallToolResult result, string says, string? hint)
    {
        Assert.True(result.IsError);
        JsonElement error = JsonElement.Parse(McpServerProcess.TextOf(result)).GetProperty("error");
        Assert.Equal("invalid-arguments", error.GetProperty("code").GetString());
        Assert.Contains(says, error.GetProperty("message").GetString(), StringComparison.Ordinal);
        if (hint is not null)
        {
            Assert.Contains(hint, error.GetProperty("hint").GetString(), StringComparison.Ordinal);
        }
    }

    private static async Task<string> OpenAsync(McpServerProcess server, string dump) =>
        (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;

    private static T Read<T>(string dump, Func<DumpSession, T> read)
    {
        using DumpSession session = DumpSession.Open(dump, cancellationToken: TestContext.Current.CancellationToken);
        return read(session);
    }

    private static JsonObject Facts(string dump) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(dump)!, "labels.json")))!["facts"] as JsonObject ?? [];

    private static string Dump(string corpusCase) =>
        CorpusToolTests.CorpusDumps().SingleOrDefault(d => Path.GetFileName(Path.GetDirectoryName(d)) == corpusCase) ?? throw CorpusToolTests.SkipNoCorpus();
}
