// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.DoorBells;

/// <summary>An event that nothing has subscribed to, and a callback that nobody gave.</summary>
public sealed class DoorBellsProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.DoorBells";

    private EventHandler _listener;
    private DoorBell _bell;

    public override string Name => "door-bells";

    public override string Title => "A door bell rings before anything has subscribed to its event.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".DoorBell.Ring", MissingValue.Null,
        ValueSource.Field(At + ".DoorBell.Rang").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".DoorBell.RingTwice", static () => new DoorBell().RingTwice()),
        new(At + ".DoorBell.RingSafely", static () => new DoorBell().RingSafely()),
        new(At + ".DoorBell.RingCopied", static () => new DoorBell().RingCopied()),
        new(At + ".DoorBell.RingIfAsked", static () => new DoorBell().RingIfAsked(asked: true)),
        new(At + ".DoorBell.Listeners", static () => new DoorBell().Listeners()),
        new(At + ".DoorBell.IsHeard", static () => new DoorBell().IsHeard()),
        new(At + ".DoorBell.add_Rang", static () => new DoorBell().Rang += Ignore),
        new(At + ".DoorBell.remove_Rang", static () => new DoorBell().Rang -= Ignore),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".DoorBell.add_Rang", static () => { DoorBell bell = new(); bell.Rang += Ignore; return bell.IsHeard() ? bell : null; }),
        new(At + ".DoorBell.remove_Rang", static () => { DoorBell bell = new(); bell.Rang += Ignore; bell.Rang -= Ignore; return bell.IsHeard() ? bell : null; }),
    ];

    public override void Arrange() => (_listener, _bell) = (Ignore, new DoorBell());

    public override void Repair() => _bell.Rang += _listener;

    public override void RepairDecoys() => _bell.Name = "Front";

    public override void Run() => _bell.Ring();

    private static void Ignore(object sender, EventArgs e)
    {
    }
}

public sealed class DoorBell
{
    public event EventHandler Rang;

    public string Name { get; set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Ring() => Rang(Name, EventArgs.Empty);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void RingTwice()
    {
        for (int i = 0; i < 2; i++)
        {
            Rang(this, EventArgs.Empty);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void RingSafely() => Rang?.Invoke(this, EventArgs.Empty);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void RingCopied()
    {
        EventHandler rang = Rang;
        if (rang != null)
        {
            rang(this, EventArgs.Empty);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void RingIfAsked(bool asked)
    {
        if (asked)
        {
            Rang.Invoke(this, EventArgs.Empty);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Listeners() => Rang.GetInvocationList().Length;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool IsHeard() => Rang is not null;
}
