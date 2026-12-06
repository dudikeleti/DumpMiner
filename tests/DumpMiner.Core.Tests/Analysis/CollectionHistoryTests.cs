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
}
