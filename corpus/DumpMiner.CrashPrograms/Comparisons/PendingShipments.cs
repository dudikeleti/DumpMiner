// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Pending;

/// <summary>The missing value is an empty nullable one, and another field is null in the same objects.</summary>
public sealed class PendingShipmentsProgram : ComparedProgram
{
    private readonly List<Shipment> _shipments = [];

    public override string Name => "pending-shipments";

    public override string Title => "Shipments that have not left have neither a date nor a tracking number, and the age of one is counted from the date.";

    public override CrashLabel Label { get; } = new(CrashLabel.InvalidOperation, "DumpMiner.CrashPrograms.Pending.ShipmentAge.Days", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Pending.Shipment.ShippedOn").AsKey());

    public override IReadOnlyList<object> Objects => _shipments;

    public override IReadOnlyList<Trait> Traits => [Trait.Null("Tracking")];

    public override void Arrange()
    {
        for (int i = 0; i < 250; i++)
        {
            bool pending = i % 9 == 4;
            _shipments.Add(new Shipment { Id = i, ShippedOn = pending ? null : new DateTime(2026, 9, 1).AddDays(i % 60), Tracking = pending ? null : $"1Z{i * 7919}" });
        }
    }

    public override void Repair() => _shipments[103].ShippedOn = new DateTime(2026, 12, 1);

    public override void RepairDecoys() => _shipments[103].Tracking = "1Z0";

    public override void Run() => ShipmentAge.Days(_shipments[103], new DateTime(2026, 12, 24));
}

public sealed class Shipment
{
    public int Id { get; init; }

    public DateTime? ShippedOn { get; set; }

    public string Tracking { get; set; }
}

public static class ShipmentAge
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Days(Shipment shipment, DateTime today) => (today - shipment.ShippedOn.Value).Days;
}
