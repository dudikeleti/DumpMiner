// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Turns;

/// <summary>The value is missing from three elements of a list.</summary>
public sealed class MissedTurnsProgram : ComparedProgram
{
    private readonly Match _match = new();

    public override string Name => "missed-turns";

    public override string Title => "Three of 30 turns of a match were not played, and the score of one is added.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Turns.Referee.ScoreAt", MissingValue.Null,
        ValueSource.Element("DumpMiner.CrashPrograms.Turns.Match._turns[17]").AsKey());

    public override IReadOnlyList<object> Objects => _match._turns;

    public override void Arrange()
    {
        for (int i = 0; i < 30; i++)
        {
            _match._turns.Add(i is 4 or 17 or 28 ? null : new Turn { Score = i % 6 });
        }
    }

    public override void Repair() => _match._turns[17] = _match._turns[0];

    public override void Run() => Referee.ScoreAt(_match, 17);
}

public sealed class Turn
{
    public int Score { get; init; }
}

public sealed class Match
{
    internal readonly List<Turn> _turns = [];
}

public static class Referee
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int ScoreAt(Match match, int turn) => match._turns[turn].Score;
}
