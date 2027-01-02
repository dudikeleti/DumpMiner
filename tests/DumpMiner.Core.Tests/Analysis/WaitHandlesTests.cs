// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

/// <summary>Which of the handles on a waiting thread's stack its call of <c>WaitOne</c> waits for.</summary>
public sealed class WaitHandlesTests
{
    private const int Call = 9;

    [Fact]
    public void The_only_handle_is_the_one()
    {
        Assert.Equal(0xA0UL, WaitHandles.HandleOf([(0xA0, Call)], Call));
        Assert.Equal(0xA0UL, WaitHandles.HandleOf([(0xA0, 4), (0xA0, Call + 1)], Call));
        Assert.Null(WaitHandles.HandleOf([], Call));
    }

    // As on macOS, where a Mutex with a name waits for one without a name first.
    [Fact]
    public void Of_a_wait_inside_another_the_outer_one_counts()
    {
        Assert.Equal(0xA0UL, WaitHandles.HandleOf([(0xB0, 4), (0xA0, Call)], Call));
        Assert.Equal(0xA0UL, WaitHandles.HandleOf([(0xB0, 3), (0xB0, 4), (0xA0, Call - 1)], Call));
    }

    [Fact]
    public void Several_handles_that_the_frames_do_not_tell_apart_name_none()
    {
        Assert.Null(WaitHandles.HandleOf([(0xA0, Call), (0xB0, Call)], Call));

        // The caller's own handles can be those of other waits.
        Assert.Null(WaitHandles.HandleOf([(0xA0, Call + 1), (0xB0, Call + 1)], Call));
    }
}
