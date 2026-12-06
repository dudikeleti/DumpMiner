// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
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

    [Theory]
    [InlineData(8)]
    [InlineData(4)]
    public void The_stack_names_a_lock_when_every_reference_to_a_lock_is_to_the_same_one(int pointerSize)
    {
        // 0x10 and 0x30 refer to the same lock, as a monitor's object and its lock do; 0x20 is no lock.
        byte[] stack = Slots(pointerSize, 0x20, 0x30, 0x10, 0x20);

        Assert.Equal(0x30UL, LockTable.OnlyHeldLock(stack, 0, pointerSize, Locks));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(4)]
    public void References_to_two_locks_name_none(int pointerSize)
    {
        Assert.Null(LockTable.OnlyHeldLock(Slots(pointerSize, 0x10, 0x40), 0, pointerSize, Locks));
    }

    [Fact]
    public void A_free_lock_in_the_calling_frame_counts_against_a_held_one()
    {
        Assert.Null(LockTable.OnlyHeldLock(Slots(8, 0x10, 0x50), 0, 8, Locks));
    }

    [Fact]
    public void An_idle_lock_in_the_blocking_frames_is_a_stale_reference()
    {
        // As in a .NET 11 deadlock dump, where the frames of Lock.TryEnterSlow also referred to the idle lock of a
        // ManualResetEventSlim that the thread had waited on before.
        byte[] stack = [.. Slots(8, 0x10, 0x50, 0x30), .. Slots(8, 0x20)];

        Assert.Equal(0x10UL, LockTable.OnlyHeldLock(stack, 24, 8, Locks));
    }

    [Fact]
    public void A_released_lock_with_waiters_in_the_blocking_frames_leaves_the_answer_open()
    {
        // The lock the thread waits for may have just been released; a stale held lock must not stand in for it.
        byte[] stack = [.. Slots(8, 0x60, 0x40), .. Slots(8, 0x20)];

        Assert.Null(LockTable.OnlyHeldLock(stack, 16, 8, Locks));
    }

    [Fact]
    public void The_only_lock_is_not_named_when_it_is_free()
    {
        Assert.Null(LockTable.OnlyHeldLock(Slots(8, 0x20, 0x50, 0x50), 0, 8, Locks));
    }

    [Fact]
    public void A_stack_without_a_lock_names_none()
    {
        Assert.Null(LockTable.OnlyHeldLock(Slots(8, 0x20, 0, 0x20), 0, 8, Locks));
    }

    [Fact]
    public void A_trailing_partial_slot_is_not_read()
    {
        byte[] stack = [.. Slots(8, 0x20), .. Slots(4, 0x40)];

        Assert.Null(LockTable.OnlyHeldLock(stack, 0, 8, Locks));
    }

    [Fact]
    public void A_value_is_read_with_the_dump_s_pointer_size()
    {
        // Read as one 8-byte slot, these two 4-byte slots are 0x0000_0020_0000_0010, which is no lock.
        byte[] stack = Slots(4, 0x10, 0x20);

        Assert.Equal(0x10UL, LockTable.OnlyHeldLock(stack, 0, 4, Locks));
        Assert.Null(LockTable.OnlyHeldLock(stack, 0, 8, Locks));
    }

    [Fact]
    public void The_calling_frame_decides_when_it_refers_to_a_lock()
    {
        // The blocking frames hold a free lock and another held one, as stale values from earlier calls do.
        byte[] stack = [.. Slots(8, 0x50, 0x40), .. Slots(8, 0x20, 0x10)];

        Assert.Equal(0x10UL, LockTable.OnlyHeldLock(stack, 16, 8, Locks));
    }

    [Fact]
    public void The_blocking_frames_decide_when_the_calling_frame_refers_to_no_lock()
    {
        byte[] stack = [.. Slots(8, 0x30, 0x10), .. Slots(8, 0x20)];

        Assert.Equal(0x30UL, LockTable.OnlyHeldLock(stack, 16, 8, Locks));
        Assert.Null(LockTable.OnlyHeldLock([.. Slots(8, 0x30, 0x40), .. Slots(8, 0x20)], 16, 8, Locks));
    }

    [Fact]
    public void Two_locks_in_the_calling_frame_leave_the_answer_open()
    {
        byte[] stack = [.. Slots(8, 0x10), .. Slots(8, 0x10, 0x40)];

        Assert.Null(LockTable.OnlyHeldLock(stack, 8, 8, Locks));
    }

    [Fact]
    public void A_calling_frame_past_the_read_bytes_leaves_the_blocking_frames_to_decide()
    {
        Assert.Equal(0x10UL, LockTable.OnlyHeldLock(Slots(8, 0x20, 0x10), 64, 8, Locks));
    }

    // 0x10 and 0x30 refer to held lock 1, 0x40 to held lock 2, 0x50 to idle lock 3, 0x60 to lock 4, which is free
    // but has waiters.
    private static (ulong Lock, bool Held, bool Idle)? Locks(ulong value) => value switch
    {
        0x10 or 0x30 => (1, true, false),
        0x40 => (2, true, false),
        0x50 => (3, false, true),
        0x60 => (4, false, false),
        _ => null,
    };

    private static byte[] Slots(int pointerSize, params ulong[] values)
    {
        byte[] bytes = new byte[values.Length * pointerSize];
        for (int i = 0; i < values.Length; i++)
        {
            if (pointerSize == 8)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(i * 8), values[i]);
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), (uint)values[i]);
            }
        }

        return bytes;
    }
}
