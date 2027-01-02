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

    // From .NET 10 on, the compiler can put all of WaitHandle.WaitOne into the method that calls it.
    [Fact]
    public void A_wait_for_a_handle_that_was_compiled_into_its_caller_is_a_wait()
    {
        FrameDescription native = Core("System.Threading.WaitHandle", ThreadActivity.CalledMethod("<WaitOneCore>g____PInvoke|0_0")!);

        Assert.Equal((Blocking.Wait, false, 2), ThreadActivity.Classify([native, native, App("Shop.Journal", "Append")]));
        Assert.Equal(
            (Blocking.Wait, false, 3),
            ThreadActivity.Classify([Transition, Core("System.Threading.WaitSubsystem+NamedMutex", "Wait_Locked"), Core("System.Threading.WaitSubsystem", "Wait"), App("Shop.Journal", "Append")]));
    }

    // On .NET 11, a wait ends in this native call, the last one on Windows. Once the runtime has optimized the code, the frame
    // of the method that was called can be the only other one.
    [Theory]
    [InlineData("Interop+Sys", "LowLevelMonitor_Wait")]
    [InlineData("Interop+Sys", "LowLevelMonitor_TimedWait")]
    [InlineData("Interop+Kernel32", "WaitForMultipleObjectsEx")]
    public void A_wait_whose_frames_were_all_compiled_into_the_call_is_a_wait(string type, string native)
    {
        FrameDescription wait = Core(type, native);

        Assert.Equal((Blocking.Wait, true, 3), ThreadActivity.Classify([wait, wait, Core("System.Threading.Tasks.Task", "InternalWaitCore"), App("Shop.Stock", "Sync")]));
        Assert.Equal((Blocking.Wait, true, -1), ThreadActivity.Classify([wait, Core("System.Threading.Tasks.Task", "InternalWaitCore"), Core("System.Threading.Thread", "StartCallback")]));
        Assert.Equal((Blocking.Wait, false, 1), ThreadActivity.Classify([wait, App("Shop.Stock", "WaitForPulse")]));
        Assert.Equal((Blocking.Sleep, false, 2), ThreadActivity.Classify([wait, Core("System.Threading.Thread", "Sleep"), App("Shop.Stock", "Pause")]));
        Assert.Equal((Blocking.None, false, -1), ThreadActivity.Classify([wait, Core("System.Threading.PortableThreadPool+WorkerThread", "WorkerThreadStart")]));
    }

    [Fact]
    public void A_sleep_that_was_compiled_into_its_caller_is_a_sleep()
    {
        FrameDescription sleep = Core("Interop+Kernel32", ThreadActivity.CalledMethod("<SleepEx>g____PInvoke|292_0")!);

        Assert.Equal((Blocking.Sleep, false, 2), ThreadActivity.Classify([sleep, sleep, App("Shop.Stock", "Pause")]));
        Assert.Equal(WaitTarget.None, ThreadActivity.WaitTargetOf(Blocking.Sleep, waitsForTask: false, [sleep, sleep, App("Shop.Stock", "Pause")], callerIndex: 2, inNativeCode: true));
    }

    [Fact]
    public void An_idle_worker_that_waits_in_the_runtime_s_own_way_is_not_blocked() =>
        Assert.Equal(
            (Blocking.None, false, -1),
            ThreadActivity.Classify([Transition, Core("System.Threading.WaitSubsystem", "Wait"), Core("System.Threading.PortableThreadPool+WorkerThread", "WorkerThreadStart")]));

    [Theory]
    [InlineData("<WaitOneCore>g____PInvoke|0_0", "WaitOneCore")]
    [InlineData("<Open>b__10_0", "<Open>b__10_0")]
    [InlineData("<>c__DisplayClass1_0", "<>c__DisplayClass1_0")]
    [InlineData("WaitOne", "WaitOne")]
    [InlineData(null, null)]
    public void The_function_for_a_native_call_stands_for_the_method_that_makes_it(string? name, string? method) => Assert.Equal(method, ThreadActivity.CalledMethod(name));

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
    public void A_wait_for_a_task_is_for_the_task_not_for_the_event_inside_it() =>
        Assert.Equal(WaitTarget.Task, TargetOf([Transition, Core("System.Threading.ManualResetEventSlim", "Wait"), Core("System.Threading.Tasks.Task", "SpinThenBlockingWait"), App("Ledger", "Close")]));

    [Fact]
    public void A_wait_on_an_event_is_for_a_signal() =>
        Assert.Equal(WaitTarget.Signal, TargetOf([Transition, Core("System.Threading.WaitHandle", "WaitOneNoCheck"), App("Ledger", "Close")]));

    [Fact]
    public void A_join_is_for_a_thread() =>
        Assert.Equal(WaitTarget.Thread, TargetOf([Transition, Core("System.Threading.Thread", "Join"), App("Ledger", "Close")]));

    [Fact]
    public void A_program_that_sleeps_waits_for_nothing() =>
        Assert.Equal(WaitTarget.None, TargetOf([Transition, Core("System.Threading.Thread", "SleepInternal"), Core("System.Threading.Thread", "Sleep"), App("Ledger", "Close")]));

    // On .NET 11 outside Windows the runtime sleeps in managed code, which ends in a call into its own native library.
    [Fact]
    public void A_program_that_sleeps_waits_for_nothing_whatever_the_runtime_calls_to_sleep() =>
        Assert.Equal(
            WaitTarget.None,
            TargetOf([Core("Interop+Sys", "LowLevelMonitor_TimedWait"), Core("System.Threading.WaitSubsystem+ThreadWaitInfo", "Sleep"), Core("System.Threading.Thread", "Sleep"), App("Ledger", "Close")]));

    [Fact]
    public void Library_code_that_sleeps_between_two_looks_waits_for_a_signal() =>
        Assert.Equal(
            WaitTarget.Signal,
            TargetOf([Transition, Core("System.Threading.Thread", "Sleep"), Core("System.Threading.SpinWait", "SpinOnceCore"), Core("System.Threading.CancellationTokenSource+Registrations", "WaitForCallbackToComplete"), App("Ledger", "Close")]));

    [Fact]
    public void Only_a_thread_with_no_blocking_call_is_in_native_code_or_runs()
    {
        Assert.Equal(WaitTarget.NativeCode, TargetOf([Transition, App("Ledger", "Close")], inNativeCode: true));
        Assert.Equal(WaitTarget.None, TargetOf([App("Ledger", "Close")]));
        Assert.Equal(WaitTarget.None, TargetOf([Core("System.String", "Concat")]));
    }

    private static WaitTarget TargetOf(FrameDescription[] frames, bool inNativeCode = false)
    {
        var (blocking, waitsForTask, caller) = ThreadActivity.Classify(frames);
        return ThreadActivity.WaitTargetOf(blocking, waitsForTask, frames, caller, inNativeCode);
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

    [Fact]
    public void Thread_sleep_on_net11_sleeps_although_it_waits_inside()
    {
        var result = ThreadActivity.Classify(
        [
            Transition,
            Transition,
            Core("System.Threading.WaitSubsystem+ThreadWaitInfo", "Wait"),
            Core("System.Threading.WaitSubsystem+ThreadWaitInfo", "Sleep"),
            Core("System.Threading.Thread", "Sleep"),
            App("Dispatch.CarrierBookings", "AwaitConfirmation"),
            Core("System.Threading.ThreadPoolWorkQueue", "Dispatch"),
        ]);

        Assert.Equal((Blocking.Sleep, false, 5), result);
    }

    [Fact]
    public void A_socket_read_on_linux_is_io_and_its_caller_is_the_program_frame_above_the_framework()
    {
        // As a .NET 10 or 11 dump on Linux shows a NetworkStream.Read of a socket in blocking mode.
        var result = ThreadActivity.Classify(
        [
            Transition,
            Transition,
            Framework("Interop+Sys", "ReceiveMessage"),
            Framework("System.Net.Sockets.SocketPal", "SysReceive"),
            Framework("System.Net.Sockets.SocketPal", "TryCompleteReceiveFrom"),
            Framework("System.Net.Sockets.SocketAsyncContext", "ReceiveFrom"),
            Framework("System.Net.Sockets.Socket", "Receive"),
            Framework("System.Net.Sockets.Socket", "Receive"),
            Framework("System.Net.Sockets.NetworkStream", "Read"),
            App("Dispatch.StockReservations", "Reserve"),
            Core("System.Threading.ThreadPoolWorkQueue", "Dispatch"),
        ]);

        Assert.Equal((Blocking.Io, false, 9), result);
    }

    [Fact]
    public void An_anonymous_pipe_read_on_linux_reads_through_a_socket()
    {
        // PipeStream.Read is inlined into its caller, so ReadCore is the outermost frame of the framework.
        var result = ThreadActivity.Classify(
        [
            Transition,
            Transition,
            Framework("Interop+Sys", "Read"),
            Framework("System.Net.Sockets.SocketPal", "TryCompleteReceiveFrom"),
            Framework("System.Net.Sockets.SocketAsyncContext", "ReceiveFrom"),
            Framework("System.Net.Sockets.Socket", "Receive"),
            Framework("System.Net.Sockets.Socket", "Receive"),
            Framework("System.IO.Pipes.PipeStream", "ReadCore"),
            App("Dispatch.ScannerFeed", "ReadScan"),
            Core("System.Threading.ThreadPoolWorkQueue", "Dispatch"),
        ]);

        Assert.Equal((Blocking.Io, false, 8), result);
    }

    [Theory]
    [InlineData("System.Net.Sockets.Socket", "Receive", false)]
    [InlineData("System.Net.Sockets.Socket", "ReceiveFrom", false)]
    [InlineData("System.Net.Sockets.Socket", "Send", false)]
    [InlineData("System.Net.Sockets.Socket", "Accept", false)]
    [InlineData("System.Net.Sockets.Socket", "Connect", false)]
    [InlineData("System.Net.Sockets.Socket", "Poll", false)]
    [InlineData("System.Net.Sockets.Socket", "Select", false)]
    [InlineData("System.Net.Sockets.NetworkStream", "Read", false)]
    [InlineData("System.Net.Sockets.NetworkStream", "Write", false)]
    [InlineData("System.Net.Security.SslStream", "Read", false)]
    [InlineData("System.Net.Dns", "GetHostEntry", false)]
    [InlineData("System.IO.FileStream", "Read", true)]
    [InlineData("System.IO.FileStream", "Write", true)]
    [InlineData("System.IO.RandomAccess", "ReadAtOffset", true)]
    [InlineData("System.IO.RandomAccess", "Write", true)]
    [InlineData("System.IO.Pipes.PipeStream", "Read", false)]
    [InlineData("System.IO.Pipes.NamedPipeServerStream", "WaitForConnection", false)]
    [InlineData("System.Console", "ReadLine", false)]
    [InlineData("System.ConsolePal+UnixConsoleStream", "Read", false)]
    [InlineData("System.ConsolePal+WindowsConsoleStream", "Write", false)]
    [InlineData("System.Net.Http.HttpClient", "Send", false)]
    [InlineData("System.Net.HttpWebRequest", "GetResponse", false)]
    [InlineData("Microsoft.Data.SqlClient.TdsParserStateObject", "ReadSniSyncOverAsync", false)]
    [InlineData("System.Data.SqlClient.TdsParserStateObject", "ReadSniSyncOverAsync", false)]
    public void Each_synchronous_io_api_is_io_whatever_assembly_holds_it(string type, string method, bool inCoreLibrary)
    {
        // The operating system call, through the Interop class of the assembly that makes it.
        var result = ThreadActivity.Classify(
        [
            Transition,
            new("Interop+Sys", "Read", inCoreLibrary),
            new(type, method, inCoreLibrary),
            App("App.Worker", "Run"),
            Core("System.Threading.ThreadPoolWorkQueue", "Dispatch"),
        ]);

        Assert.Equal((Blocking.Io, false, 3), result);
    }

    [Fact]
    public void Console_read_line_reads_through_core_library_frames_between_framework_frames()
    {
        var result = ThreadActivity.Classify(
        [
            Transition,
            Framework("Interop+Sys", "Read"),
            Framework("System.ConsolePal", "Read"),
            Framework("System.ConsolePal+UnixConsoleStream", "Read"),
            Core("System.IO.StreamReader", "ReadBuffer"),
            Core("System.IO.StreamReader", "ReadLine"),
            Core("System.IO.SyncTextReader", "ReadLine"),
            Framework("System.Console", "ReadLine"),
            App("Kiosk.Prompt", "AskForBadge"),
        ]);

        Assert.Equal((Blocking.Io, false, 8), result);
    }

    [Fact]
    public void A_synchronous_http_request_reading_its_response_is_io_of_the_method_that_sent_it()
    {
        var result = ThreadActivity.Classify(
        [
            Transition,
            Framework("Interop+Sys", "ReceiveMessage"),
            Framework("System.Net.Sockets.Socket", "Receive"),
            Framework("System.Net.Sockets.NetworkStream", "Read"),
            Framework("System.Net.Http.HttpConnection+<FillAsync>d__1", "MoveNext"),
            Core("System.Runtime.CompilerServices.AsyncMethodBuilderCore", "Start"),
            Framework("System.Net.Http.HttpConnection", "FillAsync"),
            Framework("System.Net.Http.HttpConnection+<SendAsync>d__57", "MoveNext"),
            Core("System.Runtime.CompilerServices.AsyncMethodBuilderCore", "Start"),
            Framework("System.Net.Http.SocketsHttpHandler", "Send"),
            Framework("System.Net.Http.HttpMessageInvoker", "Send"),
            Framework("System.Net.Http.HttpClient", "Send"),
            App("Rates.RatesClient", "GetRates"),
        ]);

        Assert.Equal((Blocking.Io, false, 12), result);
    }

    [Fact]
    public void A_wait_inside_an_io_call_keeps_its_kind_and_the_caller_is_still_the_program()
    {
        // A synchronous request that waits for a free connection waits on a task inside HttpClient.Send.
        var result = ThreadActivity.Classify(
        [
            Transition,
            Core("System.Threading.Monitor", "Wait"),
            Core("System.Threading.ManualResetEventSlim", "Wait"),
            Core("System.Threading.Tasks.Task", "SpinThenBlockingWait"),
            Core("System.Threading.Tasks.Task", "InternalWaitCore"),
            Core("System.Runtime.CompilerServices.TaskAwaiter", "GetResult"),
            Framework("System.Net.Http.HttpConnectionWaiter", "WaitWithCancellation"),
            Framework("System.Net.Http.HttpConnectionPool", "SendWithVersionDetectionAndRetryAsync"),
            Framework("System.Net.Http.SocketsHttpHandler", "Send"),
            Framework("System.Net.Http.HttpClient", "Send"),
            App("Rates.RatesClient", "GetRates"),
        ]);

        Assert.Equal((Blocking.Wait, true, 10), result);
    }

    [Fact]
    public void A_socket_in_non_blocking_mode_waits_for_an_event_inside_its_read()
    {
        var result = ThreadActivity.Classify(
        [
            Transition,
            Core("System.Threading.ManualResetEventSlim", "Wait"),
            Framework("System.Net.Sockets.SocketAsyncContext+SyncOperation", "Wait"),
            Framework("System.Net.Sockets.SocketAsyncContext", "ReceiveFrom"),
            Framework("System.Net.Sockets.Socket", "Receive"),
            App("Telemetry.Collector", "ReadSample"),
        ]);

        Assert.Equal((Blocking.Wait, false, 5), result);
    }

    [Fact]
    public void A_sqlclient_read_through_native_sni_is_io_of_the_method_that_reads_the_rows()
    {
        var result = ThreadActivity.Classify(
        [
            Transition,
            Framework("Microsoft.Data.SqlClient.SNINativeMethodWrapper", "SNIReadSyncOverAsync"),
            Framework("Microsoft.Data.SqlClient.TdsParserStateObjectNative", "ReadSyncOverAsync"),
            Framework("Microsoft.Data.SqlClient.TdsParserStateObject", "ReadSniSyncOverAsync"),
            Framework("Microsoft.Data.SqlClient.TdsParserStateObject", "TryReadNetworkPacket"),
            Framework("Microsoft.Data.SqlClient.TdsParserStateObject", "TryPrepareBuffer"),
            Framework("Microsoft.Data.SqlClient.SqlDataReader", "TryReadInternal"),
            Framework("Microsoft.Data.SqlClient.SqlDataReader", "Read"),
            App("Orders.OrderRepository", "LoadOpenOrders"),
        ]);

        Assert.Equal((Blocking.Io, false, 8), result);
    }

    [Fact]
    public void A_framework_call_into_the_operating_system_that_is_not_io_keeps_its_frame_as_the_caller()
    {
        var result = ThreadActivity.Classify(
        [
            Transition,
            Framework("Interop+Sys", "WaitPidExitedNoHang"),
            Framework("System.Diagnostics.Process", "WaitForExitCore"),
            App("Build.Runner", "Compile"),
        ]);

        Assert.Equal((Blocking.None, false, 1), result);
    }

    [Fact]
    public void A_program_frame_inside_an_io_call_is_its_caller()
    {
        var result = ThreadActivity.Classify(
        [
            Transition,
            Framework("Interop+Sys", "ReceiveMessage"),
            Framework("System.Net.Sockets.Socket", "Receive"),
            Framework("System.Net.Sockets.NetworkStream", "Read"),
            App("Imports.ThrottledStream", "Read"),
            Core("System.IO.StreamReader", "ReadLine"),
            App("Imports.Importer", "Run"),
        ]);

        Assert.Equal((Blocking.Io, false, 4), result);
    }

    [Fact]
    public void A_program_callback_that_an_io_call_runs_is_running_code()
    {
        var result = ThreadActivity.Classify(
        [
            App("Shop.CertificatePolicy", "Validate"),
            Framework("System.Net.Security.SslStream", "AuthenticateAsClient"),
            App("Shop.PaymentLink", "Open"),
        ]);

        Assert.Equal((Blocking.None, false, 0), result);
    }

    [Fact]
    public void An_io_call_without_a_program_frame_above_it_has_no_caller()
    {
        var result = ThreadActivity.Classify(
        [
            Transition,
            Framework("Interop+Sys", "Read"),
            Framework("System.Console", "ReadLine"),
            Core("System.Threading.Tasks.Task", "InnerInvoke"),
            Core("System.Threading.ThreadPoolWorkQueue", "Dispatch"),
        ]);

        Assert.Equal((Blocking.Io, false, -1), result);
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

    [Fact]
    public void A_task_run_synchronously_on_another_thread_is_waited_for_until_it_completes()
    {
        FrameDescription[] frames =
        [
            Transition,
            Core("System.Threading.ManualResetEventSlim", "Wait"),
            Core("System.Threading.Tasks.Task", "SpinThenBlockingWait"),
            Core("System.Threading.Tasks.Task", "InternalRunSynchronously"),
            Core("System.Threading.Tasks.Task", "RunSynchronously"),
            App("Orders.Screen", "RefreshTotal"),
        ];

        Assert.True(ThreadActivity.WaitsUntilCompletion(frames, callerIndex: 5));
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

    // A frame of a library of the framework outside the core library, such as System.Net.Sockets.
    private static FrameDescription Framework(string type, string method) => new(type, method, InCoreLibrary: false);
}
