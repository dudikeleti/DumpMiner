// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Memory;
using DumpMiner.Rules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Rules;

/// <summary>Which threads DM0011 takes for running, and when one thread's CPU time is enough for a finding.</summary>
public sealed class HighCpuRuleTests
{
    private static readonly DateTimeOffset Captured = new(2026, 3, 1, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_thread_whose_innermost_frame_is_managed_code_and_that_makes_no_blocking_call_waits_for_nothing()
    {
        Assert.True(HighCpuRule.WaitsForNothing(Activity(Blocking.None, waitsForTask: false, Managed(), Managed())));

        // Code the runtime made, such as a compiled regular expression, is managed code without a method the dump names.
        Assert.True(HighCpuRule.WaitsForNothing(Activity(Blocking.None, waitsForTask: false, Managed(), Runtime("InlinedCallFrame"))));
    }

    [Fact]
    public void A_thread_in_a_call_into_native_code_may_wait_there()
    {
        // As a thread blocked in a socket's accept is: .NET does not classify the call as a wait.
        Assert.False(HighCpuRule.WaitsForNothing(Activity(Blocking.None, waitsForTask: false, Runtime("InlinedCallFrame"), Managed())));
        Assert.False(HighCpuRule.WaitsForNothing(Activity(Blocking.None, waitsForTask: false)));
    }

    [Theory]
    [InlineData(nameof(Blocking.Lock), false)]
    [InlineData(nameof(Blocking.Wait), false)]
    [InlineData(nameof(Blocking.Sleep), false)]
    [InlineData(nameof(Blocking.Join), false)]
    [InlineData(nameof(Blocking.None), true)]
    public void A_thread_that_spins_inside_a_wait_waits(string blocking, bool waitsForTask)
    {
        Assert.False(HighCpuRule.WaitsForNothing(Activity(Enum.Parse<Blocking>(blocking), waitsForTask, Managed(), Managed())));
    }

    [Theory]
    [InlineData(600, 590, 98)]
    [InlineData(600, 540, 90)]
    [InlineData(600, 539, 89)]
    [InlineData(10, 10, 100)]
    [InlineData(10, 11, 100)]
    public void The_cpu_share_is_the_cpu_time_over_the_life_rounded_down(int livedSeconds, int usedSeconds, int percent)
    {
        var time = new ThreadCpuTime(TimeSpan.FromSeconds(usedSeconds), Captured.AddSeconds(-livedSeconds));

        Assert.Equal(percent, HighCpuRule.CpuPercent(time, Captured));
    }

    [Fact]
    public void A_cpu_share_needs_when_the_thread_started_when_the_dump_was_written_and_a_life_long_enough_to_count()
    {
        Assert.Null(HighCpuRule.CpuPercent(new ThreadCpuTime(TimeSpan.FromSeconds(9), Captured.AddSeconds(-9.9)), Captured));
        Assert.Null(HighCpuRule.CpuPercent(new ThreadCpuTime(TimeSpan.FromSeconds(60), Started: null), Captured));
        Assert.Null(HighCpuRule.CpuPercent(new ThreadCpuTime(TimeSpan.FromSeconds(60), Captured.AddMinutes(-1)), capturedAt: null));
        Assert.Equal(100, HighCpuRule.CpuPercent(new ThreadCpuTime(HighCpuRule.MinLifetime, Captured - HighCpuRule.MinLifetime), Captured));
    }

    // The thread and the frames' contexts are not read.
    private static ThreadActivity Activity(Blocking blocking, bool waitsForTask, params ClrStackFrame[] frames) =>
        new(Thread: null!, blocking, waitsForTask, WaitsUntilTaskCompletes: false, IsThreadPoolThread: false, frames, CallerIndex: -1);

    private static ClrStackFrame Managed() => new(thread: null!, context: null!, 0x1000, 0x2000, ClrStackFrameKind.ManagedMethod, method: null!, frameName: null!);

    private static ClrStackFrame Runtime(string name) => new(thread: null!, context: null!, 0x1000, 0x2000, ClrStackFrameKind.Runtime, method: null!, frameName: name);
}
