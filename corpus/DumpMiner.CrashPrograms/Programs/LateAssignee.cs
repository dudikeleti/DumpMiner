// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Late;

/// <summary>The field that was null has a value by the time the dump is taken.</summary>
public sealed class LateAssigneeProgram : CrashProgram
{
    private readonly List<Ticket> _tickets = [];

    public override string Name => "late-assignee";

    public override string Title => "A ticket is shown before it is assigned, and is assigned while the exception looks for a handler.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Late.TicketView.Assignee", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Late.Ticket.Assignee").AsKey());

    public override void Arrange()
    {
        for (int i = 0; i < 20; i++)
        {
            _tickets.Add(new Ticket { Number = i, Assignee = i == 13 ? null : new Agent { Name = "Agent " + i } });
        }
    }

    public override void Repair() => _tickets[13].Assignee = _tickets[0].Assignee;

    public override void RepairDecoys() => _tickets[13].Reviewer = _tickets[0].Assignee;

    public override void Run()
    {
        foreach (Ticket ticket in _tickets)
        {
            TicketView.Assignee(ticket);
        }
    }

    public override void AfterThrow() => Repair();
}

public sealed class Agent
{
    public string Name { get; set; }
}

public sealed class Ticket
{
    public int Number { get; set; }

    public Agent Reviewer { get; set; }

    public Agent Assignee { get; set; }
}

public static class TicketView
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Assignee(Ticket ticket) => ticket.Assignee.Name + (ticket.Reviewer is null ? "" : "*");
}
