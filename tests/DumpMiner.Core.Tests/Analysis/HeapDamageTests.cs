// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Analysis;

/// <summary>Which stretches of a segment without an object in them are damage, and which a dump of a running process can have.</summary>
public sealed class HeapDamageTests
{
    private const ulong Start = 0x10_0000;

    // An allocation context has 8 KiB.
    private const ulong Context = 0x2000;

    [Theory]
    [InlineData(0x1000, 0x1000)]
    [InlineData(0x5000, 0x5000)]
    [InlineData(0xff8, 0)]
    public void A_stretch_of_at_least_a_page_is_lost(ulong bytes, long lost) =>
        Assert.Equal(lost, Lost(bytes, GCSegmentKind.Generation2));

    /// <summary>A thread that was stopped between taking an object's memory and writing its type leaves the object right before its context.</summary>
    [Theory]
    [InlineData(0x18, 0)]
    [InlineData(85_000, 0)]
    [InlineData(90_000, 90_000)]
    public void An_object_that_a_thread_was_making_is_not_lost(ulong bytes, long lost) =>
        Assert.Equal(lost, HeapDamage.Lost(new UnreadStretch(Start, Start + bytes + Context, GCSegmentKind.Generation0), [new MemoryRange(Start + bytes, Start + bytes + Context)], static (_, _) => false));

    /// <summary>What precedes the context is more than an object in the making where something refers into it.</summary>
    [Fact]
    public void Referred_to_memory_before_a_context_is_lost()
    {
        var stretch = new UnreadStretch(Start, Start + 0x8000 + Context, GCSegmentKind.Generation0);
        List<(ulong, ulong)> asked = [];

        long lost = HeapDamage.Lost(stretch, [new MemoryRange(Start + 0x8000, Start + 0x8000 + Context)], (start, end) =>
        {
            asked.Add((start, end));
            return true;
        });

        Assert.Equal((0x8000, (Start, Start + 0x8000)), (lost, Assert.Single(asked)));
    }

    [Fact]
    public void What_follows_a_context_is_lost() =>
        Assert.Equal(0x3000, Lost(0x18 + Context + 0x3000, GCSegmentKind.Ephemeral, new MemoryRange(Start + 0x18, Start + 0x18 + Context)));

    [Fact]
    public void Each_of_two_contexts_excuses_the_object_before_it() =>
        Assert.Equal(0, Lost(0x40 + (2 * Context), GCSegmentKind.Generation0, new MemoryRange(Start + 0x18, Start + 0x18 + Context), new MemoryRange(Start + 0x40 + Context, Start + 0x40 + (2 * Context))));

    [Fact]
    public void A_context_elsewhere_excuses_nothing() =>
        Assert.Equal(0x1000, Lost(0x1000, GCSegmentKind.Generation0, new MemoryRange(Start + 0x10_0000, Start + 0x10_0000 + Context)));

    /// <summary>The runtime clears the memory of a large object before it writes the type, and nothing refers to the object until then.</summary>
    [Theory]
    [InlineData(GCSegmentKind.Large)]
    [InlineData(GCSegmentKind.Pinned)]
    public void A_large_stretch_is_lost_only_where_a_live_object_refers_into_it(GCSegmentKind kind)
    {
        var stretch = new UnreadStretch(Start, Start + 0x100_0000, kind);

        Assert.Equal((0, 0x100_0000), (HeapDamage.Lost(stretch, [], static (_, _) => false), HeapDamage.Lost(stretch, [], static (_, _) => true)));
    }

    [Fact]
    public void The_damage_is_told_as_a_clause()
    {
        Assert.Equal("the dump is damaged: in 12.0 KiB of its heap no object can be read, as when a file was copied in part, so a heap walk misses objects", new HeapDamage(0x3000, 2, 7).ToString());
        Assert.Equal("the dump is damaged: it lacks the stacks of 8 threads, so an object that only they hold looks like garbage", new HeapDamage(0, 8, 7).ToString());
        Assert.Equal("the dump is damaged: it lacks the stacks of 1 thread, so an object that only they hold looks like garbage", new HeapDamage(0, 1, 0).ToString());
        Assert.Equal("the dump is damaged: it gives no name for the types of 1,200 objects, so a check that looks for a type can miss them", new HeapDamage(0, 0, 1_200).ToString());
        Assert.Equal("the dump is damaged: it gives no name for the type of 1 object, so a check that looks for a type can miss it", new HeapDamage(0, 0, 1).ToString());
    }

    private static long Lost(ulong bytes, GCSegmentKind kind, params MemoryRange[] contexts) =>
        HeapDamage.Lost(new UnreadStretch(Start, Start + bytes, kind), contexts, static (_, _) => throw new InvalidOperationException("The stretch alone tells."));
}
