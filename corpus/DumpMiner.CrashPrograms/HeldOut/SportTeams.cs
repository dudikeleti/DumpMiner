// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.SportTeams;

/// <summary>A class whose constructor stores its parameters, a class derived from it, and code that makes both.</summary>
public sealed class SportTeamsProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.SportTeams";

    private Team _team;

    public override string Name => "sport-teams";

    public override string Title => "A team was founded without a coach, and the line-up names the coach.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".LineUp.Header", MissingValue.Null,
        ValueSource.Field(At + ".Team.Coach").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".LineUp.Footer", static () => LineUp.Footer(Club.Found("a"))),
        new(At + ".LineUp.HasCoach", static () => LineUp.HasCoach(Club.Found("a"))),
        new(At + ".LineUp.Licensed", static () => LineUp.Licensed(Club.Found("a"))),
        new(At + ".Club.Split", static () => Club.Split(Club.Found("a"))),
        new(At + ".Club.FoundAndRegister", static () => Club.FoundAndRegister("a", 1)),
        new(At + ".Club.Merge", static () => Club.Merge(Club.Found("a"), Club.FoundWith("b", "Cy"))),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".Team..ctor", static () => Club.FoundWith("a", "Cy").Coach),
        new(At + ".Club.Hire", static () => { Team team = Club.Found("a"); Club.Hire(team, "Cy"); return team.Coach; }),
        new(At + ".Club.Merge", static () => Club.Merge(Club.FoundWith("a", "Cy"), Club.Found("b")).Coach),
    ];

    public override IReadOnlyList<MemberChange> Makes =>
    [
        new(At + ".Club.Found", static () => Club.Found("a").Coach),
        new(At + ".Club.FoundYouth", static () => Club.FoundYouth("a").Coach),
        new(At + ".Club.FoundWith", static () => Club.FoundWith("a", "Cy").Coach),
        new(At + ".Club.FoundAndPrint", static () => Printed(static () => Club.FoundAndPrint("a"))),
        new(At + ".Club.FoundAndHire", static () => Club.FoundAndHire("a").Coach),
        new(At + ".Club.FoundAndRegister", static () => Printed(static () => Club.FoundAndRegister("a", 1))),
        new(At + ".Club.Split", static () => Club.Split(Club.FoundWith("a", "Cy")).Coach),
        new(At + ".Club.Merge", static () => Club.Merge(Club.FoundWith("a", "Cy"), Club.Found("b")).Coach),
    ];

    public override void Arrange() => _team = Club.FoundYouth("Reds");

    public override void Repair() => _team.Coach = new Coach("Cy");

    public override void RepairDecoys() => _team.Sponsor = "Bakery";

    public override void Run() => LineUp.Header(_team);

    private static string Printed(Func<string> print)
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

public sealed class Coach(string name)
{
    public string Name { get; } = name;

    public bool Licensed { get; set; }
}

public class Team(string name, Coach coach)
{
    public string Name { get; } = name;

    public Coach Coach { get; set; } = coach;

    public string Sponsor { get; set; }
}

public sealed class YouthTeam(string name) : Team(name + " U12", null);

public static class Club
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Team Found(string name) => new(name, null);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Team FoundYouth(string name) => new YouthTeam(name);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Team FoundWith(string name, string coach) => new(name, new Coach(coach));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string FoundAndPrint(string name)
    {
        Team team = new YouthTeam(name);
        return LineUp.Header(team) + LineUp.Footer(team);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Team FoundAndHire(string name)
    {
        var team = new Team(name, null) { Sponsor = "Bakery" };
        Hire(team, "Cy");
        return team;
    }

    // Only a team that has members is registered with its coach.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string FoundAndRegister(string name, int members)
    {
        var team = new Team(name, null);
        if (members > 0)
        {
            return team.Coach.Name + members;
        }

        return team.Name;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Hire(Team team, string coach) => team.Coach = new Coach(coach);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Team Split(Team team) => new(team.Name + " 2", new Coach(team.Coach.Name));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Team Merge(Team one, Team other)
    {
        var both = new Team(one.Name + "/" + other.Name, null);
        string name = one.Coach.Name;
        both.Coach = new Coach(name);
        return both;
    }
}

public static class LineUp
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Header(Team team) => team.Name + " by " + team.Coach.Name + (team.Sponsor is null ? "" : " for " + team.Sponsor);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Footer(Team team) => "Signed: " + team.Coach.Name;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool HasCoach(Team team) => team.Coach is not null;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Licensed(Team team) => team.Coach != null && team.Coach.Licensed;
}
