// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Loyalty;

/// <summary>The crashing statement is in a small method that optimized code has inside its caller.</summary>
public sealed class MemberPointsProgram : CrashProgram
{
    private readonly List<Member> _members = [];

    public override string Name => "member-points";

    public override string Title => "A member never got a card, and the points of everybody's card are added up.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Loyalty.Points.Of", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Loyalty.Member.Card").AsKey())
    {
        InlinedInto = "DumpMiner.CrashPrograms.Loyalty.Points.Total",
    };

    public override void Arrange()
    {
        for (int i = 0; i < 64; i++)
        {
            _members.Add(new Member { Name = "Member " + i, Card = i == 51 ? null : new LoyaltyCard { Points = i } });
        }
    }

    public override void Repair() => _members[51].Card = new LoyaltyCard();

    public override void RepairDecoys() => _members[51].Email = "member@example.org";

    public override void Run() => Points.Total(_members, 2);
}

public sealed class LoyaltyCard
{
    public int Points { get; set; }
}

public sealed class Member
{
    public string Name { get; set; }

    public string Email { get; set; }

    public LoyaltyCard Card { get; set; }
}

public static class Points
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Of(Member member, int factor) => member.Card.Points * factor;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Total(List<Member> members, int factor)
    {
        int total = 0;
        foreach (Member member in members)
        {
            total += Of(member, factor);
        }

        return total;
    }
}
