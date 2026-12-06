// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Auditing;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>A static dictionary records every request and never lets one go.</summary>
internal sealed class StaticCollectionGrowthSeries : Series
{
    private const int RequestsPerStep = 3000;

    public override string Name => "static-collection-growth";

    public override string Title => "Static dictionary grows with every request";

    public override string Description =>
        "AuditTrail records an AuditEntry with a 1 KB detail for every request in a static dictionary that nothing ever " +
        "flushes. Every step handles 3,000 requests, so each dump holds 3,000 more entries than the one before.";

    public override string Problem => "memory-growth";

    public override IReadOnlyList<ExpectedFinding> Grown(JsonObject facts) =>
        [new(Problem, [Subject.Type(Fact(facts, "entryType")), Subject.Field(Fact(facts, "retainedBy"))])];

    public override JsonObject Step(int step)
    {
        for (int i = 0; i < RequestsPerStep; i++)
        {
            AuditTrail.Record(((long)(step - 1) * RequestsPerStep) + i);
        }

        return new JsonObject
        {
            ["entryType"] = typeof(AuditEntry).FullName,
            ["retainedBy"] = "DumpMiner.Corpus.Scenarios.Auditing.AuditTrail.Entries",
            ["entries"] = AuditTrail.Count,
        };
    }
}
