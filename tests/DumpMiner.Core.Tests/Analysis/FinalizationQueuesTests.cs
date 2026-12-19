// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class FinalizationQueuesTests
{
    // The fill pointers of a .NET 11 probe's queue (CFinalize::m_FillPointers): the end of the pinned object heap part,
    // then of the large object heap, generation 2, 1 and 0, the critical and the other ready objects.
    private static readonly ulong[] Net11 = [0x5587b706fce0, 0x5587b706fce0, 0x5587b706fdd0, 0x5587b706fdd0, 0x5587b706fdf8, 0x5587b706fe10, 0x5587b706fe58];

    [Fact]
    public void Each_part_runs_from_the_end_of_the_part_before_it_to_its_own_fill_pointer()
    {
        Assert.Equal(
            [
                (FinalizationQueuePart.LargeObjectHeap, 0x5587b706fce0ul, 0x5587b706fce0ul),
                (FinalizationQueuePart.Generation2, 0x5587b706fce0, 0x5587b706fdd0),
                (FinalizationQueuePart.Generation1, 0x5587b706fdd0, 0x5587b706fdd0),
                (FinalizationQueuePart.Generation0, 0x5587b706fdd0, 0x5587b706fdf8),
                (FinalizationQueuePart.ReadyCritical, 0x5587b706fdf8, 0x5587b706fe10),
                (FinalizationQueuePart.Ready, 0x5587b706fe10, 0x5587b706fe58),
            ],
            FinalizationQueues.PartsOf(Net11));
    }

    // Before .NET 5 there is no pinned object heap: the large object heap's part comes first, and its start, the
    // queue's own start, is not among the fill pointers.
    [Fact]
    public void A_queue_without_a_pinned_object_heap_part_starts_with_generation_2()
    {
        Assert.Equal(
            [FinalizationQueuePart.Generation2, FinalizationQueuePart.Generation1, FinalizationQueuePart.Generation0, FinalizationQueuePart.ReadyCritical, FinalizationQueuePart.Ready],
            FinalizationQueues.PartsOf(Net11[1..]).Select(p => p.Part));
    }

    [Fact]
    public void Fill_pointers_out_of_order_make_no_parts()
    {
        ulong[] damaged = [.. Net11];
        damaged[5] = 0x5587b706fd00;

        Assert.Empty(FinalizationQueues.PartsOf(damaged));
        Assert.Empty(FinalizationQueues.PartsOf([]));
        Assert.Empty(FinalizationQueues.PartsOf([0x5587b706fce0]));
    }

    // GetNextFinalizableObject takes the last slot of a heap's ready part first, every heap's ready part before any
    // critical part.
    [Fact]
    public void The_finalizer_thread_takes_the_last_ready_slot_first_and_critical_ones_last()
    {
        (FinalizationQueuePart, ulong, int)[] ready =
        [
            (FinalizationQueuePart.ReadyCritical, 0x1000, 0),
            (FinalizationQueuePart.ReadyCritical, 0x1008, 0),
            (FinalizationQueuePart.Ready, 0x1010, 0),
            (FinalizationQueuePart.Ready, 0x1018, 0),
            (FinalizationQueuePart.ReadyCritical, 0x2000, 1),
            (FinalizationQueuePart.Ready, 0x2008, 1),
        ];

        Dictionary<ulong, long> order = FinalizationQueues.TakingOrder(ready);

        Assert.Equal([0x1018ul, 0x1010, 0x2008, 0x1008, 0x1000, 0x2000], order.OrderBy(o => o.Value).Select(o => o.Key));
        Assert.Equal(Enumerable.Range(1, 6).Select(i => (long)i), order.Values.Order());
    }
}
