// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class ThreadActivityTests
{
    private const string SleepForMilliseconds = "void [System.Threading.Thread]System.Threading.Thread::Sleep(int32)";

    private const string SleepForTimeSpan = "void [System.Threading.Thread]System.Threading.Thread::Sleep(valuetype [System.Runtime]System.TimeSpan)";

    private const string InfiniteTimeSpan = "valuetype [System.Runtime]System.TimeSpan [System.Runtime]System.Threading.Timeout::InfiniteTimeSpan";

    // A runtime frame, such as an InlinedCallFrame, has no method.
    private static readonly FrameDescription Transition = new(Type: null, Method: "", InCoreLibrary: false);

    private static readonly FrameDescription ContextWait =
        new("System.Windows.Threading.DispatcherSynchronizationContext", "Wait", InCoreLibrary: false, WaitsForContext: true);

    [Fact]
    public void Monitor_enter_on_net11_is_a_lock_wait_although_it_waits_on_a_handle_inside()
    {
        var (blocking, waitsForTask, caller) = ThreadActivity.Classify(
        [
            Transition,
            Core("System.Threading.WaitSubsystem+ThreadWaitInfo", "Wait"),
            Core("System.Threading.WaitSubsystem", "Wait"),
            Core("System.Threading.WaitHandle", "WaitOneNoCheck"),
            Core("System.Threading.Lock", "TryEnterSlow"),
            Core("System.Threading.Lock", "Enter"),
            Core("System.Threading.Monitor", "Enter"),
            App("Banking.Ledger", "Transfer"),
            Core("System.Threading.Thread", "StartCallback"),
        ]);

        Assert.Equal((Blocking.Lock, false, 7), (blocking, waitsForTask, caller));
    }

    [Fact]
    public void Monitor_enter_up_to_net10_is_a_lock_wait()
    {
        var result = ThreadActivity.Classify([Transition, Core("System.Threading.Monitor", "ReliableEnter"), App("Banking.Ledger", "Transfer")]);

        Assert.Equal((Blocking.Lock, false, 2), result);
    }

    [Fact]
    public void Lock_enter_scope_is_a_lock_wait()
    {
        var result = ThreadActivity.Classify(
        [
            Transition,
            Core("System.Threading.WaitHandle", "WaitOneNoCheck"),
            Core("System.Threading.Lock", "TryEnterSlow"),
            Core("System.Threading.Lock", "EnterAndGetCurrentThreadId"),
            Core("System.Threading.Lock", "EnterScope"),
            App("Banking.Ledger", "TransferGuarded"),
        ]);

        Assert.Equal((Blocking.Lock, false, 5), result);
    }

    [Fact]
    public void Get_result_on_an_unfinished_task_waits_for_the_task()
    {
        var result = ThreadActivity.Classify(
        [
            Transition,
            Core("System.Threading.Condition", "Wait"),
            Core("System.Threading.ManualResetEventSlim", "Wait"),
            Core("System.Threading.Tasks.Task", "SpinThenBlockingWait"),
            Core("System.Threading.Tasks.Task", "InternalWaitCore"),
            Core("System.Runtime.CompilerServices.TaskAwaiter", "HandleNonSuccessAndDebuggerNotification"),
            Core("System.Runtime.CompilerServices.TaskAwaiter", "GetResult"),
            App("Quotes.QuoteClient", "GetQuote"),
        ]);

        Assert.Equal((Blocking.Wait, true, 7), result);
    }

    [Fact]
    public void A_faulted_task_rethrown_through_await_is_not_a_task_wait()
    {
        var result = ThreadActivity.Classify(
        [
            Transition,
            Core("System.Runtime.ExceptionServices.ExceptionDispatchInfo", "Throw"),
            Core("System.Runtime.CompilerServices.TaskAwaiter", "ThrowForNonSuccess"),
            Core("System.Runtime.CompilerServices.TaskAwaiter", "HandleNonSuccessAndDebuggerNotification"),
            Core("System.Runtime.CompilerServices.TaskAwaiter", "GetResult"),
            App("Quotes.QuoteClient+<GetQuoteAsync>d__3", "MoveNext"),
        ]);

        Assert.Equal((Blocking.None, false, 5), result);
    }

    [Fact]
    public void Monitor_wait_is_a_signal_wait_although_it_reacquires_the_lock_inside()
    {
        var result = ThreadActivity.Classify(
        [
            Core("System.Threading.Monitor", "Enter"),
            Core("System.Threading.Monitor", "Wait"),
            App("Jobs.Queue", "Take"),
        ]);

        Assert.Equal((Blocking.Wait, false, 2), result);
    }

    [Theory]
    [InlineData("System.Threading.Thread", "Sleep", "Sleep")]
    [InlineData("System.Threading.Thread", "Join", "Join")]
    [InlineData("System.Threading.SemaphoreSlim", "Wait", "Wait")]
    [InlineData("System.Threading.ReaderWriterLockSlim", "EnterWriteLock", "Wait")]
    [InlineData("System.Threading.WaitHandle", "WaitAny", "Wait")]
    [InlineData("System.Collections.Generic.List", "Add", "None")]
    public void The_outermost_core_library_call_says_how_the_thread_blocks(string type, string method, string expected)
    {
        var result = ThreadActivity.Classify([Transition, Core(type, method), App("App.Worker", "Run")]);

        Assert.Equal((Enum.Parse<Blocking>(expected), false, 2), result);
    }

    [Fact]
    public void A_thread_with_only_core_library_frames_has_no_caller()
    {
        var result = ThreadActivity.Classify(
        [
            Transition,
            Core("System.Threading.WaitHandle", "WaitOneNoCheck"),
            Core("System.Threading.LowLevelLifoSemaphore", "WaitForSignal"),
            Core("System.Threading.PortableThreadPool+WorkerThread", "WorkerThreadStart"),
        ]);

        Assert.Equal((Blocking.Wait, false, -1), result);
    }

    [Fact]
    public void A_running_thread_is_not_blocked()
    {
        var result = ThreadActivity.Classify([App("App.Parser", "Parse"), Core("System.Threading.Monitor", "Enter")]);

        Assert.Equal((Blocking.None, false, 0), result);
    }

    [Theory]
    [InlineData("System.Threading.PortableThreadPool+GateThread", "GateThreadStart", true)]
    [InlineData("System.Threading.PortableThreadPool+WaitThread", "WaitThreadStart", true)]
    [InlineData("System.Threading.PortableThreadPool+IOCompletionPoller", "Poll", true)]
    [InlineData("System.Threading.PortableThreadPool+WorkerThread", "WorkerThreadStart", false)]
    public void The_pools_own_threads_are_told_apart_from_its_workers(string type, string method, bool expected)
    {
        FrameDescription[] frames =
        [
            Transition,
            Core("System.Threading.WaitHandle", "WaitOneNoCheck"),
            Core(type, method),
            Core("System.Threading.Thread", "StartCallback"),
        ];

        Assert.Equal(expected, ThreadActivity.IsThreadPoolHelper(frames));
    }

    [Theory]
    [InlineData("System.Runtime.CompilerServices.TaskAwaiter<System.Decimal>", "System.Runtime.CompilerServices.TaskAwaiter")]
    [InlineData("System.Collections.Generic.Dictionary<System.String, System.Collections.Generic.List<System.Int32>>+Enumerator", "System.Collections.Generic.Dictionary+Enumerator")]
    [InlineData("System.Threading.Monitor", "System.Threading.Monitor")]
    public void Generic_arguments_are_removed_from_type_names(string name, string expected) =>
        Assert.Equal(expected, ThreadActivity.StripGenericArguments(name));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_wait_that_the_runtime_hands_to_the_synchronization_context_is_still_a_task_wait(bool processingDisabled)
    {
        // WPF's context asks the runtime to call its Wait inside every wait of its thread, on .NET Framework. While the
        // dispatcher's processing is disabled, that Wait calls the native wait itself instead of the base class.
        FrameDescription contextWait = processingDisabled
            ? App("MS.Win32.UnsafeNativeMethods", "WaitForMultipleObjectsEx")
            : Core("System.Threading.SynchronizationContext", "WaitHelper");
        var result = ThreadActivity.Classify(
        [
            Transition,
            contextWait,
            ContextWait,
            Core("System.Threading.SynchronizationContext", "InvokeWaitMethodHelper"),
            Transition,
            Core("System.Threading.Monitor", "ObjWait"),
            Core("System.Threading.Monitor", "Wait"),
            Core("System.Threading.ManualResetEventSlim", "Wait"),
            Core("System.Threading.Tasks.Task", "SpinThenBlockingWait"),
            Core("System.Threading.Tasks.Task", "InternalWait"),
            Core("System.Threading.Tasks.Task", "GetResultCore"),
            Core("System.Runtime.CompilerServices.TaskAwaiter", "GetResult"),
            App("Portfolio.View", "RefreshPrices"),
            App("System.Windows.Threading.Dispatcher", "PushFrameImpl"),
        ]);

        Assert.Equal((Blocking.Wait, true, 12), result);
    }

    [Fact]
    public void A_context_wait_that_calls_its_base_class_s_wait_is_skipped_whole()
    {
        var result = ThreadActivity.Classify(
        [
            Transition,
            Core("System.Threading.SynchronizationContext", "WaitHelper"),
            ContextWait,
            new("Shell.TracingSynchronizationContext", "Wait", InCoreLibrary: false, WaitsForContext: true),
            Core("System.Threading.SynchronizationContext", "InvokeWaitMethodHelper"),
            Transition,
            Core("System.Threading.ManualResetEventSlim", "Wait"),
            Core("System.Threading.Tasks.Task", "SpinThenBlockingWait"),
            Core("System.Threading.Tasks.Task", "InternalWait"),
            Core("System.Threading.Tasks.Task", "get_Result"),
            App("Portfolio.View", "RefreshPrices"),
            App("System.Windows.Threading.Dispatcher", "PushFrameImpl"),
        ]);

        Assert.Equal((Blocking.Wait, true, 10), result);
    }

    [Fact]
    public void A_wait_reentered_inside_another_context_wait_is_classified_by_the_inner_one()
    {
        // A single-threaded apartment pumps messages while it waits, so code it runs can block again further up.
        var result = ThreadActivity.Classify(
        [
            Transition,
            Core("System.Threading.SynchronizationContext", "WaitHelper"),
            ContextWait,
            Transition,
            Core("System.Threading.ManualResetEventSlim", "Wait"),
            Core("System.Threading.Tasks.Task", "SpinThenBlockingWait"),
            Core("System.Threading.Tasks.Task", "InternalWait"),
            Core("System.Threading.Tasks.Task", "GetResultCore"),
            Core("System.Runtime.CompilerServices.TaskAwaiter", "GetResult"),
            App("Portfolio.View", "RefreshPrices"),
            Transition,
            Core("System.Threading.SynchronizationContext", "WaitHelper"),
            ContextWait,
            Transition,
            Core("System.Threading.WaitHandle", "WaitOne"),
            App("Portfolio.Feed", "Connect"),
            App("System.Windows.Threading.Dispatcher", "PushFrameImpl"),
        ]);

        Assert.Equal((Blocking.Wait, true, 9), result);
    }

    [Theory]
    [InlineData("System.Threading.Tasks.Task", "get_Result", false, true)]
    [InlineData("System.Threading.Tasks.Task", "GetResultCore", false, true)]
    [InlineData("System.Runtime.CompilerServices.TaskAwaiter", "GetResult", false, true)]
    [InlineData("System.Threading.Tasks.Task", "Wait", true, true)]
    [InlineData("System.Threading.Tasks.Task", "Wait", false, false)]
    [InlineData("System.Threading.Tasks.Task", "WaitAny", false, false)]
    [InlineData("System.Threading.Tasks.Task", "WaitAll", true, true)]
    [InlineData("System.Threading.Tasks.Task", "WaitAll", false, false)]
    [InlineData("System.Threading.Tasks.Task", "WaitAllCore", true, false)]
    public void Only_a_wait_without_timeout_or_token_lasts_until_the_task_completes(string type, string method, bool withoutTimeout, bool expected)
    {
        FrameDescription[] frames =
        [
            Transition,
            Core("System.Threading.ManualResetEventSlim", "Wait"),
            Core("System.Threading.Tasks.Task", "SpinThenBlockingWait"),
            Core("System.Threading.Tasks.Task", "InternalWaitCore"),
            new(type, method, InCoreLibrary: true, WithoutTimeout: withoutTimeout),
            App("Orders.Screen", "RefreshTotal"),
        ];

        Assert.Equal(expected, ThreadActivity.WaitsUntilCompletion(frames, callerIndex: 5));
    }

    [Theory]
    [InlineData("System.Threading.Tasks.Task.Wait()", true)]
    [InlineData("System.Threading.Tasks.Task.WaitAll(System.Threading.Tasks.Task[])", true)]
    [InlineData("System.Threading.Tasks.Task.WaitAll(System.ReadOnlySpan`1<System.Threading.Tasks.Task>)", true)]
    [InlineData("System.Threading.Tasks.Task.Wait(Int32, System.Threading.CancellationToken)", false)]
    [InlineData("System.Threading.Tasks.Task.WaitAll(System.Threading.Tasks.Task[], System.TimeSpan)", false)]
    [InlineData("System.Threading.Tasks.Task.WaitAll(System.Collections.Generic.IEnumerable`1<System.Threading.Tasks.Task>, System.Threading.CancellationToken)", false)]
    [InlineData("System.Threading.Tasks.Task.Wait", false)]
    [InlineData(null, false)]
    public void A_signature_without_a_timeout_or_token_parameter_takes_no_timeout(string? signature, bool expected) =>
        Assert.Equal(expected, ThreadActivity.TakesNoTimeout(signature));

    [Theory]
    [InlineData("ldc.i4.m1", null, SleepForMilliseconds, true)]
    [InlineData("ldc.i4.s", "-1", SleepForMilliseconds, true)]
    [InlineData("ldc.i4", "-1", SleepForMilliseconds, true)]
    [InlineData("ldsfld", InfiniteTimeSpan, SleepForTimeSpan, true)]
    [InlineData("ldc.i4", "1000", SleepForMilliseconds, false)]
    [InlineData("ldc.i4.s", "100", SleepForMilliseconds, false)]
    [InlineData("ldsfld", "valuetype [System.Runtime]System.TimeSpan Orders.Poller::Interval", SleepForTimeSpan, false)]
    [InlineData("ldloc.0", null, SleepForMilliseconds, false)]
    public void Only_a_sleep_with_an_infinite_timeout_lasts_for_good(string opCode, string? operand, string sleep, bool expected) =>
        Assert.Equal(expected, ThreadActivity.SleepsOnlyForever([Op(0, "nop"), Op(1, opCode, operand), Op(2, "call", sleep), Op(7, "ret")]));

    [Fact]
    public void A_method_that_can_also_sleep_for_a_while_can_wake()
    {
        IReadOnlyList<ILInstruction> il =
        [
            Op(0, "ldsfld", "bool Orders.Host::s_standBy"),
            Op(5, "brfalse.s", "IL_000f"),
            Op(7, "ldc.i4.m1"),
            Op(8, "call", SleepForMilliseconds),
            Op(13, "br.s", "IL_0019"),
            Op(15, "ldc.i4", "1000"),
            Op(20, "call", SleepForMilliseconds),
            Op(25, "ret"),
        ];

        Assert.False(ThreadActivity.SleepsOnlyForever(il));
    }

    [Theory]
    [InlineData("void Orders.Clock::Sleep(int32)")]
    [InlineData("void [Orders]Orders.System.Threading.Thread::Sleep(int32)")]
    [InlineData("void [System.Threading.Thread]System.Threading.Thread::SpinWait(int32)")]
    public void Only_a_call_to_thread_sleep_counts(string call)
    {
        Assert.False(ThreadActivity.SleepsOnlyForever([Op(0, "ldc.i4.m1"), Op(1, "call", call), Op(6, "ret")]));
        Assert.True(ThreadActivity.SleepsOnlyForever([Op(0, "ldc.i4", "5"), Op(5, "call", call), Op(10, "ldc.i4.m1"), Op(11, "call", SleepForMilliseconds), Op(16, "ret")]));
    }

    private static ILInstruction Op(int offset, string opCode, string? operand = null) => new(offset, opCode, operand, Token: null, Bytes: "00");

    private static FrameDescription Core(string type, string method) => new(type, method, InCoreLibrary: true);

    private static FrameDescription App(string type, string method) => new(type, method, InCoreLibrary: false);
}
