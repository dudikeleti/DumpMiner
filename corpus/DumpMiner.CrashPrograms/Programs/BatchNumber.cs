// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Batches;

/// <summary>The divisor of a remainder is an option that nobody set.</summary>
public sealed class BatchNumberProgram : CrashProgram
{
    private BatchPlanner _planner;
    private BatchOptions _options;

    public override string Name => "batch-number";

    public override string Title => "The options do not say how large a batch is, and the planner divides by the size.";

    public override CrashLabel Label { get; } = new(CrashLabel.DivideByZero, "DumpMiner.CrashPrograms.Batches.BatchPlanner.PlaceOf", MissingValue.Zero,
        ValueSource.Field("DumpMiner.CrashPrograms.Batches.BatchOptions.Size").AsKey());

    public override void Arrange()
    {
        _options = new BatchOptions { Name = "nightly", Lanes = 4 };
        _planner = new BatchPlanner(_options);
    }

    public override void Repair() => _options.Size = 100;

    public override void RepairDecoys() => _options.Offset = 1;

    public override void Run() => _planner.PlaceOf(1234);
}

public sealed class BatchOptions
{
    public string Name { get; set; }

    public int Size { get; set; }

    public int Lanes { get; set; }

    public int Offset { get; set; }
}

public sealed class BatchPlanner(BatchOptions options)
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public int PlaceOf(int item) => (item / options.Lanes) + ((item + options.Offset) % options.Size);
}
