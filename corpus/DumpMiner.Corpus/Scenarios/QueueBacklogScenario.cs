// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Kitchen;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Queues that fill faster than they are emptied, and a trap of full queues that have a limit.</summary>
internal sealed class QueueBacklogScenario : Scenario
{
    private const int Ordered = 3_000;
    private const int Cooked = 100;
    private const string Field = "DumpMiner.Corpus.Scenarios.Kitchen.Pass.";

    private static readonly string[] Queues = ["_hot", "_cold", "_desserts"];

    public static readonly QueueBacklogScenario WithoutLimit = new(
        "queue-backlog",
        "Queues without a limit that fill faster than they are emptied",
        "The tills of a kitchen put 3,000 tickets of 8 KiB each into an unbounded channel, a BlockingCollection without " +
        "a capacity and a dataflow BufferBlock, and the cooks took 100 from each: 2,900 wait in each of the three queues, " +
        "which nothing keeps from growing.",
        trap: false);

    public static readonly QueueBacklogScenario WithLimit = new(
        "queues-with-limit",
        "Full queues that have a limit (trap)",
        "The kitchen of queue-backlog with a limit of 2,900 tickets for each queue, which all three have reached: a till " +
        "that has another one is told so. As much memory, but it cannot grow: a memory-growth finding is a false positive.",
        trap: true);

    private readonly bool _trap;

    private QueueBacklogScenario(string name, string title, string description, bool trap)
    {
        Name = name;
        Title = title;
        Description = description;
        _trap = trap;
    }

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override string Problem => _trap ? "none" : "memory-growth";

    public override IReadOnlyList<string> TrapFor => _trap ? ["memory-growth"] : [];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => _trap
        ? []
        : [.. Queues.Select(f => new ExpectedFinding(Problem, [Subject.Field(Field + f), Subject.Type(typeof(Ticket).FullName!)]))];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
        [new("large-retention", [Subject.Field(facts["retainedBy"]!.GetValue<string>())])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        int refused = 0;
        ScenarioContext.StartThread("Tills", () =>
        {
            Pass pass = Pass.Open = _trap ? Pass.WithLimit(Ordered - Cooked) : Pass.WithoutLimit();
            for (int i = 0; i < Ordered; i++)
            {
                refused += pass.Order(i) ? 0 : 1;
                if (!_trap && i % (Ordered / Cooked) == 0)
                {
                    pass.Cook();
                }
            }
        }).Join();
        ScenarioContext.WaitUntilPoolIsQuiet();
        GC.Collect();

        return new JsonObject
        {
            ["ticketType"] = typeof(Ticket).FullName,
            ["waitingInEach"] = Ordered - Cooked,
            ["queues"] = 3,
            ["refused"] = refused,
            ["bytesOfEach"] = Ticket.PictureSize,
            ["retainedBy"] = Field + nameof(Pass.Open),
        };
    }
}
