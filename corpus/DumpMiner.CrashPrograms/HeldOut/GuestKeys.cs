// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.GuestKeys;

/// <summary>A field that is filled when it is first asked for, that nested types, locks and events of the owner read.</summary>
public sealed class GuestKeysProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.GuestKeys";

    private Guest _guest;

    public override string Name => "guest-keys";

    public override string Title => "A guest has not picked up the key yet, and the door asks the key for its code.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".Guest.Enter", MissingValue.Null,
        ValueSource.Field(At + ".Guest._key").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Guest.PickUp", static () => new Guest("Noah").PickUp()),
        new(At + ".Guest.get_Key", static () => _ = new Guest("Noah").Key),
        new(At + ".Guest.Return", static () => new Guest("Noah").Return()),
        new(At + ".Guest.HasKeyOf", static () => new Guest("Noah").HasKeyOf(3)),
        new(At + ".Guest.Lend", static () => new Guest("Noah").Lend(new Guest("Liam"))),
        new(At + ".Guest.OnLost", static () => new Guest("Noah").Lose(false), static () => new Guest("Noah").Lose(true)),
        new(At + ".Guest+Visit.Open", static () => new Guest("Noah").Visited().Open()),
        new(At + ".Guest+Visit.Peek", static () => new Guest("Noah").Visited().Peek()),
        new(At + ".Guest.Swap", static () => new Guest("Noah").Swap(new Guest("Liam"))),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".Guest.PickUp", static () => { Guest guest = new("Noah"); guest.PickUp(); return Held(guest); }),
        new(At + ".Guest.get_Key", static () => { Guest guest = new("Noah"); _ = guest.Key; return Held(guest); }),
        new(At + ".Guest.Return", static () => { Guest guest = new("Noah"); guest.PickUp(); guest.Return(); return Held(guest); }),
        new(At + ".Guest.Lend", static () => { Guest guest = new("Noah"); guest.PickUp(); guest.Lend(new Guest("Liam")); return Held(guest); }),
        new(At + ".Guest.Swap", static () => { Guest guest = new("Noah"); guest.PickUp(); guest.Swap(new Guest("Liam")); return Held(guest); }),
    ];

    public override IReadOnlyList<MemberChange> Makes => [new(At + ".Desk.Arrive", static () => Held(Desk.Arrive("Noah")))];

    public override void Arrange() => _guest = Desk.Arrive("Noah");

    public override void Repair() => Field().SetValue(_guest, new Key(1));

    public override void Run() => _guest.Enter();

    private static System.Reflection.FieldInfo Field() => typeof(Guest).GetField("_key", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    private static object Held(Guest guest) => Field().GetValue(guest);
}

public sealed class Key(int code)
{
    public int Code { get; } = code;
}

public static class Desk
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Guest Arrive(string name) => new(name);
}

public sealed class Guest
{
    private readonly string _name;
    private readonly object _door = new();
    private Key _key;

    public Guest(string name)
    {
        _name = name;
        Lost += OnLost;
    }

    public event Action<bool> Lost;

    public Key Key
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        get => _key ??= new Key(_name.Length);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Enter() => _key.Code;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int PickUp()
    {
        lock (_door)
        {
            if (_key == null)
            {
                _key = new Key(7);
            }
        }

        return _key.Code;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Return()
    {
        Key old = _key;
        _key = null;
        return old.Code;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool HasKeyOf(int code)
    {
        lock (_door)
        {
            return _key.Code == code;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool Lend(Guest other)
    {
        if (_key is not { Code: > 0 } key)
        {
            return false;
        }

        other._key = key;
        _key = null;
        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Swap(Guest other)
    {
        (_key, other._key) = (other._key, _key);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Lose(bool found) => Lost?.Invoke(found);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Visit Visited() => new(this);

    private void OnLost(bool found)
    {
        if (!found)
        {
            GC.KeepAlive(_key.Code + 1);
        }
    }

    /// <summary>What the guest does with the door.</summary>
    public sealed class Visit(Guest guest)
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public string Open() => guest._name + guest._key.Code;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public string Peek() => guest._key == null ? guest._name : guest._name + guest._key.Code;
    }
}
