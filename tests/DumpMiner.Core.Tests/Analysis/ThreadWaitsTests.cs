// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class ThreadWaitsTests
{
    [Fact]
    public void Each_circle_starts_at_its_lowest_thread_and_leaves_out_who_only_waits_for_it()
    {
        // 1 waits for the circle 5 -> 9 -> 6 -> 5; 4 waits for 7, which waits for nothing.
        Assert.Equal([[2, 3], [5, 9, 6]], Find((1, [6]), (5, [9]), (9, [6]), (6, [5]), (3, [2]), (2, [3]), (4, [7])));
    }

    [Fact]
    public void A_thread_that_waits_for_several_is_in_the_shortest_circle_through_it()
    {
        // As a writer that waits for each reader of a lock: only reader 4 leads back, and 3 only through 4.
        Assert.Equal([[1, 4]], Find((1, [2, 3, 4]), (3, [4]), (4, [1])));
    }

    [Fact]
    public void Threads_in_one_knot_are_reported_once()
    {
        // Four threads wait for the lock of 1, which waits for the tasks that all four run.
        Assert.Equal([[1, 2]], Find((1, [2, 3, 4, 5]), (2, [1]), (3, [1]), (4, [1]), (5, [1])));
    }

    [Fact]
    public void Two_knots_of_which_one_waits_for_the_other_are_two_circles()
    {
        Assert.Equal([[1, 2], [3, 4]], Find((1, [2]), (2, [1, 3]), (3, [4]), (4, [3])));
    }

    [Fact]
    public void Waits_that_end_at_a_running_thread_are_no_circle()
    {
        Assert.Empty(Find((1, [2]), (2, [3, 4]), (4, [3])));
    }

    private static List<List<int>> Find(params (int Waiter, int[] On)[] waits) =>
        ThreadWaits.FindCircles(waits.ToDictionary(static w => w.Waiter, static w => (IReadOnlyList<int>)w.On));
}
