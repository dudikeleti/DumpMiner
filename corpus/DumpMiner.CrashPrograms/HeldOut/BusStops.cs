// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.BusStops;

/// <summary>A method of an interface that returns null for a line it does not have, and callers that use the array.</summary>
public sealed class BusStopsProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.BusStops";

    private static readonly IPlan Plan = new Plan();

    private string _line;

    public override string Name => "bus-stops";

    public override string Title => "A line is not in the plan, and the board counts the stops that the plan did not return.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".Board.Count", MissingValue.Null,
        ValueSource.Return(At + ".Plan.Stops").AsKey().Or(ValueSource.Return(At + ".IPlan.Stops")));

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Board.First", static () => Board.First(Plan, "X")),
        new(At + ".Board.Last", static () => Board.Last(Plan, "X")),
        new(At + ".Board.Joined", static () => Board.Joined(Plan, "X")),
        new(At + ".Board.Lengths", static () => Board.Lengths(Plan, "X")),
        new(At + ".Board.OrEmpty", static () => Board.OrEmpty(Plan, "X")),
        new(At + ".Board.Has", static () => Board.Has(Plan, "X", "Dam")),
        new(At + ".Board.Any", static () => Board.Any(Plan, "X")),
        new(At + ".Board.Swap", static () => Board.Swap(Plan, "X")),
        new(At + ".Board.Copy", static () => Board.Copy(Plan, "X")),
        new(At + ".Board.Span", static () => Board.Span(Plan, "X")),
    ];

    public override void Arrange() => _line = "X";

    public override void Repair() => _line = "A";

    public override void Run() => Board.Count(Plan, _line);
}

public interface IPlan
{
    string[] Stops(string line);
}

public sealed class Plan : IPlan
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public string[] Stops(string line) => line == "A" ? ["Dam", "Zoo"] : null;
}

public static class Board
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Count(IPlan plan, string line) => plan.Stops(line).Length + " stops";

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string First(IPlan plan, string line) => plan.Stops(line)[0];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Last(IPlan plan, string line)
    {
        string[] stops = plan.Stops(line);
        return stops[^1];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Joined(IPlan plan, string line)
    {
        string text = "";
        foreach (string stop in plan.Stops(line))
        {
            text += stop + ";";
        }

        return text;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Lengths(IPlan plan, string line)
    {
        int length = 0;
        string[] stops = plan.Stops(line);
        for (int i = 0; i < stops?.Length; i++)
        {
            length += stops[i].Length;
        }

        return length;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int OrEmpty(IPlan plan, string line)
    {
        string[] stops = plan.Stops(line) ?? [];
        return stops.Length;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Has(IPlan plan, string line, string stop)
    {
        string[] stops = plan.Stops(line);
        if (stops is null or { Length: 0 })
        {
            return false;
        }

        return stops[0] == stop || stops[^1] == stop;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Any(IPlan plan, string line) => plan.Stops(line) is [_, ..];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Swap(IPlan plan, string line)
    {
        string[] stops = plan.Stops(line);
        (stops[0], stops[1]) = (stops[1], stops[0]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static object Copy(IPlan plan, string line) => plan.Stops(line).Clone();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Span(IPlan plan, string line)
    {
        ReadOnlySpan<string> stops = plan.Stops(line);
        return stops.Length;
    }
}
