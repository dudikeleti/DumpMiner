// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>An unbounded static cache holds large arrays on the large object heap.</summary>
internal sealed class LargeObjectCacheScenario : Scenario
{
    private const int Entries = 64;
    private const int EntryBytes = 1024 * 1024;

    public override string Name => "large-object-cache";

    public override string Title => "Unbounded cache of large arrays";

    public override string Description =>
        "ReportCache keeps every rendered report, a 1 MiB byte array, in a static list with no eviction. " +
        "After 64 reports, 64 MiB of large-object-heap memory is held by ReportCache.Entries.";

    public override string Problem => "memory-growth";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new(Problem, [Subject.Field(facts["retainedBy"]!.GetValue<string>()), Subject.Type(facts["arrayType"]!.GetValue<string>())])];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
        [new("large-retention", [Subject.Field(facts["retainedBy"]!.GetValue<string>())])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        for (int i = 0; i < Entries; i++)
        {
            Reporting.ReportCache.Add(new byte[EntryBytes]);
        }

        return new JsonObject
        {
            ["arrayType"] = "System.Byte[]",
            ["arrayBytes"] = EntryBytes,
            ["minimumCount"] = Entries,
            ["retainedBy"] = "DumpMiner.Corpus.Scenarios.Reporting.ReportCache.Entries",
        };
    }
}
