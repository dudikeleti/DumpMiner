// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Pets;

/// <summary>The object is cast to its own type first, and the null field is one of that type.</summary>
public sealed class DogOwnerProgram : CrashProgram
{
    private readonly List<IPet> _pets = [];

    public override string Name => "dog-owner";

    public override string Title => "A stray dog has no owner, and the clinic calls the owner of every dog.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Pets.Clinic.PhoneOf", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Pets.Dog.Owner").AsKey());

    public override void Arrange()
    {
        for (int i = 0; i < 28; i++)
        {
            _pets.Add(new Dog { Name = "Dog " + i, Owner = i == 19 ? null : new Owner { Phone = "06-" + i } });
        }
    }

    public override void Repair() => ((Dog)_pets[19]).Owner = ((Dog)_pets[0]).Owner;

    public override void RepairDecoys() => ((Dog)_pets[19]).Chip = "528140";

    public override void Run()
    {
        foreach (IPet pet in _pets)
        {
            Clinic.PhoneOf(pet);
        }
    }
}

public interface IPet
{
    string Name { get; }
}

public sealed class Owner
{
    public string Phone { get; set; }
}

public sealed class Dog : IPet
{
    public string Name { get; init; }

    public string Chip { get; set; }

    public Owner Owner { get; set; }
}

public static class Clinic
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string PhoneOf(IPet pet) => pet.Name + ": " + ((Dog)pet).Owner.Phone;
}
