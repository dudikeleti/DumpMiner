// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class CollectionHistoryTests
{
    [Theory]
    [InlineData(30_000, 30_000, 0, true)]
    [InlineData(64, 336, 0, false)]
    [InlineData(2, 3, 1, false)]
    [InlineData(3, 4, 0, false)]
    [InlineData(4, 1, 0, false)]
    [InlineData(20, 20, 10, false)]
    public void Nothing_was_removed_only_when_every_change_added_an_item(int count, int version, int freeSlots, bool nothingRemoved) =>
        Assert.Equal(nothingRemoved, new CollectionHistory(count, version, freeSlots).NothingRemoved);

    [Theory]
    [InlineData(4_010, 4_000, 10, true)]
    [InlineData(4_011, 4_000, 10, false)]
    [InlineData(4_000, 4_000, 10, false)]
    public void The_changes_in_which_a_queue_grew_added_no_item(int version, int count, int growths, bool nothingRemoved) =>
        Assert.Equal(nothingRemoved, new CollectionHistory(count, version, FreeSlots: 0, growths).NothingRemoved);

    [Theory]
    [InlineData(4_096, 11, true)] // 0, 4, 8, 16, ... 4,096
    [InlineData(4_096, 12, false)]
    [InlineData(4_096, 0, true)]
    [InlineData(100, 2, true)] // new Queue<T>(25)
    [InlineData(100, 3, false)]
    [InlineData(6, 1, true)] // new Queue<T>(2), which grows by at least four
    [InlineData(7, 1, true)]
    [InlineData(3, 1, false)]
    public void A_queue_grew_as_often_as_its_array_says(int capacity, int times, bool possible) =>
        Assert.Equal(possible, ClrCollections.CanHaveGrown(capacity, times));
}
