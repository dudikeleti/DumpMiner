// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Telemetry;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Trap: garbage piles up between dumps because no collection runs, but nothing is kept.</summary>
internal sealed class AllocationChurnSeries : Series
{
    // Room for the three batches and everything else the process allocates while it waits for the generator.
    private const long NoGCRegionBytes = 48L * 1024 * 1024;
    private const long NoGCRegionLargeObjectBytes = 16L * 1024 * 1024;

    public override string Name => "allocation-churn";

    public override string Title => "Garbage piles up between dumps, but nothing is kept (trap)";

    public override string Description =>
        "BatchEncoder allocates 20,000 arrays of 256 bytes and 16 arrays of 256 KiB in each step and keeps none of them. " +
        "The process runs in a no-GC region, so no collection frees the garbage: each dump holds about 9 MiB more dead " +
        "arrays than the one before, but the live objects do not change. Growth among dead objects is not growth.";

    public override string Problem => "none";

    public override IReadOnlyList<ExpectedFinding> Grown(JsonObject facts) => [];

    public override JsonObject Step(int step)
    {
        if (step == 1 && !GC.TryStartNoGCRegion(NoGCRegionBytes, NoGCRegionLargeObjectBytes))
        {
            throw new InvalidOperationException("The runtime could not enter a no-GC region.");
        }

        // On a thread that ends, so the arrays the batch referenced last are not on a live stack.
        ScenarioContext.StartThread("Encoder", BatchEncoder.EncodeBatch).Join();
        return new JsonObject
        {
            ["arrayType"] = "System.Byte[]",
            ["batches"] = step,
            ["garbageBytesPerBatchAtLeast"] = ((long)BatchEncoder.SmallObjects * BatchEncoder.SmallObjectBytes) + ((long)BatchEncoder.LargeBuffers * BatchEncoder.LargeBufferBytes),
            ["noGCRegion"] = GCSettings.LatencyMode == GCLatencyMode.NoGCRegion,
            ["gen0Collections"] = GC.CollectionCount(0),
        };
    }
}
