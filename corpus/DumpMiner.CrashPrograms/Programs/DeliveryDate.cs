// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Deliveries;

/// <summary>A nullable value has no value.</summary>
public sealed class DeliveryDateProgram : CrashProgram
{
    private const string Method = "DumpMiner.CrashPrograms.Deliveries.DeliveryDesk.ExpectedOn";

    private readonly DeliveryDesk _desk = new();
    private readonly List<Delivery> _deliveries = [];

    public override string Name => "delivery-date";

    public override string Title => "A delivery that has not left yet is asked for the day it arrives, which is counted from the day it left.";

    public override CrashLabel Label { get; } = new(CrashLabel.InvalidOperation, Method, MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Deliveries.Delivery.ShippedAt").AsKey());

    public override void Arrange()
    {
        for (int i = 0; i < 35; i++)
        {
            var delivery = new Delivery { Number = i, OrderedAt = new DateTime(2026, 11, 1).AddDays(i) };
            if (i != 34)
            {
                delivery.ShippedAt = delivery.OrderedAt.AddDays(1);
            }

            _deliveries.Add(delivery);
        }
    }

    public override void Repair() => _deliveries[34].ShippedAt = _deliveries[34].OrderedAt;

    public override void RepairDecoys() => _deliveries[34].SignedAt = _deliveries[34].OrderedAt;

    public override void Run()
    {
        foreach (Delivery delivery in _deliveries)
        {
            _desk.ExpectedOn(delivery, 3);
        }
    }
}

public sealed class Delivery
{
    public int Number { get; set; }

    public DateTime OrderedAt { get; set; }

    public DateTime? SignedAt { get; set; }

    public DateTime? ShippedAt { get; set; }
}

public sealed class DeliveryDesk
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public DateTime ExpectedOn(Delivery delivery, int days) =>
        delivery.ShippedAt.Value.AddDays(delivery.SignedAt.HasValue ? 0 : days);
}
