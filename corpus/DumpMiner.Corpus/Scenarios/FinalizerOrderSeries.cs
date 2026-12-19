// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Finalization;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Trap, and a measurement: finalizable objects wait in the queue behind a held finalizer thread when one dump is
/// taken, and the next step releases the thread and notes the order their finalizers ran in, from the very state the
/// dump holds. The order a tool predicts from the first dump can be checked against it.
/// </summary>
internal sealed class FinalizerOrderSeries : Series
{
    private int collectionsAtDump;

    public override string Name => "finalizer-order";

    public override string Title => "Finalizers that run in the order the queue says (trap)";

    public override string Description =>
        "Steps 1 and 3 hold the finalizer thread in the finalizer of a Finalization.Gate while 12 objects become " +
        "garbage: ordinary ones (Finalization.Queued) and ones with a critical finalizer (Finalization.CriticalQueued), " +
        "in a fixed mix; one ordinary object has its finalizer turned off with GC.SuppressFinalize once it is queued. " +
        "The dump after the step shows them waiting. Steps 2 and 4 release the thread, wait for the finalizers and note " +
        "the order they ran in, with no collection between the dump and the release, so the queue ran as dumped. " +
        "Nothing is kept: the objects come and go, and nothing grows.";

    public override string Problem => "none";

    public override int Steps => 4;

    public override IReadOnlyList<ExpectedFinding> Grown(JsonObject facts) => [];

    public override JsonObject Step(int step) => step % 2 == 1 ? Queue() : Run();

    private JsonObject Queue()
    {
        Round.Fill();
        collectionsAtDump = GC.CollectionCount(0);
        return new JsonObject
        {
            ["pattern"] = Round.Pattern,
            ["queuedType"] = typeof(Queued).FullName,
            ["criticalType"] = typeof(CriticalQueued).FullName,
            ["gateType"] = typeof(Gate).FullName,
        };
    }

    private JsonObject Run()
    {
        // A collection after the dump could move the queue's entries; none should have run.
        int collectionsSinceDump = GC.CollectionCount(0) - collectionsAtDump;
        Gate.Release.Set();
        GC.WaitForPendingFinalizers();
        return new JsonObject
        {
            ["collectionsSinceDump"] = collectionsSinceDump,
            ["ran"] = new JsonArray([.. Ran.TakeAll().Select(static index => (JsonNode)index)]),
        };
    }
}
