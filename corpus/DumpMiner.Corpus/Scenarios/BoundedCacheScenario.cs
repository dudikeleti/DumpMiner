// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime;
using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Trap for memory-growth rules: a cache as large as the unbounded one, but with eviction.</summary>
internal sealed class BoundedCacheScenario : Scenario
{
    private const int Added = 200;
    private const int EntryBytes = 1024 * 1024;

    public override string Name => "bounded-cache";

    public override string Title => "Large cache with eviction (trap)";

    public override string Description =>
        "ReportArchive keeps the 64 most recent reports, 1 MiB byte arrays, and evicts the oldest when it is full. " +
        "After 200 reports it holds 64 MiB on the large object heap, the same as the unbounded cache, but it " +
        "has stopped growing: a memory-growth or leak finding is a false positive.";

    public override string Problem => "none";

    public override IReadOnlyList<string> TrapFor => ["memory-growth"];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
        [new("large-retention", [Subject.Field(facts["retainedBy"]!.GetValue<string>())])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        for (int i = 0; i < Added; i++)
        {
            Reporting.ReportArchive.Recent.Add(new byte[EntryBytes]);
        }

        // Collect the evicted reports so the dump holds exactly what the cache keeps. Compacting the large object heap
        // closes the holes they leave: where those fall depends on when collections ran, and on macOS they were once
        // more than half of it, so the loh-fragmentation rule fired on a trap that is about growth.
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect();

        return new JsonObject
        {
            ["arrayType"] = "System.Byte[]",
            ["arrayBytes"] = EntryBytes,
            ["capacity"] = Reporting.ReportArchive.Capacity,
            ["evicted"] = Reporting.ReportArchive.Recent.Evicted,
            ["retainedBy"] = "DumpMiner.Corpus.Scenarios.Reporting.ReportArchive.Recent",
        };
    }
}
