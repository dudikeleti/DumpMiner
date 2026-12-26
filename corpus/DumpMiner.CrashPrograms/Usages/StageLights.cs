// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.StageLights;

/// <summary>A delegate that a base class holds, called by the class, its derived classes and code outside of them.</summary>
public sealed class StageLightsProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.StageLights";

    private Lamp _lamp;

    public override string Name => "stage-lights";

    public override string Title => "A lamp was hung without a switch, and the show calls the switch.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".Show.Start", MissingValue.Null,
        ValueSource.Field(At + ".Lamp.Switch").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Lamp.On", static () => Rig.Hang().On()),
        new(At + ".Lamp.Off", static () => Rig.Hang().Off()),
        new(At + ".Lamp.Blink", static () => Rig.Hang().Blink(2), static () => Rig.Hang().Blink(0)),
        new(At + ".Spot.On", static () => Rig.HangSpot(null).On()),
        new(At + ".Spot.Follow", static () => Rig.HangSpot(null).Follow()),
        new(At + ".Show.All", static () => Show.All([Rig.Hang(), Rig.Wire()])),
        new(At + ".Show.Wired", static () => Show.Wired([Rig.Hang(), Rig.Wire()])),
        new(At + ".Show.Later", static () => Show.Later(Rig.Hang())()),
        new(At + ".Show.Method", static () => Show.Method(Rig.Hang())),
        new(At + ".Show.Try", static () => Show.Try(Rig.Hang())),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".Spot..ctor", static () => Rig.HangSpot(Rig.Nothing).Switch),
        new(At + ".Rig.Wire", static () => Rig.Wire().Switch),
        new(At + ".Rig.Rewire", static () => { Lamp lamp = Rig.Hang(); Rig.Rewire(lamp); return lamp.Switch; }),
    ];

    public override IReadOnlyList<MemberChange> Makes =>
    [
        new(At + ".Rig.Hang", static () => Rig.Hang().Switch),

        // What it hands on is its caller's: the constructor that stores its parameter is the code that sets the switch.
        new(At + ".Rig.HangSpot", static () => Rig.HangSpot(Rig.Nothing).Switch),
        new(At + ".Rig.Wire", static () => Rig.Wire().Switch),
    ];

    public override void Arrange() => _lamp = Rig.Hang();

    public override void Repair() => _lamp.Switch = Rig.Nothing;

    public override void RepairDecoys() => _lamp.Color = "red";

    public override void Run() => Show.Start(_lamp);
}

public class Lamp
{
    public Action<bool> Switch;

    public string Color;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public virtual void On() => Switch(true);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Off() => Switch?.Invoke(false);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Blink(int times)
    {
        for (; times > 0; times--)
        {
            Switch(times % 2 == 0);
        }
    }
}

public sealed class Spot : Lamp
{
    public Spot(Action<bool> wired)
    {
        Color = "white";
        Switch = wired;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override void On()
    {
        if (Switch is null)
        {
            return;
        }

        base.On();
        Switch(true);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public string Follow()
    {
        Action<bool> wired = Switch;
        wired(true);
        return Color;
    }
}

public static class Rig
{
    public static readonly Action<bool> Nothing = static _ => { };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Lamp Hang() => new() { Color = "blue" };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Spot HangSpot(Action<bool> wired) => new(wired);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Lamp Wire()
    {
        Lamp lamp = new();
        lamp.Switch = Nothing;
        return lamp;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Rewire(Lamp lamp) => lamp.Switch = static on => GC.KeepAlive(on);
}

public static class Show
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Start(Lamp lamp)
    {
        lamp.Switch(true);
        return lamp.Color ?? "";
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void All(List<Lamp> lamps)
    {
        foreach (Lamp lamp in lamps)
        {
            lamp.Switch(true);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Wired(List<Lamp> lamps)
    {
        foreach (Lamp lamp in lamps.Where(static l => l.Switch != null))
        {
            lamp.On();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Action Later(Lamp lamp) => () => lamp.Switch(false);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Method(Lamp lamp) => lamp.Switch.Method.Name;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Try(Lamp lamp)
    {
        if (lamp is { Switch: { } wired })
        {
            wired(true);
            return true;
        }

        return false;
    }
}
