// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class LockTableTests
{
    [Fact]
    public void Cycles_start_at_their_lowest_node_and_are_ordered_by_it()
    {
        // 1 leads into the cycle 5 -> 6 -> 5 but is not part of it; 4 waits for a thread that waits for nothing.
        var next = new Dictionary<int, int> { [1] = 6, [6] = 5, [5] = 6, [3] = 2, [2] = 3, [4] = 7 };

        List<int[]> cycles = LockTable.FindCycles(next, Comparer<int>.Default);

        Assert.Equal([[2, 3], [5, 6]], cycles);
    }

    [Fact]
    public void A_chain_without_a_cycle_has_none()
    {
        var next = new Dictionary<int, int> { [1] = 2, [2] = 3, [4] = 3 };

        Assert.Empty(LockTable.FindCycles(next, Comparer<int>.Default));
    }

    [Fact]
    public void A_longer_cycle_keeps_its_direction()
    {
        var next = new Dictionary<int, int> { [9] = 4, [4] = 7, [7] = 9 };

        Assert.Equal([[4, 7, 9]], LockTable.FindCycles(next, Comparer<int>.Default));
    }
}
