// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Filters;

/// <summary>A lambda uses a variable of the method around it, which is null.</summary>
public sealed class RegionFilterProgram : CrashProgram
{
    private readonly Dashboard _dashboard = new();

    public override string Name => "region-filter";

    public override string Title => "A dashboard without a filter counts its stores, and the lambda compares each with the filter's region.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Filters.StoreCounter+<>c__DisplayClass0_0.<Count>b__0", MissingValue.Null,
        ValueSource.Captured("filter").AsKey(),
        ValueSource.Argument("filter", "DumpMiner.CrashPrograms.Filters.StoreCounter.Count"),
        ValueSource.Field("DumpMiner.CrashPrograms.Filters.Dashboard.Filter"));

    public override void Arrange()
    {
        for (int i = 0; i < 30; i++)
        {
            _dashboard.Stores.Add(new Store { Name = "Store " + i, Region = i % 2 == 0 ? "north" : "south" });
        }
    }

    public override void Repair() => _dashboard.Filter = new StoreFilter { Region = "north" };

    public override void RepairDecoys() => _dashboard.Stores[0].Manager = "Kim";

    public override void Run() => _dashboard.Refresh();
}

public sealed class Store
{
    public string Name { get; set; }

    public string Manager { get; set; }

    public string Region { get; set; }
}

public sealed class StoreFilter
{
    public string Region { get; set; }
}

public sealed class Dashboard
{
    public List<Store> Stores { get; } = [];

    public StoreFilter Filter { get; set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Refresh() => StoreCounter.Count(Stores, Filter);
}

public static class StoreCounter
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Count(List<Store> stores, StoreFilter filter) => stores.Count(store => store.Region == filter.Region);
}
