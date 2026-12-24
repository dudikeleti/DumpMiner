// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Current;

/// <summary>A thread-static field has a value on another thread, not on the one that reads it.</summary>
public sealed class CurrentSessionProgram : CrashProgram
{
    private bool _repaired;

    public override string Name => "current-session";

    public override string Title => "The session of the current thread was set on another thread, and the menu reads its user.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Current.Menu.Title", MissingValue.Null,
        ValueSource.Static("DumpMiner.CrashPrograms.Current.ShopSession.Current").AsKey());

    public override void Arrange()
    {
        ShopSession.Default = new ShopSession { User = "guest" };
        ShopSession.Current = ShopSession.Default;
    }

    public override void Repair() => _repaired = true;

    public override bool RepairWritesTheValue => false;

    public override void Run()
    {
        ShopSession mine = ShopSession.Current;
        ShopSession.Current = _repaired ? ShopSession.Default : null;
        try
        {
            Menu.Title("Start");
        }
        finally
        {
            ShopSession.Current = mine;
        }
    }
}

public sealed class ShopSession
{
    [ThreadStatic]
    public static ShopSession Current;

    public static ShopSession Default;

    public string User;
}

public static class Menu
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Title(string page) => page + " for " + ShopSession.Current.User + ShopSession.Default.User;
}
