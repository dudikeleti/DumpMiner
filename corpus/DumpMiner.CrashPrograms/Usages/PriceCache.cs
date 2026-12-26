// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.PriceCache;

/// <summary>A property of a generic type, used for several of its instantiations, and a derived type with a property of the same name.</summary>
public sealed class PriceCacheProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.PriceCache";

    private Slot<string> _slot;

    public override string Name => "price-cache";

    public override string Title => "A slot of the cache was made and never filled, and the ticker reads the length of its text.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".Ticker.Width", MissingValue.Null,
        ValueSource.Field(At + ".Slot<T>.Value").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Ticker.First", static () => Ticker.First(new Slot<int[]>())),
        new(At + ".Ticker.WidthOrZero", static () => Ticker.WidthOrZero(new Slot<string>())),
        new(At + ".Ticker.Show", static () => Ticker.Show(new Slot<object>())),
        new(At + ".Slot<T>.Describe", static () => new Slot<object>().Describe()),
        new(At + ".Slot<T>.HasValue", static () => new Slot<object>().HasValue()),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".Slot<T>.Fill", static () => { Slot<string> slot = new(); slot.Fill("7.50"); return slot.Value; }),
        new(At + ".Ticker.Clear", static () => { Slot<string> slot = new(); slot.Fill("7.50"); Ticker.Clear(slot); return slot.Value; }),
        new(At + ".Ticker.Of", static () => Ticker.Of(3).Value),
    ];

    public override IReadOnlyList<MemberChange> Makes =>
    [
        new(At + ".Ticker.Reserve", static () => Ticker.Reserve().Value),
        new(At + ".Ticker.Of", static () => Ticker.Of(3).Value),
    ];

    public override void Arrange() => _slot = Ticker.Reserve();

    public override void Repair() => _slot.Fill("7.50");

    public override void RepairDecoys() => _slot.Key = "EURUSD";

    public override void Run() => Ticker.Width(_slot);
}

public class Slot<T>
{
    public string Key { get; set; }

    public T Value { get; set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Fill(T value) => Value = value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public string Describe() => Key + Value.ToString();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool HasValue() => Value is not null;
}

public sealed class Label
{
    public string Text { get; init; } = "";
}

/// <summary>Its value is another member than that of the slot it derives from.</summary>
public sealed class NamedSlot : Slot<string>
{
    public new Label Value { get; set; }
}

public static class Ticker
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Width(Slot<string> slot) => slot.Value.Length + (slot.Key ?? "").Length;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int First(Slot<int[]> slot) => slot.Value[0];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int WidthOrZero(Slot<string> slot) => slot.Value?.Length ?? 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Show(Slot<object> slot)
    {
        object value = slot.Value;
        return value.ToString();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string OfNamed(NamedSlot slot) => slot.Value.Text;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Clear(Slot<string> slot) => slot.Value = null;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Slot<string> Reserve() => new() { Key = "EURUSD" };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Slot<object> Of(int price)
    {
        var slot = new Slot<object>();
        slot.Value = price;
        return slot;
    }
}
