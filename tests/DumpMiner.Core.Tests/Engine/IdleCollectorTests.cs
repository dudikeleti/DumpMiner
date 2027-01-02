// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Engine;

namespace DumpMiner.Tests.Engine;

public sealed class IdleCollectorTests
{
    private readonly ManualTime _time = new();
    private int _collections;

    [Fact]
    public void Memory_is_given_back_after_the_last_request_ends_and_once_more_when_the_pools_let_go()
    {
        using IdleCollector idle = Create();
        Assert.Null(_time.Due);

        idle.Enter();
        idle.Exit();
        Assert.Equal(IdleCollector.Delay, _time.Due);

        _time.Fire();
        Assert.Equal(1, _collections);
        Assert.Equal(IdleCollector.PoolDelay, _time.Due);

        _time.Fire();
        Assert.Equal(2, _collections);
        Assert.Null(_time.Due);
    }

    [Fact]
    public void A_request_starts_the_wait_anew()
    {
        using IdleCollector idle = Create();
        idle.Enter();
        idle.Exit();
        _time.Fire();

        idle.Enter();
        Assert.Null(_time.Due);

        idle.Exit();
        Assert.Equal(IdleCollector.Delay, _time.Due);
        _time.Fire();
        Assert.Equal(IdleCollector.PoolDelay, _time.Due);
    }

    [Fact]
    public void Requests_that_overlap_count_until_the_last_of_them_ends()
    {
        using IdleCollector idle = Create();

        idle.Enter();
        idle.Enter();
        idle.Exit();
        Assert.Null(_time.Due);

        idle.Exit();
        Assert.Equal(IdleCollector.Delay, _time.Due);
    }

    [Fact]
    public void A_request_puts_the_collection_off_even_when_the_timer_has_already_fired()
    {
        using IdleCollector idle = Create();
        idle.Enter();
        idle.Exit();

        idle.Enter();
        Assert.Null(_time.Due);
        _time.Fire();
        Assert.Equal(0, _collections);

        idle.Exit();
        _time.Fire();
        Assert.Equal(1, _collections);
    }

    private IdleCollector Create() => new(_time, () => _collections++);

    /// <summary>The time of one timer, which runs out only when a test says so.</summary>
    private sealed class ManualTime : TimeProvider
    {
        private Action? _callback;

        public TimeSpan? Due { get; private set; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _callback = () => callback(state);
            var timer = new ManualTimer(this);
            timer.Change(dueTime, period);
            return timer;
        }

        public void Fire()
        {
            Due = null;
            _callback!();
        }

        private sealed class ManualTimer(ManualTime time) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Assert.Equal(Timeout.InfiniteTimeSpan, period);
                time.Due = dueTime == Timeout.InfiniteTimeSpan ? null : dueTime;
                return true;
            }

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
