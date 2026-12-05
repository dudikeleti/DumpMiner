// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>A static dictionary gains an entry per request and never loses one.</summary>
internal sealed class DictionaryCacheScenario : Scenario
{
    private const int Requests = 30_000;

    public override string Name => "dictionary-cache";

    public override string Title => "Unbounded dictionary cache of small objects";

    public override string Description =>
        "SessionCache keeps a SessionState with a 2 KB payload for every session ID it sees, in a static dictionary " +
        "that nothing ever expires. After 30,000 requests, each with a new ID, it holds 30,000 sessions. Unlike " +
        "large-object-cache, the memory is many small objects on the small object heap.";

    public override string Problem => "memory-growth";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new(Problem, [Subject.Field(facts["retainedBy"]!.GetValue<string>()), Subject.Type(facts["entryType"]!.GetValue<string>())])];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
        [new("large-retention", [Subject.Field(facts["retainedBy"]!.GetValue<string>())])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        for (int i = 0; i < Requests; i++)
        {
            Sessions.SessionCache.GetOrAdd(i.ToString("x8", CultureInfo.InvariantCulture));
        }

        return new JsonObject
        {
            ["entryType"] = typeof(Sessions.SessionState).FullName,
            ["entryCount"] = Requests,
            ["retainedBy"] = "DumpMiner.Corpus.Scenarios.Sessions.SessionCache.Sessions",
        };
    }
}
