// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.BatchSizes;

/// <summary>A field that is zero, which some code divides by.</summary>
public sealed class BatchSizesProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.BatchSizes";

    private Batch _batch;

    public override string Name => "batch-sizes";

    public override string Title => "A batch was read without its size, and the number of pages is divided by it.";

    public override CrashLabel Label { get; } = new(CrashLabel.DivideByZero, At + ".Paging.Pages", MissingValue.Zero,
        ValueSource.Field(At + ".Batch.Size").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Paging.Rest", static () => Paging.Rest(100, Unsized())),
        new(At + ".Paging.PagesOrOne", static () => Paging.PagesOrOne(100, Unsized())),
        new(At + ".Paging.PagesIfSized", static () => Paging.PagesIfSized(100, Unsized())),
        new(At + ".Paging.AtLeastOne", static () => Paging.AtLeastOne(100, Unsized())),
        new(At + ".Paging.Ratio", static () => Paging.Ratio(100, Unsized())),
        new(At + ".Paging.Times", static () => Paging.Times(100, Unsized())),
        new(At + ".Paging.Copied", static () => Paging.Copied(100, Unsized())),
        new(At + ".Paging.NegativeChecked", static () => Paging.NegativeChecked(100, Unsized())),
        new(At + ".Paging.Positive", static () => Paging.Positive(100, Unsized())),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".Batches.Read", static () => Batches.Read("7").Size),
        new(At + ".Batches.Clear", static () => { Batch batch = Batches.Read("7"); Batches.Clear(batch); return batch.Size; }),
    ];

    public override IReadOnlyList<MemberChange> Makes =>
    [
        new(At + ".Batches.Read", static () => Batches.Read("7").Size),
        new(At + ".Batches.Unnamed", static () => Batches.Unnamed().Size),
    ];

    public override void Arrange() => _batch = Unsized();

    public override void Repair() => _batch.Size = 25;

    public override void RepairDecoys() => _batch.Order = 3;

    public override void Run() => Paging.Pages(100, _batch);

    private static Batch Unsized() => Batches.Unnamed();
}

public sealed class Batch
{
    public string Name;

    public int Size;

    public int Order;
}

public static class Batches
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Batch Read(string size)
    {
        var batch = new Batch { Name = "Read" };
        if (int.TryParse(size, out int parsed))
        {
            batch.Size = parsed;
        }

        return batch;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Batch Unnamed() => new() { Order = 1 };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Clear(Batch batch)
    {
        batch.Name = null;
        batch.Size = 0;
    }
}

public static class Paging
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Pages(int rows, Batch batch) => (rows / batch.Size) + batch.Order;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Rest(int rows, Batch batch) => rows % batch.Size;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int PagesOrOne(int rows, Batch batch) => batch.Size == 0 ? 1 : rows / batch.Size;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int PagesIfSized(int rows, Batch batch)
    {
        if (batch.Size > 0)
        {
            return rows / batch.Size;
        }

        return 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int AtLeastOne(int rows, Batch batch) => rows / Math.Max(1, batch.Size);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static double Ratio(int rows, Batch batch) => (double)rows / batch.Size;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Times(int rows, Batch batch) => rows * batch.Size;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static long Copied(int rows, Batch batch)
    {
        long size = batch.Size;
        return rows / size;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int NegativeChecked(int rows, Batch batch)
    {
        if (batch.Size < 0)
        {
            return 0;
        }

        return rows / batch.Size;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Positive(int rows, Batch batch) => batch.Size <= 0 ? 0 : rows / batch.Size;
}
