// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Evaluation;

namespace DumpMiner.Tests.Evaluation;

public sealed class NeutralNamesTests
{
    [Theory]
    [InlineData("DumpMiner.Corpus.Scenarios.DeadlockScenario+<>c__DisplayClass26_1.<Arrange>b__2", "Shop.Workload+<>c__DisplayClass26_1.<Setup>b__2")]
    [InlineData("DumpMiner.Corpus.ScenarioHost.Run", "ShopApp.Runner.Run")]
    [InlineData("DumpMiner.Corpus.ScenarioContext+<>c__DisplayClass3_0.<StartThread>b__0", "ShopApp.RunnerContext+<>c__DisplayClass3_0.<StartThread>b__0")]
    [InlineData("DumpMiner.Corpus.dll", "ShopApp.dll")]
    [InlineData("Threads 4 and 5 wait in DumpMiner.Corpus.Scenarios.Banking.Ledger.Transfer.", "Threads 4 and 5 wait in Shop.Banking.Ledger.Transfer.")]
    [InlineData("System.Threading.Monitor.Enter(System.Object)", "System.Threading.Monitor.Enter(System.Object)")]
    [InlineData("Other.DumpMiner.Corpus.Thing and DumpMiner.CorpusTools", "Other.DumpMiner.Corpus.Thing and DumpMiner.CorpusTools")]
    public void Corpus_names_become_neutral_and_come_back(string name, string neutral)
    {
        var names = new NeutralNames();

        string masked = names.Mask(name);

        Assert.Equal(neutral, masked);
        Assert.Equal(name, names.Restore(masked));
    }

    [Fact]
    public void Each_scenario_name_gets_its_own_neutral_name_for_the_whole_case()
    {
        var names = new NeutralNames();

        Assert.Equal("Shop.Workload.Wait", names.Mask("DumpMiner.Corpus.Scenarios.IdleScenario.Wait"));
        Assert.Equal("Workload2 Workload3 Setup Setup2", names.Mask("TimerLeakScenario _scenario ArrangeLeaked ArrangeLeakedThroughCallbacks"));
        Assert.Equal("Shop.Workload+<>c.<Setup2>b__0", names.Mask("DumpMiner.Corpus.Scenarios.IdleScenario+<>c.<ArrangeLeakedThroughCallbacks>b__0"));
        Assert.Equal("IdleScenario TimerLeakScenario _scenario", names.Restore("Workload Workload2 Workload3"));
    }

    [Fact]
    public void A_neutral_name_the_case_never_gave_stays_as_the_model_wrote_it()
    {
        var names = new NeutralNames();
        names.Mask("DumpMiner.Corpus.Scenarios.IdleScenario");

        Assert.Equal("Workload7 Setup", names.Restore("Workload7 Setup"));
    }

    [Theory]
    [InlineData("Shop.Cart")]
    [InlineData("Acme.Runner.Start")]
    [InlineData("Workload2")]
    public void A_dump_that_already_holds_a_neutral_name_is_refused(string name)
    {
        var names = new NeutralNames();

        Assert.Throws<NeutralNameException>(() => names.Mask(name));
    }

    [Fact]
    public void Json_strings_and_property_names_are_masked_and_other_values_kept()
    {
        var names = new NeutralNames();
        JsonNode document = JsonNode.Parse("""
            {"frames":["DumpMiner.Corpus.Scenarios.BusyLockScenario.Hold"],"count":3,"ok":true,"none":null,
             "byType":{"DumpMiner.Corpus.Scenarios.Stock.Warehouse":2}}
            """)!;

        JsonNode masked = names.Mask(document)!;

        Assert.Equal(
            """{"frames":["Shop.Workload.Hold"],"count":3,"ok":true,"none":null,"byType":{"Shop.Stock.Warehouse":2}}""",
            masked.ToJsonString());
        Assert.True(JsonNode.DeepEquals(document, names.Restore(masked)));
        Assert.Equal("DumpMiner.Corpus.Scenarios.BusyLockScenario.Hold", document["frames"]![0]!.GetValue<string>());
    }

    [Fact]
    public async Task Tools_show_neutral_names_and_get_the_dumps_own()
    {
        var inner = new RecordingTools(new JsonObject { ["type"] = "DumpMiner.Corpus.Scenarios.Banking.Account", ["frame"] = "DumpMiner.Corpus.Scenarios.DeadlockScenario.Lock" });
        var names = new NeutralNames();
        var tools = new NeutralNameTools(inner, names);

        ToolObservation observation = await tools.CallAsync("list_objects", new JsonObject { ["type"] = "Shop.Banking.Account", ["maxItems"] = 5 }, TestContext.Current.CancellationToken);

        Assert.Equal("""{"type":"Shop.Banking.Account","frame":"Shop.Workload.Lock"}""", observation.Document!.ToJsonString());
        Assert.Equal("""{"type":"DumpMiner.Corpus.Scenarios.Banking.Account","maxItems":5}""", inner.Arguments!.ToJsonString());
        Assert.Equal("DumpMiner.Corpus.Scenarios.DeadlockScenario", names.Restore("Shop.Workload"));
    }

    [Fact]
    public async Task Tools_mask_the_message_and_hint_of_a_failed_call()
    {
        var inner = new RecordingTools(null, new ErrorDetail { Code = ErrorCode.UnknownItem, Message = "No type DumpMiner.Corpus.Scenarios.IdleScenario.", Hint = "Try DumpMiner.Corpus.ScenarioHost." });
        var tools = new NeutralNameTools(inner, new NeutralNames());

        ToolObservation observation = await tools.CallAsync("list_objects", [], TestContext.Current.CancellationToken);

        Assert.Null(observation.Document);
        Assert.Equal("No type Shop.Workload.", observation.Error!.Message);
        Assert.Equal("Try ShopApp.Runner.", observation.Error.Hint);
        Assert.Equal(ErrorCode.UnknownItem, observation.Error.Code);
    }

    private sealed class RecordingTools(JsonNode? document, ErrorDetail? error = null) : IInvestigationTools
    {
        public JsonObject? Arguments { get; private set; }

        public string DumpName => "dump.dmp";

        public IReadOnlyList<InvestigationTool> Tools { get; } = [new("list_objects", "Lists objects.", JsonElement.Parse("{}"))];

        public Task<ToolObservation> CallAsync(string tool, JsonObject arguments, CancellationToken cancellationToken)
        {
            Arguments = arguments;
            return Task.FromResult(new ToolObservation(document?.DeepClone(), error));
        }
    }
}
