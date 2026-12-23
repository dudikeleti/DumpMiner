// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.CarrierBatches;

/// <summary>The objects that miss the value reference one object that few others do.</summary>
public sealed class SameBatchProgram : ComparedProgram
{
    private readonly List<Shipment> _shipments = [];

    public override string Name => "same-batch";

    public override string Title => "The 12 shipments of one batch have no carrier, and a label of one prints the carrier's code.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.CarrierBatches.LabelPrinter.Print", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.CarrierBatches.Shipment.Carrier").AsKey());

    public override IReadOnlyList<object> Objects => _shipments;

    public override IReadOnlyList<Trait> Traits => [Trait.Value("Batch")];

    public override void Arrange()
    {
        Batch[] batches = [.. Enumerable.Range(0, 40).Select(static i => new Batch { Number = i })];
        Carrier[] carriers = [new() { Code = "DHL" }, new() { Code = "UPS" }, new() { Code = "DPD" }];
        for (int i = 0; i < 480; i++)
        {
            Batch batch = batches[i / 12];
            _shipments.Add(new Shipment { Batch = batch, Barcode = $"S{i:D6}", Carrier = batch.Number == 17 ? null : carriers[i % 3], IsExpress = i % 2 == 0 });
        }
    }

    public override void Repair() => _shipments[210].Carrier = _shipments[0].Carrier;

    public override void Run() => LabelPrinter.Print(_shipments[210]);
}

public sealed class Batch
{
    public int Number { get; init; }
}

public sealed class Carrier
{
    public string Code { get; init; }
}

public sealed class Shipment
{
    public Batch Batch { get; init; }

    public string Barcode { get; init; }

    public Carrier Carrier { get; set; }

    public bool IsExpress { get; init; }
}

public static class LabelPrinter
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Print(Shipment shipment) => shipment.Carrier.Code + " " + shipment.Barcode;
}
