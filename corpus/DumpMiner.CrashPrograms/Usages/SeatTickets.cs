// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.SeatTickets;

/// <summary>Records: their constructor takes every value, and what copies them is the compiler's.</summary>
public sealed class SeatTicketsProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.SeatTickets";

    private Ticket _ticket;

    public override string Name => "seat-tickets";

    public override string Title => "A ticket was sold without a seat, and the printer reads the seat's row.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".Printer.Row", MissingValue.Null,
        ValueSource.Field(At + ".Ticket.Seat").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Printer.Number", static () => Printer.Number(Box.Sell("a"))),
        new(At + ".Printer.RowOrDash", static () => Printer.RowOrDash(Box.Sell("a"))),
        new(At + ".Printer.Matched", static () => Printer.Matched(Box.Sell("a"))),
        new(At + ".Printer.Numbers", static () => Printer.Numbers([Box.SellSeat("a", "F"), Box.Sell("b")])),
        new(At + ".Printer.OfSeason", static () => Printer.OfSeason(Box.SellSeason("a"))),
        new(At + ".Box.Beside", static () => Box.Beside("a", Box.Sell("b"))),
        new(At + ".Ticket..ctor", static () => _ = Box.Rename(Box.Sell("a"), "b")),
        new(At + ".Ticket.Equals", static () => _ = Box.Sell("a").Equals(Box.Sell("a"))),
        new(At + ".Ticket.GetHashCode", static () => _ = Box.Sell("a").GetHashCode()),
        new(At + ".Ticket.PrintMembers", static () => _ = Box.Sell("a").ToString()),
        new(At + ".Ticket.Deconstruct", static () => _ = Box.Sell("a") is var (_, seat) && seat is null),
        new(At + ".SeasonTicket.Deconstruct", static () => _ = Box.SellSeason("a") is SeasonTicket and var (_, seat, _) && seat is null),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".Ticket..ctor", static () => Box.SellSeat("a", "F").Seat),
        new(At + ".Box.Move", static () => Box.Move(Box.Sell("a"), new Seat("F", 3)).Seat),
        new(At + ".Box.Release", static () => Box.Release(Box.SellSeat("a", "F")).Seat),
    ];

    public override IReadOnlyList<MemberChange> Makes =>
    [
        new(At + ".Box.Sell", static () => Box.Sell("a").Seat),
        new(At + ".Box.Reserve", static () => Box.Reserve("a").Seat),
        new(At + ".Box.SellSeat", static () => Box.SellSeat("a", "F").Seat),
        new(At + ".Box.SellSeason", static () => Box.SellSeason("a").Seat),
        new(At + ".Box.SellMany", static () => Box.SellMany(["a", "b"])[1].Seat),
        new(At + ".Box.Print", static () => Made(static () => Box.Print("a"))),
        new(At + ".Box.PrintLater", static () => Made(static () => Box.PrintLater("a")())),
        new(At + ".Box.Beside", static () => Box.Beside("a", Box.SellSeat("b", "F")).Seat),
        new(At + ".Ticket.<Clone>$", static () => Box.Rename(Box.SellSeat("a", "F"), "b").Seat),
        new(At + ".SeasonTicket.<Clone>$", static () => Box.Rename(Box.Move(Box.SellSeason("a"), new Seat("F", 3)), "b").Seat),
    ];

    public override void Arrange() => _ticket = Box.SellSeason("s-1");

    public override void Repair() => _ticket = Box.Move(_ticket, new Seat("F", 3));

    public override void RepairDecoys() => _ticket.Note = "aisle";

    public override bool RepairWritesTheValue => false;

    public override void Run() => Printer.Row(_ticket);

    // What a method that prints the ticket it made gives, or nothing when the ticket had no seat to print.
    private static string Made(Func<string> print)
    {
        try
        {
            return print();
        }
        catch (NullReferenceException)
        {
            return null;
        }
    }
}

public sealed record Seat(string Row, int Number);

public record Ticket(string Id, Seat Seat = null)
{
    public string Note { get; set; }
}

public sealed record SeasonTicket(string Id, Seat Seat, int Year) : Ticket(Id, Seat);

public static class Box
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Ticket Sell(string id) => new(id, null);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Ticket Reserve(string id) => new(id) { Note = "reserved" };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Ticket SellSeat(string id, string row) => new(id, new Seat(row, 1));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Ticket SellSeason(string id) => new SeasonTicket(id, null, 2026);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Ticket[] SellMany(string[] ids) => [.. ids.Select(static id => new Ticket(id, null))];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Print(string id) => Printer.Row(new Ticket(id, null));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Func<string> PrintLater(string id) => () => Printer.Row(new Ticket(id, null));

    // The seat of the new ticket comes from another one, which may have none.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Ticket Beside(string id, Ticket other) => new(id, new Seat(other.Seat.Row, other.Seat.Number + 1));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Ticket Move(Ticket ticket, Seat seat) => ticket with { Seat = seat };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Ticket Release(Ticket ticket) => ticket with { Seat = null };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Ticket Rename(Ticket ticket, string id) => ticket with { Id = id };
}

public static class Printer
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Row(Ticket ticket) => ticket.Id + ": " + ticket.Seat.Row + (ticket.Note is null ? "" : ", " + ticket.Note);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Number(Ticket ticket) => ticket.Seat.Number;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string RowOrDash(Ticket ticket) => ticket.Seat?.Row ?? "-";

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Matched(Ticket ticket) => ticket is { Seat: { Number: > 0 } seat } ? seat.Row : "-";

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Numbers(IEnumerable<Ticket> tickets) => tickets.Sum(static t => t.Seat.Number);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string OfSeason(Ticket ticket) => ticket is SeasonTicket season ? season.Year + season.Seat.Row : "-";
}
