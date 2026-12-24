// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Customs;

/// <summary>What the objects share is a text inside a struct that is a field of theirs.</summary>
public sealed class CustomsCountryProgram : ComparedProgram
{
    private static readonly string[] Countries = ["NL", "DE", "FR", "BE"];

    private readonly List<Parcel> _parcels = [];

    public override string Name => "customs-country";

    public override string Title => "Parcels to Switzerland need a customs form, and 9 of 11 have none when the form's pages are counted.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Customs.CustomsDesk.Pages", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Customs.Parcel.Form").AsKey());

    public override IReadOnlyList<object> Objects => _parcels;

    public override IReadOnlyList<Trait> Traits => [Trait.Value("To.Country")];

    public override void Arrange()
    {
        for (int i = 0; i < 330; i++)
        {
            bool abroad = i % 30 == 14;
            _parcels.Add(new Parcel
            {
                Id = Guid.NewGuid(),
                // Each country's text is a string of its own in every parcel.
                To = new Address { City = $"City {i % 90}", Country = new string(abroad ? "CH" : Countries[i % 4]) },
                Form = abroad && i is not (44 or 194) ? null : new CustomsForm { Pages = 1 + (i % 2) },
            });
        }
    }

    public override void Repair() => _parcels[134].Form = _parcels[0].Form;

    public override void RepairDecoys() => _parcels[134].Note = "fragile";

    public override void Run() => CustomsDesk.Pages(_parcels[134]);
}

public struct Address
{
    public string City;
    public string Country;
}

public sealed class CustomsForm
{
    public int Pages { get; set; }
}

public sealed class Parcel
{
    public Guid Id;
    public Address To;
    public CustomsForm Form;
    public string Note;
}

public static class CustomsDesk
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Pages(Parcel parcel) => parcel.Form.Pages + (parcel.Note?.Length > 0 ? 1 : 0);
}
