// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Tickets;

/// <summary>One object misses the value, and differs from the others only in what is different in all of them.</summary>
public sealed class LoneTicketProgram : ComparedProgram
{
    private readonly List<Ticket> _tickets = [];

    public override string Name => "lone-ticket";

    public override string Title => "One of 320 tickets has no assignee, and nothing else is unusual about it.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Tickets.Board.Initial", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Tickets.Ticket.Assignee").AsKey());

    public override IReadOnlyList<object> Objects => _tickets;

    public override void Arrange()
    {
        for (int i = 0; i < 320; i++)
        {
            _tickets.Add(new Ticket { Id = i, Key = $"T-{i}", OpenedAt = new DateTime(2026, 1, 1).AddMinutes(i * 97), Priority = i % 4, Assignee = i == 205 ? null : $"dev{i % 14}", Reporter = $"dev{i % 11}" });
        }
    }

    public override void Repair() => _tickets[205].Assignee = "dev1";

    public override void Run() => Board.Initial(_tickets[205]);
}

public sealed class Ticket
{
    public int Id { get; init; }

    public string Key { get; init; }

    public DateTime OpenedAt { get; init; }

    public int Priority { get; init; }

    public string Assignee { get; set; }

    public string Reporter { get; init; }
}

public static class Board
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static char Initial(Ticket ticket) => ticket.Assignee[0];
}
