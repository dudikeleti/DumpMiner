// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Rules;
using Microsoft.Diagnostics.Runtime;
using PoolState = DumpMiner.Rules.ThreadPoolStarvationRule.PoolState;

namespace DumpMiner.Tests.Rules;

/// <summary>How DM0007 counts the pool's threads, how sure it is, and what it reads in the pool's log.</summary>
public sealed class ThreadPoolStarvationRuleTests
{
    [Fact]
    public void Threads_that_sleep_or_wait_for_io_hold_the_pool_and_only_threads_in_dotnets_own_waits_are_idle()
    {
        List<ThreadActivity> pool =
        [
            Thread(Blocking.Wait, callerIndex: 10, waitsForTask: true),
            Thread(Blocking.Lock, callerIndex: 3),
            Thread(Blocking.Sleep, callerIndex: 3),
            Thread(Blocking.Io, callerIndex: 9),

            // .NET runs a synchronous read on the pool for an asynchronous call, without a frame of the program.
            Thread(Blocking.Io, callerIndex: -1),
            Thread(Blocking.None, callerIndex: 0),

            // Waiting for work, and a sleep or a wait of .NET's own work item.
            Thread(Blocking.Wait, callerIndex: -1),
            Thread(Blocking.Sleep, callerIndex: -1),
            Thread(Blocking.None, callerIndex: -1),
        ];

        var (blocked, running) = ThreadPoolStarvationRule.Occupation(pool);

        Assert.Equal(pool[..5], blocked);
        Assert.Equal([pool[5]], running);
    }

    [Theory]
    [InlineData(6, 6, 0, Confidence.High)]
    [InlineData(3, 6, 0, Confidence.High)]
    [InlineData(2, 5, 1, Confidence.Medium)]
    [InlineData(1, 9, 3, Confidence.Medium)]
    [InlineData(2, 5, 0, Confidence.Low)]
    [InlineData(1, 9, 0, Confidence.Low)]
    public void When_fewer_than_half_of_the_threads_are_blocked_confidence_rests_on_the_starvation_the_pool_logged(int blocked, int threads, int starvation, Confidence expected)
    {
        var (confidence, doubt) = ThreadPoolStarvationRule.Assess(blocked, threads, State(minThreads: 4, activeWorkers: threads, starvation));

        Assert.Equal(expected, confidence);
        Assert.Equal(expected != Confidence.High, doubt?.StartsWith("Fewer than half of the pool's threads are blocked", StringComparison.Ordinal) == true);
        Assert.Equal(expected == Confidence.Low, doubt?.EndsWith("the pool's log shows no thread it added because work starved.", StringComparison.Ordinal) == true);
        Assert.Equal(expected == Confidence.High, doubt is null);
    }

    [Fact]
    public void Without_the_pools_log_fewer_than_half_blocked_is_low()
    {
        Assert.Equal(Confidence.Low, ThreadPoolStarvationRule.Assess(2, 5, state: null).Confidence);
    }

    [Theory]
    [InlineData(6, 6)]
    [InlineData(2, 6)]
    public void Confidence_is_low_when_the_pool_runs_fewer_threads_than_its_minimum_which_it_starts_without_delay(int blocked, int threads)
    {
        var (confidence, doubt) = ThreadPoolStarvationRule.Assess(blocked, threads, State(minThreads: 8, activeWorkers: threads));

        Assert.Equal(Confidence.Low, confidence);
        Assert.EndsWith(
            "The pool runs 6 worker threads, fewer than its minimum of 8, which it starts without delay, so work may wait in its queue only for a moment.",
            doubt,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Without_the_pools_settings_confidence_does_not_consider_the_minimum()
    {
        Assert.Equal((Confidence.High, null), ThreadPoolStarvationRule.Assess(6, 6, state: null));
    }

    [Fact]
    public void Every_starvation_entry_counts_and_a_cooperative_blocking_entry_only_when_it_raises_the_thread_count()
    {
        HillClimbingLogEntry[] log =
        [
            Entry(HillClimbingTransition.CooperativeBlocking, 8),
            Entry(HillClimbingTransition.CooperativeBlocking, 9),

            // The blocked threads were released, and the pool lowered its count with the same transition.
            Entry(HillClimbingTransition.CooperativeBlocking, 6),
            Entry(HillClimbingTransition.Starvation, 7),
            Entry(HillClimbingTransition.ClimbingMove, 6),
            Entry(HillClimbingTransition.CooperativeBlocking, 7),
            Entry(HillClimbingTransition.Starvation, 8),
        ];

        Assert.Equal((2, 3), PoolState.CountAdjustments(log, minThreads: 4));
    }

    [Fact]
    public void The_first_entry_counts_against_the_minimum_unless_the_full_log_has_dropped_the_entries_before_it()
    {
        HillClimbingLogEntry[] log = [Entry(HillClimbingTransition.CooperativeBlocking, 9), .. Enumerable.Repeat(Entry(HillClimbingTransition.ClimbingMove, 9), 199)];

        Assert.Equal((0, 1), PoolState.CountAdjustments(log[..^1], minThreads: 4));
        Assert.Equal((0, 0), PoolState.CountAdjustments(log[..^1], minThreads: 9));
        Assert.Equal((0, 0), PoolState.CountAdjustments(log, minThreads: 4));
    }

    private static ThreadActivity Thread(Blocking blocking, int callerIndex, bool waitsForTask = false) =>
        new(Thread: null!, blocking, waitsForTask, WaitsUntilTaskCompletes: false, IsThreadPoolThread: true, Frames: [], callerIndex);

    private static PoolState State(int minThreads, int activeWorkers, int starvation = 0) =>
        new(minThreads, MaxThreads: 32767, activeWorkers, CpuUtilization: 0, starvation, BlockingAdjustments: 0);

    private static HillClimbingLogEntry Entry(HillClimbingTransition transition, int threads) => new(0, transition, threads, 0, 0);
}
