// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.RoomGuards;

/// <summary>Checks that do not protect the code after them: of another object, too late, on one path, or of an older value.</summary>
public sealed class RoomGuardsProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.RoomGuards";

    private Booking _booking;

    public override string Name => "room-guards";

    public override string Title => "A booking has no room yet, and the door sign reads the room's number.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".Signs.Door", MissingValue.Null,
        ValueSource.Field(At + ".Booking.Room").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Signs.OtherChecked", static () => Signs.OtherChecked(Placed(), Waiting())),
        new(At + ".Signs.TooLate", static () => Signs.TooLate(Waiting())),
        new(At + ".Signs.OnePath", static () => Signs.OnePath(Waiting(), quiet: false)),
        new(At + ".Signs.OnePathThenReturn", static () => Signs.OnePathThenReturn(Waiting(), strict: false)),
        new(At + ".Signs.WrongBranch", static () => Signs.WrongBranch(Waiting())),
        new(At + ".Signs.OlderValue", static () => Signs.OlderValue(Placed(), Waiting())),
        new(At + ".Signs.Reassigned", static () => Signs.Reassigned(Placed(), Waiting())),
        new(At + ".Signs.OtherMember", static () => Signs.OtherMember(Waiting())),
        new(At + ".Signs.InLoop", static () => Signs.InLoop([Placed(), Waiting()])),
        new(At + ".Signs.InLoopChecked", static () => Signs.InLoopChecked([Placed(), Waiting()])),
        new(At + ".Signs.FirstPlaced", static () => Signs.FirstPlaced([Waiting(), Placed()])),
        new(At + ".Signs.FillsFirst", static () => Signs.FillsFirst(Waiting())),
        new(At + ".Signs.FillsWhenMissing", static () => Signs.FillsWhenMissing(Waiting())),
        new(At + ".Signs.BothChecked", static () => Signs.BothChecked(Placed(), Waiting())),
        new(At + ".Signs.Flagged", static () => Signs.Flagged(Waiting())),
        new(At + ".Signs.Caught", static () => Signs.Caught(Waiting())),
        new(At + ".Signs.CaughtOther", static () => Signs.CaughtOther(Waiting())),
        new(At + ".Signs.InSwitch", static () => Signs.InSwitch(Waiting())),
        new(At + ".Signs.InSwitchUnchecked", static () => Signs.InSwitchUnchecked(Waiting())),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".Booking..ctor", static () => Placed().Room),
        new(At + ".Signs.FillsFirst", static () => { Booking booking = Waiting(); Signs.FillsFirst(booking); return booking.Room; }),
        new(At + ".Signs.FillsWhenMissing", static () => { Booking booking = Waiting(); Signs.FillsWhenMissing(booking); return booking.Room; }),
    ];

    public override IReadOnlyList<MemberChange> Makes =>
    [
        new(At + ".FrontDesk.WalkIn", static () => FrontDesk.WalkIn("Ann", 12).Room),
        new(At + ".FrontDesk.Online", static () => FrontDesk.Online("Bob").Room),
    ];

    public override void Arrange() => _booking = Waiting();

    public override void Repair() => _booking.Room = new Room { Number = 7 };

    public override void RepairDecoys() => _booking.Previous = new Room { Number = 3 };

    public override void Run() => Signs.Door(_booking);

    private static Booking Placed() => FrontDesk.WalkIn("Ann", 12);

    private static Booking Waiting() => FrontDesk.Online("Bob");
}

public sealed class Room
{
    public int Number;

    public string Floor = "1";
}

public sealed class Booking
{
    public string Guest;

    public Room Room;

    public Room Previous;

    public Booking(string guest)
        : this(guest, null)
    {
    }

    public Booking(string guest, Room room)
    {
        Guest = guest;
        Room = room;
    }
}

public static class FrontDesk
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Booking WalkIn(string guest, int number) => new(guest, new Room { Number = number });

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Booking Online(string guest) => new(guest);
}

public static class Signs
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Door(Booking booking) => booking.Guest + ", room " + booking.Room.Number;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int OtherChecked(Booking left, Booking right) => left.Room != null ? right.Room.Number : 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string TooLate(Booking booking)
    {
        int number = booking.Room.Number;
        return booking.Room == null ? "none" : "room " + number;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int OnePath(Booking booking, bool quiet)
    {
        if (quiet && booking.Room == null)
        {
            return 0;
        }

        return booking.Room.Number;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int OnePathThenReturn(Booking booking, bool strict)
    {
        if (booking.Room == null)
        {
            if (strict)
            {
                throw new InvalidOperationException("No room.");
            }

            Console.Out.Flush();
        }

        return booking.Room.Number;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string WrongBranch(Booking booking)
    {
        if (booking.Room == null)
        {
            return "no room on floor " + booking.Room.Floor;
        }

        return booking.Guest;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int OlderValue(Booking first, Booking second)
    {
        Room room = first.Room;
        if (room == null)
        {
            return 0;
        }

        room = second.Room;
        return room.Number;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Reassigned(Booking booking, Booking next)
    {
        if (booking.Room == null)
        {
            return 0;
        }

        booking = next;
        return booking.Room.Number;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int OtherMember(Booking booking) => booking.Previous == null ? booking.Room.Number : booking.Previous.Number;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int InLoop(List<Booking> bookings)
    {
        int sum = 0;
        foreach (Booking booking in bookings)
        {
            sum += booking.Room.Number;
        }

        return sum;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int InLoopChecked(List<Booking> bookings)
    {
        int sum = 0;
        foreach (Booking booking in bookings)
        {
            if (booking.Room is null)
            {
                continue;
            }

            sum += booking.Room.Number;
        }

        return sum;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int FirstPlaced(List<Booking> bookings)
    {
        int index = 0;
        while (bookings[index].Room == null)
        {
            index++;
        }

        return bookings[index].Room.Number;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int FillsFirst(Booking booking)
    {
        booking.Room = new Room { Number = 1 };
        return booking.Room.Number;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int FillsWhenMissing(Booking booking)
    {
        booking.Room ??= new Room { Number = 2 };
        return booking.Room.Number;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool BothChecked(Booking left, Booking right) => left.Room != null && right.Room != null && left.Room.Number == right.Room.Number;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Flagged(Booking booking)
    {
        bool placed = booking.Room != null;
        string text = booking.Guest;
        if (placed)
        {
            text += booking.Room.Floor;
        }

        return text;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Caught(Booking booking)
    {
        try
        {
            return booking.Room.Number;
        }
        catch (NullReferenceException)
        {
            return 0;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int CaughtOther(Booking booking)
    {
        try
        {
            return booking.Room.Number;
        }
        catch (FormatException)
        {
            return 0;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string InSwitch(Booking booking) => booking.Room switch
    {
        null => "none",
        { Number: > 10 } room => "high " + room.Floor,
        var room => room.Floor,
    };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string InSwitchUnchecked(Booking booking) => booking.Room.Number switch
    {
        1 => "first",
        2 => "second",
        _ => "other",
    };
}
