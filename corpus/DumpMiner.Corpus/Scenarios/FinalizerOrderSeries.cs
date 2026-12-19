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
        "the order they ran in, and that no collection ran from the dump to the end of the run. Step 1 first runs one " +
        "such round unrecorded, so that what the process makes the first time it waits, writes or reads is made " +
        "before the first dump: every new object with a finalizer moves the first ready object to the end of the " +
        "queue. Nothing is kept: the objects come and go, and nothing grows.";

    public override string Problem => "none";

    public override int Steps => 4;

    public override IReadOnlyList<ExpectedFinding> Grown(JsonObject facts) => [];

    public override JsonObject Step(int step) => step % 2 == 1 ? Queue(warm: step == 1) : Run();

    private JsonObject Queue(bool warm)
    {
        if (warm)
        {
            // The objects with a finalizer that the console, the gate's wait and the round's code make the first time
            // they run are registered now, not between a dump and its run, where each would move the queue's entries.
            _ = Console.In;
            _ = Console.Out;
            Round.Fill();
            Gate.Release.Set();
            GC.WaitForPendingFinalizers();
            _ = Ran.TakeAll();
        }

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
        Gate.Release.Set();
        GC.WaitForPendingFinalizers();

        // A collection from the dump to the end of the run could move the queue's entries; none should have run.
        int collectionsSinceDump = GC.CollectionCount(0) - collectionsAtDump;
        return new JsonObject
        {
            ["collectionsSinceDump"] = collectionsSinceDump,
            ["ran"] = new JsonArray([.. Ran.TakeAll().Select(static index => (JsonNode)index)]),
        };
    }
}
