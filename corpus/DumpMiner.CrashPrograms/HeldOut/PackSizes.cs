// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.PackSizes;

/// <summary>A number that is zero when nobody set it, held in a static field, and divisions of several kinds.</summary>
public sealed class PackSizesProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.PackSizes";

    public override string Name => "pack-sizes";

    public override string Title => "The size of a pack was reset, and the number of packs is worked out before it is set again.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.DivideByZero, At + ".Packing.Packs", MissingValue.Zero,
        ValueSource.Static(At + ".Settings.PerPack").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Packing.Left", static () => Reset(static () => Packing.Left(7))),
        new(At + ".Packing.PacksOrNone", static () => Reset(static () => Packing.PacksOrNone(7))),
        new(At + ".Packing.Whole", static () => Reset(static () => Packing.Whole(7))),
        new(At + ".Packing.Share", static () => Reset(static () => Packing.Share(7))),
        new(At + ".Packing.Rounded", static () => Reset(static () => Packing.Rounded(7))),
        new(At + ".Packing.AtLeastOne", static () => Reset(static () => Packing.AtLeastOne(7))),
        new(At + ".Packing.Needed", static () => Reset(static () => Packing.Needed([3, 9])), static () => Reset(static () => Packing.Needed([]))),
        new(At + ".Packing.Bytes", static () => Reset(static () => Packing.Bytes(7))),
        new(At + ".Settings.Double", static () => Reset(static () => Settings.Double())),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".Settings.Load", static () => After(static () => Settings.Load("12"))),
        new(At + ".Settings.Reset", static () => After(Settings.Reset)),
        new(At + ".Settings.Double", static () => After(static () => { Settings.Load("3"); Settings.Double(); })),
    ];

    public override void Arrange() => Settings.Reset();

    public override void Repair() => Settings.PerPack = 6;

    public override void Run() => Packing.Packs(30);

    // The program that crashes reads the same field on its own thread, at the same time.
    private static void Reset(Action run)
    {
        Settings.Reset();
        run();
    }

    private static object After(Action set)
    {
        try
        {
            set();
            return Settings.PerPack;
        }
        finally
        {
            Settings.Reset();
        }
    }
}

public static class Settings
{
    public static int PerPack;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Load(string text) => PerPack = int.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Reset() => PerPack = 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Double() => PerPack *= 2;
}

public static class Packing
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Packs(int items) => items / Settings.PerPack;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Left(int items) => items % Settings.PerPack;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int PacksOrNone(int items)
    {
        if (Settings.PerPack == 0)
        {
            return 0;
        }

        return items / Settings.PerPack;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Whole(int items) => Settings.PerPack > 0 && items % Settings.PerPack == 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static double Share(int items) => (double)items / Settings.PerPack;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Rounded(int items)
    {
        int size = Settings.PerPack;
        return (items + size - 1) / size;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int AtLeastOne(int items) => items / Math.Max(1, Settings.PerPack);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Needed(int[] orders)
    {
        int size = Settings.PerPack;
        int packs = 0;
        foreach (int order in orders)
        {
            packs += order / size;
        }

        return packs;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static long Bytes(long total) => total / (long)Settings.PerPack;
}
