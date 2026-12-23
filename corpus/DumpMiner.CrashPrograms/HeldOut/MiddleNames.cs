// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.People;

/// <summary>Many objects miss the value, and nothing else goes with it.</summary>
public sealed class MiddleNamesProgram : ComparedProgram
{
    private readonly List<Person> _people = [];
    private int _crashes;

    public override string Name => "middle-names";

    public override string Title => "More than half of 700 people have no middle name, which is ordinary, and the initials of one are made.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.People.Initials.Of", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.People.Person.MiddleName").AsKey());

    public override IReadOnlyList<object> Objects => _people;

    public override void Arrange()
    {
        Random random = new(42);
        for (int i = 0; i < 700; i++)
        {
            _people.Add(new Person
            {
                FirstName = $"First{random.Next(90)}",
                MiddleName = random.Next(5) < 3 ? null : $"Middle{random.Next(40)}",
                Born = random.Next(6) == 0 ? null : new DateOnly(1950, 1, 1).AddDays(random.Next(20_000)),
                Home = new Home { Country = (short)random.Next(1, 30), Floor = random.Next(-1, 12) },
                Friends = random.Next(2) == 0 ? [] : [i],
            });
        }

        _crashes = _people.FindIndex(300, static p => p.MiddleName is null);
    }

    public override void Repair() => _people[_crashes].MiddleName = "Jane";

    public override void Run() => Initials.Of(_people[_crashes]);
}

public struct Home
{
    public short Country;
    public int Floor;
}

public sealed class Person
{
    public string FirstName { get; init; }

    public string MiddleName { get; set; }

    public DateOnly? Born { get; init; }

    public Home Home { get; init; }

    public List<int> Friends { get; init; }
}

public static class Initials
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Of(Person person) => $"{person.FirstName[0]}{person.MiddleName[0]}";
}
