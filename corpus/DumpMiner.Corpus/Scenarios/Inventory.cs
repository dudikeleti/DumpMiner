// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Inventory;

internal sealed class Warehouse(string name)
{
    public string Name { get; } = name;

    public int Reserved { get; set; }
}

internal static class StockService
{
    /// <summary>A slow rebuild that keeps the warehouse locked for minutes, without waiting for any other lock.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Rebuild(Warehouse warehouse, ManualResetEventSlim locked)
    {
        lock (warehouse)
        {
            locked.Set();
            var until = DateTime.UtcNow.AddMinutes(10);
            while (DateTime.UtcNow < until)
            {
                Thread.Sleep(50);
                warehouse.Reserved = 0;
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Reserve(Warehouse warehouse)
    {
        lock (warehouse)
        {
            warehouse.Reserved++;
        }
    }
}
