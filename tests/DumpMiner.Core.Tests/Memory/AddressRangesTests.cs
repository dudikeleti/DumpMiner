// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Memory;

namespace DumpMiner.Tests.Memory;

public sealed class AddressRangesTests
{
    [Fact]
    public void From_merges_overlapping_and_adjacent_ranges_and_drops_empty_ones()
    {
        var set = AddressRanges.From([new(0x30, 0x40), new(0x10, 0x20), new(0x18, 0x28), new(0x28, 0x2c), new(0x50, 0x50), new(0x60, 0x58)]);

        Assert.Equal([new AddressRange(0x10, 0x2c), new AddressRange(0x30, 0x40)], set.Ranges);
        Assert.Equal(0x2cUL, set.Length);
    }

    [Fact]
    public void Intersect_keeps_the_addresses_in_both()
    {
        var a = AddressRanges.From([new(0x10, 0x30), new(0x40, 0x60)]);
        var b = AddressRanges.From([new(0x20, 0x48), new(0x50, 0x70)]);

        Assert.Equal([new AddressRange(0x20, 0x30), new AddressRange(0x40, 0x48), new AddressRange(0x50, 0x60)], a.Intersect(b).Ranges);
    }

    [Fact]
    public void Subtract_keeps_the_addresses_only_in_the_first()
    {
        var a = AddressRanges.From([new(0x10, 0x30), new(0x40, 0x60)]);
        var b = AddressRanges.From([new(0x00, 0x14), new(0x20, 0x24), new(0x50, 0x80)]);

        Assert.Equal([new AddressRange(0x14, 0x20), new AddressRange(0x24, 0x30), new AddressRange(0x40, 0x50)], a.Subtract(b).Ranges);
    }

    [Fact]
    public void Union_keeps_the_addresses_in_either()
    {
        var a = AddressRanges.From([new(0x10, 0x20)]);
        var b = AddressRanges.From([new(0x20, 0x30), new(0x40, 0x50)]);

        Assert.Equal([new AddressRange(0x10, 0x30), new AddressRange(0x40, 0x50)], a.Union(b).Ranges);
    }

    [Fact]
    public void Ranges_in_ascending_order_share_one_cursor()
    {
        var set = AddressRanges.From([new(0x10, 0x20), new(0x30, 0x40)]);
        int outside = 0, overlap = 0;

        Assert.Equal([new AddressRange(0x08, 0x10), new AddressRange(0x20, 0x28)], set.Outside(new(0x08, 0x28), ref outside));
        Assert.Equal([new AddressRange(0x28, 0x30), new AddressRange(0x40, 0x48)], set.Outside(new(0x28, 0x48), ref outside));
        Assert.Equal(0x10UL, set.Overlap(new(0x08, 0x28), ref overlap));
        Assert.Equal(0x10UL, set.Overlap(new(0x18, 0x38), ref overlap));
        Assert.Equal(0UL, set.Overlap(new(0x40, 0x50), ref overlap));
    }
}
