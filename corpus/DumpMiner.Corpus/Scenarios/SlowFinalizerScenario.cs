// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Trap for blocked-finalizer rules: the finalizer is slow and the queue is long, but it makes progress.</summary>
internal sealed class SlowFinalizerScenario : Scenario
{
    private const int Queued = 5_000;
    private const int FinalizedBeforeReady = 3;

    public override string Name => "slow-finalizer";

    public override string Title => "Slow finalizer with a long queue, not blocked (trap)";

    public override string Description =>
        "Each SlowHandleWrapper finalizer sleeps 20 ms before it returns. 5,000 wrappers become unreachable at " +
        "once, so the finalization queue is long and the finalizer thread is always inside a finalizer, but it " +
        "finishes one object after another. A blocked-finalizer finding is a false positive.";

    public override string Problem => "none";

    public override IReadOnlyList<string> TrapFor => ["blocked-finalizer"];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
        [new("finalizer-backlog", [Subject.Type(facts["wrapperType"]!.GetValue<string>())])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        CreateGarbage(Queued);
        GC.Collect();
        ScenarioContext.WaitUntil(() => Interop.SlowHandleWrapper.Finalized >= FinalizedBeforeReady, "the finalizer makes progress");

        return new JsonObject
        {
            ["wrapperType"] = typeof(Interop.SlowHandleWrapper).FullName,
            ["finalizerMethod"] = "DumpMiner.Corpus.Scenarios.Interop.SlowHandleWrapper.Finalize",
            ["created"] = Queued,
            ["finalizedBeforeDump"] = Interop.SlowHandleWrapper.Finalized,
            ["minimumQueued"] = Queued / 2,
        };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CreateGarbage(int count)
    {
        for (int i = 0; i < count; i++)
        {
            _ = new Interop.SlowHandleWrapper();
        }
    }
}
