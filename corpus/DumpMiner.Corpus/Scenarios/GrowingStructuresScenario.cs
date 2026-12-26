// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Contracts;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>What grows for ever without being a collection that nothing is removed from, and a trap in which it has a limit.</summary>
internal sealed class GrowingStructuresScenario : Scenario
{
    private const int Revisions = 12_000;
    private const int Archived = 60;
    private const int Characters = 12_000_000;
    private const int Questions = 1_500;
    private const string Namespace = "DumpMiner.Corpus.Scenarios.Contracts.";

    public static readonly GrowingStructuresScenario Growing = new(
        "growing-structures",
        "A chain of revisions, a text and a table of questions that only grow",
        "An office changes a lease 12,000 times. Each Revision references the one before it, so the newest keeps all of them, " +
        "24 MiB. Minutes appends what is said in an assembly to one StringBuilder, 12 million characters so far. " +
        "RegistryDesk.AskAsync keeps a TaskCompletionSource for each question until its answer comes; 1,500 questions got " +
        "none, their askers gave up, and nothing takes them out of the table.",
        limited: false);

    public static readonly GrowingStructuresScenario Limited = new(
        "limited-structures",
        "Chains of revisions, a text and a table of questions that have a limit (trap)",
        "The office of growing-structures, corrected: 200 contracts have 60 revisions each since the older ones were last " +
        "archived, 12,000 in all; the minutes of a hall keep the last 12 million characters and drop the oldest; and somebody " +
        "still waits for the answer to each of 1,500 questions. As large, but nothing grows: a memory-growth finding is a " +
        "false positive.",
        limited: true);

    private readonly bool _limited;

    private GrowingStructuresScenario(string name, string title, string description, bool limited)
    {
        Name = name;
        Title = title;
        Description = description;
        _limited = limited;
    }

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override bool HasAsyncMethods => true;

    public override string Problem => _limited ? "none" : "memory-growth";

    public override IReadOnlyList<string> TrapFor => _limited ? ["memory-growth"] : [];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => _limited
        ? []
        :
        [
            new(Problem, [Subject.Type(Namespace + "Revision")]),
            new(Problem, [Subject.Field(Namespace + "Minutes._text")]),
            new(Problem, [Subject.Field(Namespace + "RegistryDesk._asked")]),
        ];

    // Large, but bounded. What holds it may be named.
    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) => _limited
        ? [new("large-retention", [Subject.Field(Namespace + "Office.Hall")]), new("large-retention", [Subject.Field(Namespace + "Office.Sales")])]
        : [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        Contract[] contracts = _limited ? [.. Office.Sales] : [Office.Lease];
        for (int i = 0; i < Revisions; i++)
        {
            Contract contract = contracts[i % contracts.Length];
            contract.Change();
            if (_limited && contract.Changes == Archived)
            {
                contract.Archive();
            }
        }

        // The last archive leaves one revision of each, so as many more follow.
        for (int i = 0; _limited && i < Revisions; i++)
        {
            contracts[i % contracts.Length].Change();
        }

        Minutes minutes = _limited ? Office.Hall : Office.Assembly;
        int said = 0;
        for (int i = 0; said < (_limited ? Characters * 3 / 2 : Characters); i++)
        {
            string sentence = Office.Sentence(i);
            minutes.Say(sentence);
            said += sentence.Length;
        }

        TimeSpan patience = _limited ? TimeSpan.FromHours(1) : TimeSpan.FromMilliseconds(50);
        Task<string?>[] asking = [.. Enumerable.Range(0, Questions).Select(i => Office.Registry.AskAsync(Office.Sentence(i), patience))];
        if (_limited)
        {
            Office.Asking.AddRange(asking);
        }
        else
        {
            Task.WaitAll(asking);
        }

        ScenarioContext.WaitUntilPoolIsQuiet();
        GC.Collect();
        return new JsonObject
        {
            ["chains"] = contracts.Length,
            ["revisions"] = Revisions,
            ["characters"] = minutes.Length,
            ["questions"] = Office.Registry.Open,
            ["askers"] = Office.Asking.Count,
        };
    }
}
