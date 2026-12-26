// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.HelperChecks;

/// <summary>Checks that another method makes: a property, a helper that throws, an interface, a delegate, a filter.</summary>
public sealed class HelperChecksProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.HelperChecks";

    private Parcel _parcel;

    public override string Name => "helper-checks";

    public override string Title => "A parcel was never given a carrier, and the pickup note reads the carrier's phone number.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".Notes.Pickup", MissingValue.Null,
        ValueSource.Field(At + ".Parcel.Carrier").AsKey().Or(ValueSource.Field(At + ".Parcel._carrier")));

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Parcel.get_HasCarrier", static () => _ = New().HasCarrier),
        new(At + ".Parcel.EnsureCarrier", static () => New().EnsureCarrier()),
        new(At + ".Parcel.RequireCarrier", static () => Try(static () => New().RequireCarrier())),
        new(At + ".Parcel.TryGetCarrier", static () => New().TryGetCarrier(out _)),
        new(At + ".CarrierRule.Allows", static () => new CarrierRule().Allows(New())),
        new(At + ".ParcelChecks.IsReady", static () => New().IsReady()),
        new(At + ".Notes.ByProperty", static () => Notes.ByProperty(New())),
        new(At + ".Notes.ByRequire", static () => Try(static () => Notes.ByRequire(New()))),
        new(At + ".Notes.ByEnsure", static () => Notes.ByEnsure(New())),
        new(At + ".Notes.ByRule", static () => Notes.ByRule(New(), new CarrierRule())),
        new(At + ".Notes.ByExtension", static () => Notes.ByExtension(New())),
        new(At + ".Notes.ByDelegate", static () => Notes.ByDelegate(New(), static p => p.Carrier != null)),
        new(At + ".Notes.ByFilter", static () => Notes.ByFilter([New(), New()])),
        new(At + ".Notes.ByFindIndex", static () => Notes.ByFindIndex([New()])),
        new(At + ".Notes.AfterWeighing", static () => Notes.AfterWeighing(New())),
        new(At + ".Notes.AfterLogging", static () => Notes.AfterLogging(New())),
        new(At + ".Notes.OfAll", static () => Notes.OfAll([New()])),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".Parcel.EnsureCarrier", static () => { Parcel parcel = New(); parcel.EnsureCarrier(); return parcel.Carrier; }),
        new(At + ".Dispatch.Give", static () => { Parcel parcel = New(); Dispatch.Give(parcel, new Carrier()); return parcel.Carrier; }),
    ];

    public override IReadOnlyList<MemberChange> Makes => [new(At + ".Dispatch.Register", static () => Dispatch.Register(3).Carrier)];

    public override void Arrange() => _parcel = New();

    public override void Repair() => Dispatch.Give(_parcel, new Carrier());

    public override void RepairDecoys() => _parcel.Weight = 12;

    public override void Run() => Notes.Pickup(_parcel);

    private static Parcel New() => Dispatch.Register(2);

    private static void Try(Action run)
    {
        try
        {
            run();
        }
        catch (InvalidOperationException)
        {
        }
    }
}

public sealed class Carrier
{
    public string Phone { get; set; } = "555-0100";
}

public sealed class Parcel(int weight)
{
    private Carrier _carrier;

    public int Weight { get; set; } = weight;

    public Carrier Carrier
    {
        get => _carrier;
        set => _carrier = value;
    }

    public bool HasCarrier => _carrier is not null;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void EnsureCarrier() => _carrier ??= new Carrier();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void RequireCarrier()
    {
        if (Carrier == null)
        {
            throw new InvalidOperationException("The parcel has no carrier.");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool TryGetCarrier(out Carrier carrier)
    {
        carrier = Carrier;
        return carrier != null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Weigh() => Weight * 10;
}

public interface IParcelRule
{
    bool Allows(Parcel parcel);
}

public sealed class CarrierRule : IParcelRule
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool Allows(Parcel parcel) => parcel.Carrier != null;
}

public static class ParcelChecks
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool IsReady(this Parcel parcel) => parcel is { Carrier: not null, Weight: > 0 };
}

public static class Dispatch
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Parcel Register(int weight) => new(weight);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Give(Parcel parcel, Carrier carrier) => parcel.Carrier = carrier;
}

public static class Notes
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Pickup(Parcel parcel) => parcel.Weight + " kg, call " + parcel.Carrier.Phone;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string ByProperty(Parcel parcel) => parcel.HasCarrier ? parcel.Carrier.Phone : "";

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string ByRequire(Parcel parcel)
    {
        parcel.RequireCarrier();
        return parcel.Carrier.Phone;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string ByEnsure(Parcel parcel)
    {
        parcel.EnsureCarrier();
        return parcel.Carrier.Phone;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string ByRule(Parcel parcel, IParcelRule rule)
    {
        if (!rule.Allows(parcel))
        {
            return "";
        }

        return parcel.Carrier.Phone;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string ByExtension(Parcel parcel) => parcel.IsReady() ? parcel.Carrier.Phone : "";

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string ByDelegate(Parcel parcel, Func<Parcel, bool> ready) => ready(parcel) ? parcel.Carrier.Phone : "";

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string ByFilter(List<Parcel> parcels)
    {
        string phones = "";
        foreach (Parcel parcel in parcels.Where(static p => p.Carrier != null))
        {
            phones += parcel.Carrier.Phone;
        }

        return phones;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string ByFindIndex(List<Parcel> parcels)
    {
        int index = parcels.FindIndex(static p => p.HasCarrier);
        return index < 0 ? "" : parcels[index].Carrier.Phone;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string AfterWeighing(Parcel parcel)
    {
        int weight = parcel.Weigh();
        return parcel.Carrier.Phone + weight;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string AfterLogging(Parcel parcel)
    {
        Console.Out.Write("");
        string phone = parcel.Carrier.Phone;
        Console.Out.Write("");
        return phone;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int OfAll(List<Parcel> parcels) => parcels.Sum(static p => p.Carrier.Phone.Length);
}
