// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.CrashContract;
using DumpMiner.PracticeDump;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>The practice dump: a program of its own that crashes, with none of the corpus's code in its process.</summary>
internal sealed class TeaShopScenario : Scenario
{
    public override string Name => "tea-shop";

    public override string Title => "A tea shop's nightly run crashes on an order without a customer";

    public override string Description =>
        "TeaShop mails the receipts of the day's 4,000 orders. 26 of them came from a marketplace, whose import sets no customer, " +
        "and ReceiptMailer.Send reads the customer's address of the first of these without a null check. Two other methods would fail " +
        "the same way. Releases of DumpMiner have this dump to practise on.";

    public override string Problem => "unhandled-exception";

    public override DumpTrigger Trigger => DumpTrigger.Crash;

    public override string OwnProgram => "TeaShop";

    public override JsonObject Arrange(ScenarioContext context)
    {
        TeaShopProgram program = new();
        JsonObject usages = UsageFacts.Of(program);
        program.Arrange();

        // It crashes on its main thread, whose ID is that of this process's: the runtime numbers its first threads alike in
        // each process, but not on each system. On Windows the finalizer's comes first.
        JsonObject crash = CrashFacts.Of(program, Environment.CurrentManagedThreadId, program.Label.Exception);
        crash[UsageFacts.Name] = usages;
        return new()
        {
            ["exceptionType"] = program.Label.Exception,
            ["throwingMethod"] = program.Label.Method,
            ["thread"] = crash["thread"]!.DeepClone(),
            ["crashes"] = new JsonArray(crash),
        };
    }

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        CrashFacts.ValueIsNamed ? [.. CrashFacts.Findings(facts, Problem), .. MissingValue(facts)] : CrashFacts.Findings(facts, Problem);

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts)
    {
        IReadOnlyList<ExpectedFinding> thrown = CrashFacts.Findings(facts, "exception-in-flight");
        return CrashFacts.ValueIsNamed ? thrown : [.. thrown, .. MissingValue(facts)];
    }

    // The orders without a customer among the others, and the code that makes them.
    private static IEnumerable<ExpectedFinding> MissingValue(JsonObject facts) => CrashFacts.MissingValueOf(facts, "TeaShop.Marketplace.Import");
}
