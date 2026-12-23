// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Team;

/// <summary>One object misses the value and alone has another one, among too few to tell that from chance.</summary>
public sealed class SmallTeamProgram : ComparedProgram
{
    private readonly List<Member> _members = [];

    public override string Name => "small-team";

    public override string Title => "One of 150 members has no contract, and is the only one who works by the hour.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Team.Planner.HoursOf", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Team.Member.Contract").AsKey());

    public override IReadOnlyList<object> Objects => _members;

    public override void Arrange()
    {
        for (int i = 0; i < 150; i++)
        {
            _members.Add(new Member { Id = i, ByTheHour = i == 88, Contract = i == 88 ? null : new Contract { Hours = 32 + (i % 9) } });
        }
    }

    public override void Repair() => _members[88].Contract = _members[0].Contract;

    public override void Run() => Planner.HoursOf(_members[88]);
}

public sealed class Contract
{
    public int Hours { get; init; }
}

public sealed class Member
{
    public int Id { get; init; }

    public bool ByTheHour { get; init; }

    public Contract Contract { get; set; }
}

public static class Planner
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int HoursOf(Member member) => member.Contract.Hours;
}
