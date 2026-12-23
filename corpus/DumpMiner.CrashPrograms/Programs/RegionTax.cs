// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Taxes;

/// <summary>A static property was never set.</summary>
public sealed class RegionTaxProgram : CrashProgram
{
    public override string Name => "region-tax";

    public override string Title => "The region's settings are used before anything loaded them.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Taxes.TaxTable.PercentOf", MissingValue.Null,
        ValueSource.Static("DumpMiner.CrashPrograms.Taxes.RegionSettings.Current").AsKey());

    public override void Arrange()
    {
        RegionSettings.Current = null;
        RegionSettings.Override = null;
        RegionSettings.Fallback = new RegionSettings { Code = "EU", Percent = 20 };
    }

    public override void Repair() => RegionSettings.Current = RegionSettings.Fallback;

    public override void RepairDecoys() => RegionSettings.Override = RegionSettings.Fallback;

    public override void Run() => TaxTable.PercentOf(100);
}

public sealed class RegionSettings
{
    public static RegionSettings Current { get; set; }

    public static RegionSettings Fallback { get; set; }

    public static RegionSettings Override { get; set; }

    public string Code { get; set; }

    public int Percent { get; set; }
}

public static class TaxTable
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int PercentOf(int amount) => (amount * RegionSettings.Current.Percent / 100) + RegionSettings.Fallback.Code.Length;
}
