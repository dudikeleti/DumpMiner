// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.BoxOffice;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Timers that go off once, long after what they are for is over, and a trap in which they were stopped.</summary>
internal sealed class OutlivedTimersScenario : Scenario
{
    private const int Paid = 400;
    private const int Open = 30;
    private const int OpenInTrap = 150;
    private const string Hold = "DumpMiner.Corpus.Scenarios.BoxOffice.SeatHold";
    private const string Holds = Hold + ".Open";

    public static readonly OutlivedTimersScenario Running = new(
        "outlived-timers",
        "Timers of paid seats that nobody stopped",
        "A box office gives each customer a quarter of an hour to pay for their seats: a SeatHold in SeatHold.Open has a " +
        "Timer that takes it out. 400 customers paid, and their holds left the table, but nothing stopped the timers, which " +
        "keep them until the time is over. 30 holds are open.",
        stopped: false);

    public static readonly OutlivedTimersScenario Stopped = new(
        "stopped-timers",
        "Timers of paid seats that were stopped (trap)",
        "The box office of outlived-timers disposes the timer of each hold that is paid for. 400 customers paid and 150 holds " +
        "are open, each with its timer: a timer-leak finding is a false positive.",
        stopped: true);

    private readonly bool _stopped;

    private OutlivedTimersScenario(string name, string title, string description, bool stopped)
    {
        Name = name;
        Title = title;
        Description = description;
        _stopped = stopped;
    }

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override string Problem => _stopped ? "none" : "timer-leak";

    public override IReadOnlyList<string> TrapFor => _stopped ? ["timer-leak"] : [];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        _stopped ? [] : [new(Problem, [Subject.Type(Hold), Subject.Field(Holds)])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        int open = _stopped ? OpenInTrap : Open;
        ScenarioContext.StartThread("BoxOffice", () =>
        {
            for (int i = 0; i < Paid + open; i++)
            {
                SeatHold.Take(i);
            }

            for (int i = 0; i < Paid; i++)
            {
                SeatHold.Pay(i, _stopped);
            }
        }).Join();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return new JsonObject
        {
            ["type"] = Hold,
            ["table"] = Holds,
            ["paid"] = Paid,
            ["open"] = SeatHold.Open.Count,
        };
    }
}
