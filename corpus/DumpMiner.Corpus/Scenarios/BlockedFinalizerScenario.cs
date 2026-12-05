// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>A finalizer blocks forever, so every later finalizable object waits in the queue.</summary>
internal sealed class BlockedFinalizerScenario : Scenario
{
    private const int Queued = 10_000;

    public override string Name => "blocked-finalizer";

    public override string Title => "Finalizer thread blocked, finalization queue growing";

    public override string Description =>
        "The finalizer of one NativeHandleWrapper waits for an event that is never set, which blocks the " +
        "runtime's single finalizer thread. 10,000 more wrappers become unreachable after that; they sit in " +
        "the finalization queue and their memory is never reclaimed.";

    public override string Problem => "blocked-finalizer";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new(Problem, [Subject.Method(facts["blockingMethod"]!.GetValue<string>())])];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
        [new("finalizer-backlog", [Subject.Type(facts["blockedType"]!.GetValue<string>())])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        CreateGarbage(1);
        GC.Collect();
        ScenarioContext.WaitUntil(() => Interop.NativeHandleWrapper.FinalizerBlocked.IsSet, "the finalizer thread is blocked");

        CreateGarbage(Queued);
        GC.Collect();
        GC.Collect();

        return new JsonObject
        {
            ["blockedType"] = typeof(Interop.NativeHandleWrapper).FullName,
            ["blockingMethod"] = "DumpMiner.Corpus.Scenarios.Interop.NativeHandleWrapper.Finalize",
            ["minimumQueued"] = Queued,
        };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CreateGarbage(int count)
    {
        for (int i = 0; i < count; i++)
        {
            _ = new Interop.NativeHandleWrapper();
        }
    }
}
