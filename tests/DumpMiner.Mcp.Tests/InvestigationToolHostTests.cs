// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Engine;
using DumpMiner.Mcp;

namespace DumpMiner.Tests.Mcp;

/// <summary>The MCP tools as an investigating model calls them, in this process, on corpus dumps.</summary>
public sealed partial class InvestigationToolHostTests
{
    [Fact]
    public async Task A_missing_dump_is_an_error_that_says_so()
    {
        EngineException failure = await Assert.ThrowsAsync<EngineException>(() => InvestigationToolHost.OpenAsync(
            Path.Combine(Path.GetTempPath(), "no-such-dump.dmp"), Settings(), cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(ErrorCode.DumpNotFound, failure.Error.Code);
    }

    [Fact]
    public async Task An_unknown_hidden_rule_is_refused()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => InvestigationToolHost.OpenAsync(
            Path.Combine(Path.GetTempPath(), "no-such-dump.dmp"), Settings(), ["DM9999"], cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_model_gets_the_tools_that_read_the_dump_without_the_handle()
    {
        await using InvestigationToolHost host = await Open("deadlock.net11.0");

        Assert.Equal(["get_finding", "get_evidence", "list_threads", "list_locks", "list_types", "list_objects", "get_object", "find_roots", "get_retained", "what_if", "list_modules"], host.Tools.Select(t => t.Name));
        Assert.Equal([.. host.Tools.Select(t => t.Name), "list_exceptions", "list_handles", "get_finalizer_queue", "list_segments", "get_metadata", "list_async", "get_threadpool", "list_timers", "list_sync_blocks", "list_fields", "query_heap", "find_usages"],
            host.QuestionTools.Select(t => t.Name));
        Assert.All(host.QuestionTools, t => Assert.False(JsonNode.Parse(t.Arguments.GetRawText())!["properties"]!.AsObject().ContainsKey("handle")));
        Assert.All(host.QuestionTools, t => Assert.DoesNotContain("handle", JsonNode.Parse(t.Arguments.GetRawText())!["required"]!.ToJsonString(), StringComparison.Ordinal));
        Assert.Equal("dump.dmp", host.DumpName);

        ToolObservation refused = await host.CallAsync("list_rules", [], TestContext.Current.CancellationToken);
        Assert.Equal(ErrorCode.InvalidArguments, refused.Error?.Code);
    }

    [Fact]
    public async Task Calls_get_shorter_pages_and_only_suggest_calls_the_model_can_make()
    {
        await using InvestigationToolHost host = await Open("deadlock.net11.0");

        ToolObservation analysis = await host.CallAsync("analyze_dump", [], TestContext.Current.CancellationToken);
        ToolObservation threads = await host.CallAsync("list_threads", [], TestContext.Current.CancellationToken);
        ToolObservation memory = await host.CallAsync("get_memory", [], TestContext.Current.CancellationToken);

        Assert.Contains(analysis.Document!["findings"]!.AsArray(), f => f!["problem"]!.GetValue<string>() == "deadlock");
        Assert.NotNull(analysis.Document["rules"]);
        Assert.InRange(threads.Document!["groups"]!.AsArray().Count, 1, 10);
        Assert.All(threads.Document["groups"]!.AsArray(), g => Assert.InRange(g!["frames"]!.AsArray().Count, 0, 12));
        string[] suggested = [.. new[] { analysis, threads, memory }.SelectMany(o => o.Document!["next"]?.AsArray() ?? []).Select(n => n!["tool"]!.GetValue<string>())];
        Assert.DoesNotContain("analyze_dump", suggested);
        Assert.DoesNotContain("list_rules", suggested);
    }

    [Fact]
    public async Task A_hidden_rule_does_not_run_and_no_rule_outcome_is_shown()
    {
        await using InvestigationToolHost host = await Open("deadlock.net11.0", ["DM0003"]);

        ToolObservation analysis = await host.CallAsync("analyze_dump", [], TestContext.Current.CancellationToken);

        JsonObject document = analysis.Document!.AsObject();
        Assert.False(document.ContainsKey("rules"));
        Assert.DoesNotContain(document["findings"]!.AsArray(), f => f!["ruleId"]!.GetValue<string>() == "DM0003");
        Assert.DoesNotContain("DM0003", document.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Ruled out", document["verdict"]!["text"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Holding_out_no_rule_looks_like_holding_out_one()
    {
        await using InvestigationToolHost none = await Open("idle.net11.0", []);
        await using InvestigationToolHost shown = await Open("idle.net11.0");

        JsonObject analysis = (await none.CallAsync("analyze_dump", [], TestContext.Current.CancellationToken)).Document!.AsObject();
        JsonObject full = (await shown.CallAsync("analyze_dump", [], TestContext.Current.CancellationToken)).Document!.AsObject();

        Assert.False(analysis.ContainsKey("rules"));
        Assert.Equal(
            "No known problem was found. Only the problems the checks look for were checked, so this does not show that the process is healthy.",
            analysis["verdict"]!["text"]!.GetValue<string>());
        Assert.True(full.ContainsKey("rules"));
        int rules = full["rules"]!.AsArray().Count;
        Assert.Contains(
            string.Create(CultureInfo.InvariantCulture, $"Ruled out {rules} of {rules} checks."),
            full["verdict"]!["text"]!.GetValue<string>(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Once_the_analysis_shows_no_findings_their_tools_are_not_offered()
    {
        await using InvestigationToolHost idle = await Open("idle.net11.0", []);
        await using InvestigationToolHost deadlock = await Open("deadlock.net11.0");

        await idle.CallAsync("analyze_dump", [], TestContext.Current.CancellationToken);
        await deadlock.CallAsync("analyze_dump", [], TestContext.Current.CancellationToken);

        Assert.DoesNotContain(idle.Tools, t => t.Name is "get_finding" or "get_evidence");
        Assert.Contains(deadlock.Tools, t => t.Name == "get_finding");
        Assert.Contains(deadlock.Tools, t => t.Name == "get_evidence");
    }

    [Fact]
    public async Task A_limit_past_its_range_is_the_range_s_end()
    {
        await using InvestigationToolHost host = await Open("deadlock.net11.0");

        ToolObservation all = await host.CallAsync("list_threads", new JsonObject { ["maxItems"] = 1_000_000_000_000_000, ["maxFrames"] = 0 }, TestContext.Current.CancellationToken);

        Assert.Null(all.Error);
        Assert.All(all.Document!["groups"]!.AsArray(), g => Assert.Single(g!["frames"]!.AsArray()));
    }

    [Theory]
    [InlineData("\"0x...\"")]
    [InlineData("null")]
    [InlineData("\"0x0\"")]
    [InlineData("\"0x00007FF6F8A00000\"")]
    public async Task An_address_that_no_result_showed_is_refused_with_where_addresses_come_from(string address)
    {
        await using InvestigationToolHost host = await Open("deadlock.net11.0");
        await host.CallAsync("list_threads", [], TestContext.Current.CancellationToken);

        ToolObservation refused = await host.CallAsync("get_object", new JsonObject { ["address"] = JsonNode.Parse(address) }, TestContext.Current.CancellationToken);
        ToolObservation roots = await host.CallAsync("find_roots", new JsonObject { ["address"] = JsonNode.Parse(address) }, TestContext.Current.CancellationToken);
        ToolObservation method = await host.CallAsync("get_method", new JsonObject { ["address"] = JsonNode.Parse(address) }, TestContext.Current.CancellationToken);

        Assert.Equal((ErrorCode.InvalidArguments, ErrorCode.InvalidArguments, ErrorCode.InvalidArguments), (refused.Error?.Code, roots.Error?.Code, method.Error?.Code));
        Assert.StartsWith("No result of this investigation shows a method at ", method.Error!.Message, StringComparison.Ordinal);
        Assert.Contains("question is about", method.Error.Hint, StringComparison.Ordinal);
        Assert.StartsWith("No result of this investigation shows an object at ", refused.Error!.Message, StringComparison.Ordinal);
        Assert.Contains("list_objects", refused.Error.Hint, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_address_a_result_showed_is_read_in_any_case_and_width()
    {
        await using InvestigationToolHost host = await Open("deadlock.net11.0");
        ToolObservation locks = await host.CallAsync("list_locks", [], TestContext.Current.CancellationToken);
        string address = locks.Document!["locks"]![0]!["lockObject"]!["address"]!.GetValue<string>();

        ToolObservation read = await host.CallAsync("get_object", new JsonObject { ["address"] = $"0x{ulong.Parse(address[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture):X16}" }, TestContext.Current.CancellationToken);

        Assert.Null(read.Error);
        Assert.Equal(address, read.Document!["target"]!["address"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_question_about_values_goes_from_the_fields_to_the_groups_to_an_object()
    {
        const string Order = "DumpMiner.Corpus.Scenarios.Marketplace.Order";
        await using InvestigationToolHost host = await Open("stored-orders.net11.0");

        ToolObservation fields = await host.CallAsync("list_fields", new JsonObject { ["type"] = Order }, TestContext.Current.CancellationToken);
        ToolObservation groups = await host.CallAsync("query_heap", Offered(fields), TestContext.Current.CancellationToken);
        ToolObservation objects = await host.CallAsync("query_heap", new JsonObject { ["type"] = Order, ["where"] = new JsonArray("Units > 0"), ["ready"] = null }, TestContext.Current.CancellationToken);
        ToolObservation read = await host.CallAsync("get_object", new JsonObject { ["address"] = groups.Document!["groups"]![0]!["example"]!.DeepClone() }, TestContext.Current.CancellationToken);
        ToolObservation text = await host.CallAsync("query_heap", new JsonObject { ["type"] = Order, ["where"] = new JsonArray("TenantId = north") }, TestContext.Current.CancellationToken);
        ToolObservation wrong = await host.CallAsync("query_heap", new JsonObject { ["type"] = Order, ["groupBy"] = new JsonArray("State") }, TestContext.Current.CancellationToken);

        Assert.Equal("Status", groups.Document["query"]!["groupBy"]![0]!.GetValue<string>());
        Assert.Equal(10, objects.Document!["objects"]!.AsArray().Count);
        Assert.Null(read.Error);
        Assert.Equal((ErrorCode.InvalidArguments, ErrorCode.InvalidArguments), (text.Error?.Code, wrong.Error?.Code));
        Assert.Contains("withheld", text.Error!.Message, StringComparison.Ordinal);
        Assert.Contains("Status", wrong.Error!.Message, StringComparison.Ordinal);

        // A model can make every call that a result or an error names.
        string[] offered = [.. host.QuestionTools.Select(static t => t.Name)];
        Assert.All([fields, groups, objects], o => Assert.All(o.Document!["next"]!.AsArray(), n => Assert.Contains(n!["tool"]!.GetValue<string>(), offered)));
        Assert.All(ToolNames().Matches($"{wrong.Error.Hint} {host.QuestionTools.Single(static t => t.Name == "query_heap").Description}"), m => Assert.Contains(m.Value, offered));

        static JsonObject Offered(ToolObservation result) =>
            Without(result.Document!["next"]!.AsArray().Single(static n => n!["tool"]!.GetValue<string>() == "query_heap")!["arguments"]!.DeepClone().AsObject());

        static JsonObject Without(JsonObject arguments)
        {
            arguments.Remove("handle");
            return arguments;
        }
    }

    [Fact]
    public async Task A_question_about_a_frame_s_method_reads_its_code_and_suggests_no_call_the_model_cannot_make()
    {
        string pointer;
        await using (InvestigationToolHost other = await Open("deadlock.net11.0"))
        {
            ToolObservation threads = await other.CallAsync("list_threads", [], TestContext.Current.CancellationToken);
            pointer = threads.Document!["groups"]!.AsArray().SelectMany(g => g!["frames"]!.AsArray())
                .First(f => f!["name"]?.GetValue<string>()?.EndsWith(".Transfer", StringComparison.Ordinal) == true)!["instructionPointer"]!.GetValue<string>();
        }

        await using InvestigationToolHost host = await Open("deadlock.net11.0");
        PlannedCall call = host.PlaceCalls(new InvestigationPlace { Kind = PlaceKind.Method, Value = pointer })[0];
        ToolObservation method = await host.CallAsync(call.Tool, call.Arguments, TestContext.Current.CancellationToken);
        ToolObservation all = await host.CallAsync(call.Tool, new JsonObject { ["address"] = pointer, ["maxItems"] = 1 }, TestContext.Current.CancellationToken);

        Assert.Null(method.Error);
        Assert.EndsWith(".Transfer", method.Document!["method"]!["name"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.InRange(method.Document["il"]!["instructions"]!.AsArray().Count, 1, 100);
        Assert.Empty(all.Document!["next"]!.AsArray());
        Assert.DoesNotContain(host.QuestionTools, t => t.Name is "get_method" or "decompile");
    }

    [Fact]
    public async Task A_question_about_a_place_opens_with_the_calls_that_show_it()
    {
        await using InvestigationToolHost host = await Open("deadlock.net11.0");

        string Planned(PlaceKind kind, string value) =>
            string.Join(" ", host.PlaceCalls(new InvestigationPlace { Kind = kind, Value = value }).Select(c => $"{c.Tool}{c.Arguments.ToJsonString()}"));

        Assert.Equal("""get_object{"address":"0x10"}""", Planned(PlaceKind.HeapObject, "0x10"));
        Assert.Equal("""list_locks{} get_object{"address":"0x20"}""", Planned(PlaceKind.Lock, "0x20"));
        Assert.Equal("""list_objects{"type":"Banking.Account"}""", Planned(PlaceKind.Type, "Banking.Account"));
        Assert.Equal("list_threads{}", Planned(PlaceKind.Thread, "7"));
        Assert.Equal("list_modules{}", Planned(PlaceKind.Module, "Shop.dll"));
        Assert.Equal("""get_finding{"findingId":"F1"}""", Planned(PlaceKind.Finding, "F1"));
        Assert.Equal("""get_evidence{"evidenceIds":["E2"]}""", Planned(PlaceKind.Evidence, "E2"));
        Assert.Equal("""get_method{"address":"0x7f00"} decompile{"target":"0x7f00"}""", Planned(PlaceKind.Method, "0x7f00"));
    }

    [Fact]
    public async Task The_object_a_question_is_about_is_read_although_no_result_showed_it_yet()
    {
        string address;
        await using (InvestigationToolHost other = await Open("deadlock.net11.0"))
        {
            ToolObservation locks = await other.CallAsync("list_locks", [], TestContext.Current.CancellationToken);
            address = locks.Document!["locks"]![0]!["lockObject"]!["address"]!.GetValue<string>();
        }

        await using InvestigationToolHost host = await Open("deadlock.net11.0");
        PlannedCall call = Assert.Single(host.PlaceCalls(new InvestigationPlace { Kind = PlaceKind.HeapObject, Value = address.ToUpperInvariant().Replace("0X", "0x", StringComparison.Ordinal) }));
        ToolObservation read = await host.CallAsync(call.Tool, call.Arguments, TestContext.Current.CancellationToken);

        Assert.Null(read.Error);
        Assert.Equal(address, read.Document!["target"]!["address"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_trace_that_a_result_shows_can_be_asked_of_the_users_sources_and_nothing_else_is_sent()
    {
        await using var server = new TraceSourcesTests.FakeServer();
        await using var sources = new TraceSources([new TraceSource(
            "apm",
            [new TraceCall("get_trace", JsonNode.Parse("""{"trace_id": "{traceId}", "span": "{spanId}", "at": "{start}"}""")!.AsObject())],
            server.ConnectAsync,
            null)]);
        await using InvestigationToolHost host = await Open("parked-threads.net11.0", traceSources: sources);
        Assert.DoesNotContain("get_trace", host.Tools.Select(t => t.Name));

        ToolObservation analysis = await host.CallAsync("analyze_dump", [], TestContext.Current.CancellationToken);

        string[] traces = [.. analysis.Document!["findings"]!.AsArray().SelectMany(f => f!["subjects"]!.AsArray())
            .Where(s => s!["kind"]!.GetValue<string>() == "trace").Select(s => s!["id"]!.GetValue<string>())];
        Assert.NotEmpty(traces);
        Assert.Single(host.Tools, t => t.Name == "get_trace");
        JsonNode suggestion = Assert.Single(analysis.Document["next"]!.AsArray(), n => n!["tool"]!.GetValue<string>() == "get_trace")!;
        Assert.Equal(traces[0], suggestion["arguments"]!["traceId"]!.GetValue<string>());
        Assert.Empty(server.Received);

        ToolObservation unseen = await host.CallAsync("get_trace", new JsonObject { ["source"] = "apm", ["traceId"] = "0af7651916cd43dd8448eb211c80319c" }, TestContext.Current.CancellationToken);
        ToolObservation otherSource = await host.CallAsync("get_trace", new JsonObject { ["source"] = "datadog", ["traceId"] = traces[0] }, TestContext.Current.CancellationToken);
        ToolObservation answered = await host.CallAsync("get_trace", new JsonObject { ["source"] = "apm", ["traceId"] = traces[0].ToUpperInvariant() }, TestContext.Current.CancellationToken);

        Assert.Equal(ErrorCode.InvalidArguments, unseen.Error?.Code);
        Assert.Equal(ErrorCode.InvalidArguments, otherSource.Error?.Code);
        Assert.Null(answered.Error);
        Assert.Equal("orders", answered.Document!["calls"]![0]!["result"]!["spans"]![0]!["service"]!.GetValue<string>());
        string[] activities = [.. analysis.Document["evidence"]!.AsObject().Where(e => e.Value!["kind"]!.GetValue<string>() == "activity").Select(e => e.Key)];
        ToolObservation read = await host.CallAsync("get_evidence", new JsonObject { ["evidenceIds"] = new JsonArray([.. activities.Select(id => JsonValue.Create(id))]) }, TestContext.Current.CancellationToken);
        JsonNode activity = read.Document!["evidence"]!.AsObject().Select(e => e.Value!).First(e => e["traceId"]!.GetValue<string>() == traces[0]);
        string start = DateTimeOffset.Parse(activity["startTime"]!.GetValue<string>(), CultureInfo.InvariantCulture).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        Assert.Equal([$$"""get_trace {"trace_id":"{{traces[0]}}","span":"{{activity["spanId"]}}","at":"{{start}}"}"""], server.Received);
    }

    private static McpServerSettings Settings() => new() { Engine = DumpMinerProcess.Engine(), Log = _ => { }, Offline = true };

    private static Task<InvestigationToolHost> Open(string id, IEnumerable<string>? hiddenRules = null, TraceSources? traceSources = null)
    {
        string dump = CorpusToolTests.CorpusDumps().SingleOrDefault(d => Path.GetFileName(Path.GetDirectoryName(d)) == id)
            ?? throw CorpusToolTests.SkipNoCorpus();
        return InvestigationToolHost.OpenAsync(dump, Settings(), hiddenRules, traceSources, TestContext.Current.CancellationToken);
    }

    [GeneratedRegex("(list|query|get|find|open)_[a-z]+")]
    private static partial Regex ToolNames();
}
