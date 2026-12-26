// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class HeapStateTests
{
    [Theory]
    [InlineData(1.0, true, "all of it in the dump")]
    [InlineData(1.0, false, "all of it in the dump, written during a garbage collection, so a heap walk can miss objects")]
    [InlineData(0.99999, true, "99.9% of it in the dump, with every object and reference")]
    [InlineData(0.1399, false, "13.9% of it in the dump, so a heap walk can miss objects")]
    [InlineData(0.00002, true, "<0.1% of it in the dump, with every object and reference")]
    [InlineData(0.0, true, "0.0% of it in the dump, with every object and reference")]
    [InlineData(null, null, "not measured")]
    public void Describes_the_share_without_rounding_up_to_the_whole_heap(double? coverage, bool? walkable, string text) =>
        Assert.Equal(text, new HeapState(coverage, walkable).ToString());

    [Fact]
    public void An_unknown_state_holds_only_what_needs_no_heap()
    {
        var unknown = new HeapState(null, null);

        Assert.Equal((true, false, false), (unknown.Holds(HeapAccess.None), unknown.Holds(HeapAccess.Objects), unknown.Holds(HeapAccess.Contents)));
    }

    [Fact]
    public void A_heap_with_a_lost_part_holds_only_what_needs_no_heap()
    {
        var damaged = new HeapState(1, true) { Damage = new HeapDamage(0x3000, 0, 0) };

        Assert.Equal((null, OutcomeReason.DumpDamaged, OutcomeReason.DumpDamaged), (damaged.Shortfall(HeapAccess.None), damaged.Shortfall(HeapAccess.Objects), damaged.Shortfall(HeapAccess.Contents)));
        Assert.Equal(damaged.Damage.ToString(), damaged.Explain(OutcomeReason.DumpDamaged));
        Assert.Equal("To check it, copy the dump file again from where it was written, or capture the dump again.", damaged.Remedy(OutcomeReason.DumpDamaged, "To check it"));
        Assert.Equal("To check it, copy the dump file again from where it was written.", damaged.Remedy(OutcomeReason.DumpDamaged, "To check it", crashed: true));
    }

    [Fact]
    public void What_the_dump_never_held_goes_before_what_it_lost() =>
        Assert.Equal(OutcomeReason.HeapNotInDump, new HeapState(0.5, false) { Damage = new HeapDamage(0x3000, 0, 0) }.Shortfall(HeapAccess.Objects));
}
