// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Text;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// How a thread is blocked, judged from the core library frames at the top of its stack and the synchronous I/O call
/// they belong to.
/// </summary>
internal enum Blocking
{
    /// <summary>Not blocked in a call the classifier knows: running, idle inside the runtime, or in native code.</summary>
    None,

    /// <summary>Sleeping for a fixed time.</summary>
    Sleep,

    /// <summary>Acquiring a monitor or a <c>System.Threading.Lock</c>.</summary>
    Lock,

    /// <summary>Waiting for a signal: an event, a semaphore, a wait handle or <c>Monitor.Wait</c>.</summary>
    Wait,

    /// <summary>Waiting for another thread to end.</summary>
    Join,

    /// <summary>
    /// In a synchronous I/O call, such as <c>Socket.Receive</c>, <c>FileStream.Read</c> or <c>HttpClient.Send</c>, that
    /// does not wait for a lock or a signal of its own: in the operating system's read, write, accept, connect or poll,
    /// which ends when a device or a peer answers.
    /// </summary>
    Io,
}

/// <summary>What must happen before a waiting thread goes on.</summary>
internal enum WaitTarget
{
    /// <summary>Nothing that other code does: the thread runs, or sleeps for a time of its own choice.</summary>
    None,

    /// <summary>Another thread releases a lock.</summary>
    Lock,

    /// <summary>A task completes.</summary>
    Task,

    /// <summary>Other code gives a signal, or changes what .NET's own code checks between short sleeps.</summary>
    Signal,

    /// <summary>Another thread ends.</summary>
    Thread,

    /// <summary>A device or a peer answers a synchronous I/O call.</summary>
    Io,

    /// <summary>A call into native code returns; the dump's managed stack does not show what that code does.</summary>
    NativeCode,
}

/// <summary>What one thread is doing, read from the innermost frames of its stack.</summary>
/// <param name="Thread">The thread.</param>
/// <param name="Blocking">How the blocking call at the top of the stack blocks.</param>
/// <param name="WaitsForTask">Whether the blocking call waits synchronously for a task, such as <c>Task.Result</c>.</param>
/// <param name="WaitsUntilTaskCompletes">
/// Whether that wait has no timeout and no cancellation token, so only the task's completion ends it.
/// </param>
/// <param name="IsThreadPoolThread">
/// Whether the thread is a thread-pool worker or I/O completion thread. The pool's gate, wait and I/O poller threads
/// carry the worker flag too, but never run work items, so they are not counted.
/// </param>
/// <param name="Frames">The innermost frames, innermost first.</param>
/// <param name="CallerIndex">
/// Index in <paramref name="Frames"/> of the first frame outside the core library above the blocking call, which is
/// the code that called it; -1 when the stack holds only core library frames, as on an idle thread-pool thread. The
/// frames of a synchronous I/O call outside the core library, such as <c>Socket.Receive</c>, are part of the blocking
/// call, so its caller is the first frame of the program above them.
/// </param>
internal sealed record ThreadActivity(
    ClrThread Thread,
    Blocking Blocking,
    bool WaitsForTask,
    bool WaitsUntilTaskCompletes,
    bool IsThreadPoolThread,
    IReadOnlyList<ClrStackFrame> Frames,
    int CallerIndex)
{
    /// <summary>Most frames kept per thread for classification; the blocking call and its caller are near the top.</summary>
    public const int MaxClassifiedFrames = 128;

    // A blocking call and its caller take a few kilobytes of stack; more than this is not a stack worth scanning.
    private const ulong MaxCallStackBytes = 64 << 10;

    /// <summary>Whether a damaged dump lacks frames of the thread, or the methods of some.</summary>
    public bool LacksFrames { get; init; }

    /// <summary>Whether the thread is blocked, other than sleeping or in I/O.</summary>
    public bool IsBlocked => Blocking is Blocking.Lock or Blocking.Wait or Blocking.Join || WaitsForTask;

    /// <summary>Whether the thread waits in a call instead of running code: blocked, sleeping or in synchronous I/O.</summary>
    public bool IsWaiting => IsBlocked || Blocking is Blocking.Sleep or Blocking.Io;

    /// <summary>
    /// Whether the thread may run managed code, or native code that managed code called, that its stack does not show. A
    /// thread that waits lets the garbage collector run; one in cooperative mode does not, since it works with references. The
    /// runtime's walk misses its code when it stopped in native code that was called without a frame of the runtime, and
    /// <see cref="Native.ManagedCallers"/> finds it on x64 Windows and Linux only. The runtime's own threads are in that mode at
    /// times too, as the one that compiles methods again is (see <see cref="Rules.RuleSupport.RunsUnseenCode"/>). Not told of a
    /// thread whose stack a damaged dump lost.
    /// </summary>
    public bool MayRunUnseenCode => Thread.GCMode == GCMode.Cooperative && !Frames.Any(static f => f.Method is not null) && !ThreadWalk.IsLost(Thread);

    /// <summary>What must happen before the thread goes on.</summary>
    public WaitTarget WaitsFor { get; private init; }

    /// <summary>The method that made the blocking call; null when no frame outside the core library is on the stack.</summary>
    public ClrMethod? Caller => CallerIndex < 0 ? null : Frames[CallerIndex].Method;

    /// <summary>
    /// The name of <see cref="Caller"/>. When that is a method of .NET that runs a delegate of the program, and the compiler
    /// put the delegate's method into it, as it does with the body of a hot parallel loop, the name of that method: the
    /// object of .NET's method has the delegate.
    /// </summary>
    public string? CallerName()
    {
        if (Caller is not { } caller)
        {
            return null;
        }

        string name = ClrMapping.MethodName(caller);
        if (ClrTasks.IsProgramMethod(name) || !ClrClosures.IsClosure(caller.Type))
        {
            return name;
        }

        string[] bodies =
        [
            .. Roots().Where(r => r.Index == CallerIndex).Select(static r => r.Object).Where(static o => ClrClosures.HoldsVariables(o.Type!)).DistinctBy(static o => o.Address)
                .SelectMany(static o => o.Type!.Fields.Where(static f => f.IsObjectReference).Select(f => f.ReadObject(o.Address, interior: false)))
                .Where(static d => d is { IsValid: true, Type: { } type } && ClrDelegates.IsDelegate(type))
                .Select(static d => ClrDelegates.Method(d)).OfType<ClrMethod>().Select(ClrMapping.MethodName).Where(ClrTasks.IsProgramMethod).Distinct(StringComparer.Ordinal),
        ];
        return bodies is [var body] ? body : name;
    }

    /// <summary>The objects that the frames of the thread refer to, each with the index of its frame.</summary>
    public IEnumerable<(ClrObject Object, int Index)> Roots()
    {
        Dictionary<ulong, int> frames = [];
        for (int i = 0; i < Frames.Count; i++)
        {
            frames.TryAdd(Frames[i].StackPointer, i);
        }

        foreach (ClrStackRoot root in ThreadWalk.Roots(Thread))
        {
            if (root.StackFrame is { } frame && frames.TryGetValue(frame.StackPointer, out int index) && root.Object is { IsValid: true } obj)
            {
                yield return (obj, index);
            }
        }
    }

    /// <summary>Whether the frames of the blocking call refer to an object that cannot be read, as where a damaged dump lost it.</summary>
    public bool RefersToLost()
    {
        HashSet<ulong> blocking = [.. Frames.Take(CallerIndex < 0 ? Frames.Count : CallerIndex).Select(static f => f.StackPointer)];
        return ThreadWalk.Roots(Thread).Any(r => r is { IsInterior: false, StackFrame: { } frame, Object: { Address: not 0 and var address, Type: null } } &&
            blocking.Contains(frame.StackPointer) && Thread.Runtime.Heap.GetSegmentByAddress(address) is not null);
    }

    /// <summary>The object of a type that one of its methods runs on in the blocking call, when the frames still refer to it.</summary>
    /// <param name="type">The name of the type.</param>
    public ClrObject? CalledObject(string type)
    {
        if (!Frames.Take(CallerIndex).Any(f => f.Method?.Type.Name == type))
        {
            return null;
        }

        foreach ((ClrObject obj, int at) in Roots())
        {
            // The frames a method called can hold the reference for it.
            if (at <= CallerIndex && obj.Type?.Name == type)
            {
                return obj;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether the thread sleeps for good: it is blocked in <c>Thread.Sleep</c>, and each call to <c>Thread.Sleep</c> in
    /// the IL of its caller passes <c>Timeout.Infinite</c> or <c>Timeout.InfiniteTimeSpan</c>, so only
    /// <c>Thread.Interrupt</c> can wake it. The IL and the names it uses are read from the dump, or, as a heap dump lacks
    /// module images, from the same build of the module's file. Null when the thread is not in <c>Thread.Sleep</c> or
    /// no frame outside the core library made the call.
    /// </summary>
    public SleepCheck? CheckSleep(DumpSession session)
    {
        if (Blocking != Blocking.Sleep || Caller is not { } caller)
        {
            return null;
        }

        return MethodBodyReader.Read(session, caller).IL is { MetadataSource: not null } il
            ? new SleepCheck(Thread.ManagedThreadId, caller, SleepsOnlyForever(il.Instructions), MethodBodyReader.ReadOutsideTheDump(il))
            : new SleepCheck(Thread.ManagedThreadId, caller, ForGood: null, FileSource: null);
    }

    /// <summary>Whether <paramref name="il"/> calls <c>Thread.Sleep</c>, each time with an infinite timeout.</summary>
    internal static bool SleepsOnlyForever(IReadOnlyList<ILInstruction> il)
    {
        const string Sleep = "System.Threading.Thread::Sleep(";
        int sleeps = 0;
        for (int i = 0; i < il.Count; i++)
        {
            if (il[i] is not { OpCode: "call", Operand: { } target } || target.IndexOf(Sleep, StringComparison.Ordinal) is not (var at and >= 0)
                || at > 0 && target[at - 1] is not (']' or ' '))
            {
                continue;
            }

            if (i == 0 || !PassesInfiniteTimeout(il[i - 1]))
            {
                return false;
            }

            sleeps++;
        }

        return sleeps > 0;
    }

    private static bool PassesInfiniteTimeout(ILInstruction argument) => argument switch
    {
        { OpCode: "ldc.i4.m1" } or { OpCode: "ldc.i4.s" or "ldc.i4", Operand: "-1" } => true,
        { OpCode: "ldsfld", Operand: { } field } => field.EndsWith("System.Threading.Timeout::InfiniteTimeSpan", StringComparison.Ordinal),
        _ => false,
    };

    /// <summary>
    /// The stack memory from the blocking call to the end of the calling frame, [<paramref name="start"/>,
    /// <paramref name="end"/>): the stack grows down, so the calling frame ends where the frame that called it starts.
    /// False when the frames do not show both ends or the range is longer than <see cref="MaxCallStackBytes"/>.
    /// </summary>
    private bool TryGetCallStack(out ulong start, out ulong end)
    {
        start = ulong.MaxValue;
        end = 0;
        if (CallerIndex < 0 || CallerIndex + 1 >= Frames.Count)
        {
            return false;
        }

        for (int i = 0; i <= CallerIndex; i++)
        {
            if (Frames[i].StackPointer is var sp and not 0)
            {
                start = Math.Min(start, sp);
            }
        }

        end = Frames[CallerIndex + 1].StackPointer;
        return end > start && end - start <= MaxCallStackBytes;
    }

    /// <summary>
    /// Reads the stack memory of <see cref="TryGetCallStack"/> and passes it to <paramref name="read"/> with the
    /// address it starts at; default when that range is unknown.
    /// </summary>
    public T? ReadCallStack<T>(IDataReader memory, Func<ReadOnlySpan<byte>, ulong, T?> read)
    {
        if (!TryGetCallStack(out ulong start, out ulong end))
        {
            return default;
        }

        int length = (int)(end - start);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            return read(buffer.AsSpan(0, memory.Read(start, buffer.AsSpan(0, length))), start);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>The pointer-sized little-endian value at the start of <paramref name="stack"/>.</summary>
    public static ulong Word(ReadOnlySpan<byte> stack, int pointerSize) =>
        pointerSize == sizeof(ulong) ? BinaryPrimitives.ReadUInt64LittleEndian(stack) : BinaryPrimitives.ReadUInt32LittleEndian(stack);

    /// <summary>Classifies a thread from its innermost frames.</summary>
    public static ThreadActivity Create(ClrThread thread, IReadOnlyList<ClrStackFrame> frames)
    {
        FrameDescription[] described = [.. frames.Select(Describe)];
        var (blocking, waitsForTask, callerIndex) = Classify(described);
        bool isThreadPoolThread = (thread.State & (ClrThreadState.TS_TPWorkerThread | ClrThreadState.TS_CompletionPortThread)) != 0 && !IsThreadPoolHelper(described);
        bool untilCompletes = waitsForTask && WaitsUntilCompletion(described, callerIndex);
        return new ThreadActivity(thread, blocking, waitsForTask, untilCompletes, isThreadPoolThread, frames, callerIndex)
        {
            WaitsFor = WaitTargetOf(blocking, waitsForTask, described, callerIndex, inNativeCode: frames is [{ FrameName: "InlinedCallFrame" }, ..]),
        };
    }

    /// <summary>
    /// What a thread that <see cref="Classify"/> has classified waits for. <paramref name="inNativeCode"/> tells whether its
    /// stack starts with the frame that the runtime puts there while native code runs, which every blocking call has too.
    /// </summary>
    internal static WaitTarget WaitTargetOf(Blocking blocking, bool waitsForTask, ReadOnlySpan<FrameDescription> frames, int callerIndex, bool inNativeCode)
    {
        return (blocking, waitsForTask) switch
        {
            (_, true) => WaitTarget.Task,
            (Blocking.Lock, _) => WaitTarget.Lock,
            (Blocking.Wait, _) => WaitTarget.Signal,
            (Blocking.Join, _) => WaitTarget.Thread,
            (Blocking.Io, _) => WaitTarget.Io,
            (Blocking.Sleep, _) => SleepsBetweenLooks(frames[..Math.Max(callerIndex, 0)]) ? WaitTarget.Signal : WaitTarget.None,
            _ => inNativeCode ? WaitTarget.NativeCode : WaitTarget.None,
        };

        // SpinWait sleeps between two looks at what it waits for, such as a cancellation callback that still runs, or a
        // reader-writer lock: the core library's code calls Thread.Sleep then, not the program's. The frames inside
        // Thread.Sleep are the runtime's own way of sleeping, which is managed code on .NET 11 outside Windows.
        static bool SleepsBetweenLooks(ReadOnlySpan<FrameDescription> blockingCall)
        {
            for (int i = blockingCall.Length - 1; i >= 0; i--)
            {
                if (blockingCall[i].Type is { } type)
                {
                    return type is not ("System.Threading.Thread" or Kernel32) && !type.StartsWith("System.Threading.WaitSubsystem", StringComparison.Ordinal);
                }
            }

            return false;
        }
    }

    /// <summary>Whether a stack belongs to one of the threads the pool runs for itself, which only run core library code.</summary>
    internal static bool IsThreadPoolHelper(ReadOnlySpan<FrameDescription> frames)
    {
        foreach (FrameDescription frame in frames)
        {
            if (frame.Type is { } type && ThreadTable.RoleOfFrame(type, frame.Method) is { } role && ThreadTable.IsPoolHelper(role))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Classifies a stack, innermost frame first. The frames of the core library at the top are the blocking call, and
    /// the outermost of them that blocks says how, because it is the API the caller used: <c>Monitor.Enter</c> waits
    /// on a wait handle inside, and <c>Task.Wait</c> on an event. A task frame counts only above a frame that blocks,
    /// because a faulted task rethrows through the same frames without waiting. Frames without a method, such as
    /// runtime transition frames, are skipped. The innermost synchronization context's <c>Wait</c>, which the runtime
    /// calls inside the wait when the context asks for it, as WPF's does on .NET Framework, is skipped with the frames
    /// above it, which are the context's own way of waiting. A synchronous I/O call, such as <c>Socket.Receive</c>,
    /// adds .NET's frames to the blocking call (see <see cref="EndOfIoCall"/>), and is <see cref="Blocking.Io"/>
    /// unless the frames inside it block in one of the other ways, as a socket in non-blocking mode waits for an event.
    /// </summary>
    internal static (Blocking Blocking, bool WaitsForTask, int CallerIndex) Classify(ReadOnlySpan<FrameDescription> frames)
    {
        var blocking = Blocking.None;
        bool waitsForTask = false;
        bool waitsInSubsystem = false;
        int start = 0;
        for (int i = 0; i < frames.Length; i++)
        {
            if (frames[i].WaitsForContext)
            {
                // An override that calls a base class's override leaves both on the stack.
                start = i + 1;
                while (start < frames.Length && frames[start].WaitsForContext)
                {
                    start++;
                }

                break;
            }
        }

        int ioEnd = EndOfIoCall(frames, start);
        for (int i = start; i < frames.Length; i++)
        {
            FrameDescription frame = frames[i];
            if (frame.Type is null || (i < ioEnd && !frame.InCoreLibrary))
            {
                continue;
            }

            if (!frame.InCoreLibrary)
            {
                // The compiler inlined the call that waits into the program's method.
                blocking = blocking == Blocking.None && waitsInSubsystem ? Blocking.Wait : blocking;
                return (InIo(blocking, ioEnd), waitsForTask && blocking != Blocking.None, i);
            }

            // From .NET 11 on, all waits end there, whatever the compiler inlined above it: the first two outside Windows.
            waitsInSubsystem |= frame is { Type: "System.Threading.WaitSubsystem", Method: "Wait" }
                or { Type: "Interop+Sys", Method: "LowLevelMonitor_Wait" or "LowLevelMonitor_TimedWait" }
                or { Type: Kernel32, Method: "WaitForMultipleObjectsEx" or "SignalObjectAndWait" };
            if (IsTaskWait(frame.Type, frame.Method))
            {
                waitsForTask = true;
            }
            else if (BlockingOf(frame.Type, frame.Method) is var kind and not Blocking.None)
            {
                blocking = kind;
            }
        }

        blocking = blocking == Blocking.None && waitsInSubsystem && waitsForTask ? Blocking.Wait : blocking;
        return (InIo(blocking, ioEnd), waitsForTask && blocking != Blocking.None, -1);
    }

    private static Blocking InIo(Blocking blocking, int ioEnd) => blocking == Blocking.None && ioEnd >= 0 ? Blocking.Io : blocking;

    /// <summary>
    /// Where a synchronous I/O call at the top of the stack ends: the index of the first frame above it that is neither
    /// the core library's nor .NET's, which is the program's frame that made the call; the length of
    /// <paramref name="frames"/> when no such frame follows, and -1 when the stack does not start with an I/O call. The
    /// call is every frame from <paramref name="start"/> on, up to the program's frame, when one of them is an I/O call
    /// the classifier knows: .NET's frames inside it, such as <c>Interop+Sys.Receive</c> and
    /// <c>SocketPal.Receive</c>, and around it, such as <c>NetworkStream.Read</c> around <c>Socket.Receive</c>.
    /// </summary>
    internal static int EndOfIoCall(ReadOnlySpan<FrameDescription> frames, int start)
    {
        bool io = false;
        for (int i = start; i < frames.Length; i++)
        {
            if (frames[i] is not { Type: { } type } frame)
            {
                continue;
            }

            io |= IoCalls.TryGetValue(type, out var methods) && methods.Contains(frame.Method);
            if (!frame.InCoreLibrary && !IsFramework(type))
            {
                return io ? i : -1;
            }
        }

        return io ? frames.Length : -1;
    }

    /// <summary>
    /// Whether a type outside the core library is .NET's own, by its name: in a namespace that is not the program's (see
    /// <see cref="ClrTasks.IsProgramMethod"/>), or one of the <c>Interop</c> classes through which each library of .NET
    /// calls the operating system.
    /// </summary>
    private static bool IsFramework(string type) =>
        !ClrTasks.IsProgramMethod(type) || type == "Interop" || type.StartsWith("Interop+", StringComparison.Ordinal);

    /// <summary>
    /// Whether the outermost task wait above <paramref name="callerIndex"/>, the API the caller used, has no timeout and
    /// no cancellation token: <c>Task.Result</c>, an awaiter's <c>GetResult</c>, <c>Task.Wait()</c>,
    /// <c>Task.RunSynchronously()</c> or <c>Task.WaitAll(tasks)</c>. The JIT can inline <c>Task.Wait()</c> into its caller, which leaves
    /// <c>Wait(Int32, CancellationToken)</c> on the stack, so that one counts as a wait that can time out.
    /// </summary>
    internal static bool WaitsUntilCompletion(ReadOnlySpan<FrameDescription> frames, int callerIndex)
    {
        for (int i = callerIndex - 1; i >= 0; i--)
        {
            // Task.RunSynchronously waits for the task when its scheduler runs it on another thread.
            if (frames[i] is { Type: "System.Threading.Tasks.Task", Method: "RunSynchronously" or "InternalRunSynchronously", InCoreLibrary: true })
            {
                return true;
            }

            if (frames[i] is { Type: { } type, InCoreLibrary: true } frame && IsTaskWait(type, frame.Method))
            {
                return (type, frame.Method) switch
                {
                    ("System.Threading.Tasks.Task", "get_Result" or "GetResultCore") => true,
                    ("System.Threading.Tasks.Task", "Wait" or "WaitAll") => frame.WithoutTimeout,
                    ("System.Threading.Tasks.Task", _) => false,
                    _ => true,
                };
            }
        }

        return false;
    }

    private static FrameDescription Describe(ClrStackFrame frame) =>
        frame.Method is { } method
            ? new FrameDescription(
                StripGenericArguments(ClrMapping.DeclaringType(method) ?? "?"),
                CalledMethod(method.Name) ?? "?",
                ClrMapping.IsCoreLibrary(method),
                WaitsForContext: method.Name == "Wait" && ClrMapping.DerivesFrom(method.Type, "System.Threading.SynchronizationContext"),
                WithoutTimeout: method.Name is "Wait" or "WaitAll" && TakesNoTimeout(method.Signature))
            : new FrameDescription(Type: null, Method: "", InCoreLibrary: false);

    /// <summary>
    /// The method that a frame stands for. The compiler of C# puts a call into native code in a function inside the method
    /// that makes it, such as <c>&lt;WaitOneCore&gt;g____PInvoke|0_0</c>, and the runtime's frame for the native call names
    /// that one. It can be the only frame of a wait: from .NET 10 on, all of <c>WaitHandle.WaitOne</c> can be compiled into
    /// the method that calls it.
    /// </summary>
    internal static string? CalledMethod(string? name) =>
        name is ['<', ..] && name.IndexOf(">g____PInvoke|", StringComparison.Ordinal) is > 1 and var end ? name[1..end] : name;

    /// <summary>Whether the parameters in a method's signature include no timeout and no cancellation token.</summary>
    internal static bool TakesNoTimeout(string? signature)
    {
        int open = signature?.IndexOf('(', StringComparison.Ordinal) ?? -1;
        if (open < 0)
        {
            return false;
        }

        ReadOnlySpan<char> parameters = signature.AsSpan(open);
        return !parameters.Contains("Int32", StringComparison.Ordinal) && !parameters.Contains("TimeSpan", StringComparison.Ordinal) &&
            !parameters.Contains("CancellationToken", StringComparison.Ordinal);
    }

    // ToBlockingEnumerable is an iterator, into which the compiler can inline the wait of the class made for it. Its name,
    // <ToBlockingEnumerable>d__3<T>, has lost what looks like type arguments.
    private static bool IsTaskWait(string type, string method) => (TaskWaits.TryGetValue(type, out var methods) && methods.Contains(method)) ||
        (method == "MoveNext" && type.StartsWith("System.Threading.Tasks.TaskAsyncEnumerableExtensions+d__", StringComparison.Ordinal));

    private static Blocking BlockingOf(string type, string method) => (type, method) switch
    {
        ("System.Threading.Monitor", "Wait" or "ObjWait") => Blocking.Wait,
        ("System.Threading.Monitor" or "System.Threading.Lock", _) when method.StartsWith("Enter", StringComparison.Ordinal)
            || method.StartsWith("TryEnter", StringComparison.Ordinal) || method.StartsWith("ReliableEnter", StringComparison.Ordinal) => Blocking.Lock,
        ("System.Threading.ObjectHeader", _) when method.StartsWith("AcquireThinLock", StringComparison.Ordinal)
            || method.StartsWith("TryAcquireThinLock", StringComparison.Ordinal) => Blocking.Lock,
        ("System.Threading.Thread", "Sleep" or "SleepInternal") or ("System.Threading.WaitSubsystem+ThreadWaitInfo", "Sleep") or (Kernel32, "SleepEx") => Blocking.Sleep,
        ("System.Threading.Thread", "Join" or "JoinInternal") => Blocking.Join,
        _ when SignalWaits.TryGetValue(type, out var methods) && methods.Contains(method) => Blocking.Wait,
        _ => Blocking.None,
    };

    // The class through which the core library calls Windows.
    private const string Kernel32 = "Interop+Kernel32";

    // Reader-writer locks do not record their readers, so their waits are signal waits here, not lock waits.
    private static readonly FrozenDictionary<string, FrozenSet<string>> SignalWaits = new Dictionary<string, FrozenSet<string>>
    {
        ["System.Threading.Condition"] = FrozenSet.Create("Wait"),
        ["System.Threading.ManualResetEventSlim"] = FrozenSet.Create("Wait"),
        ["System.Threading.SemaphoreSlim"] = FrozenSet.Create("Wait", "WaitUntilCountOrTimeout"),
        ["System.Threading.CountdownEvent"] = FrozenSet.Create("Wait"),
        ["System.Threading.Barrier"] = FrozenSet.Create("SignalAndWait"),
        ["System.Threading.WaitHandle"] = FrozenSet.Create(
            "WaitOne", "WaitAny", "WaitAll", "SignalAndWait", "WaitOneNoCheck", "WaitOneCore", "WaitOneNative",
            "WaitMultiple", "WaitMultipleIgnoringSyncContext", "WaitAnyMultiple"),
        ["System.Threading.ReaderWriterLockSlim"] = FrozenSet.Create(
            "EnterReadLock", "EnterWriteLock", "EnterUpgradeableReadLock", "TryEnterReadLock", "TryEnterWriteLock",
            "TryEnterUpgradeableReadLock", "TryEnterReadLockCore", "TryEnterWriteLockCore", "TryEnterUpgradeableReadLockCore", "WaitOnEvent"),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    // Synchronous calls that wait for a device or a peer, by the API a program calls or one that API calls inside, as
    // Console.ReadLine reads the console's stream. Calls made of them, such as TcpClient.Connect or SqlDataReader.Read,
    // are known by a frame inside them.
    private static readonly FrozenDictionary<string, FrozenSet<string>> IoCalls = new Dictionary<string, FrozenSet<string>>
    {
        ["System.IO.FileStream"] = FrozenSet.Create("Read", "ReadByte", "Write", "WriteByte", "Flush", "CopyTo"),
        ["System.IO.RandomAccess"] = FrozenSet.Create("Read", "Write", "ReadAtOffset", "WriteAtOffset", "ReadScatterAtOffset", "WriteGatherAtOffset"),
        ["System.IO.Pipes.PipeStream"] = FrozenSet.Create("Read", "ReadByte", "ReadCore", "Write", "WriteByte", "WriteCore", "WaitForPipeDrain"),
        ["System.IO.Pipes.NamedPipeServerStream"] = FrozenSet.Create("WaitForConnection"),
        ["System.IO.Pipes.NamedPipeClientStream"] = FrozenSet.Create("Connect"),
        ["System.Net.Sockets.Socket"] = FrozenSet.Create(
            "Receive", "ReceiveFrom", "ReceiveMessageFrom", "Send", "SendTo", "SendFile", "Accept", "Connect", "Disconnect", "Poll", "Select"),
        ["System.Net.Sockets.NetworkStream"] = FrozenSet.Create("Read", "ReadByte", "Write", "WriteByte", "CopyTo"),
        ["System.Net.Security.SslStream"] = FrozenSet.Create("Read", "ReadByte", "Write", "AuthenticateAsClient", "AuthenticateAsServer"),
        ["System.Net.Dns"] = FrozenSet.Create("GetHostEntry", "GetHostAddresses"),
        ["System.Net.Http.HttpClient"] = FrozenSet.Create("Send"),
        ["System.Net.Http.HttpMessageInvoker"] = FrozenSet.Create("Send"),
        ["System.Net.HttpWebRequest"] = FrozenSet.Create("GetResponse", "GetRequestStream"),
        ["System.Console"] = FrozenSet.Create("Read", "ReadKey", "ReadLine"),
        ["System.ConsolePal"] = FrozenSet.Create("Read", "Write", "ReadKey"),
        ["System.ConsolePal+UnixConsoleStream"] = FrozenSet.Create("Read", "Write"),
        ["System.ConsolePal+WindowsConsoleStream"] = FrozenSet.Create("Read", "Write"),
        ["System.IO.StdInReader"] = FrozenSet.Create("Read", "ReadKey", "ReadLine"),
        ["Microsoft.Data.SqlClient.TdsParserStateObject"] = FrozenSet.Create("ReadSniSyncOverAsync"),
        ["System.Data.SqlClient.TdsParserStateObject"] = FrozenSet.Create("ReadSniSyncOverAsync"),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenSet<string> AwaiterMethods = FrozenSet.Create("GetResult", "HandleNonSuccessAndDebuggerNotification", "ValidateEnd");

    private static readonly FrozenDictionary<string, FrozenSet<string>> TaskWaits = new Dictionary<string, FrozenSet<string>>
    {
        ["System.Threading.Tasks.Task"] = FrozenSet.Create(
            "Wait", "WaitAll", "WaitAny", "InternalWait", "InternalWaitCore", "SpinThenBlockingWait", "WaitAllCore",
            "WaitAllBlockingCore", "WaitAnyCore", "GetResultCore", "get_Result"),
        ["System.Threading.Tasks.TaskAsyncEnumerableExtensions+ManualResetEventWithAwaiterSupport"] = FrozenSet.Create("Wait"), // ToBlockingEnumerable
        ["System.Runtime.CompilerServices.TaskAwaiter"] = AwaiterMethods,
        ["System.Runtime.CompilerServices.ConfiguredTaskAwaitable+ConfiguredTaskAwaiter"] = AwaiterMethods,
        ["System.Runtime.CompilerServices.ValueTaskAwaiter"] = AwaiterMethods,
        ["System.Runtime.CompilerServices.ConfiguredValueTaskAwaitable+ConfiguredValueTaskAwaiter"] = AwaiterMethods,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Removes generic arguments, so <c>Task&lt;System.Int32&gt;</c> matches <c>Task</c>.</summary>
    internal static string StripGenericArguments(string typeName)
    {
        if (!typeName.Contains('<', StringComparison.Ordinal))
        {
            return typeName;
        }

        var stripped = new StringBuilder(typeName.Length);
        int depth = 0;
        foreach (char c in typeName)
        {
            if (c == '<')
            {
                depth++;
            }
            else if (c == '>')
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (depth == 0)
            {
                stripped.Append(c);
            }
        }

        return stripped.ToString();
    }
}

/// <summary>A frame as the classifier sees it.</summary>
/// <param name="Type">Full type name without generic arguments; null for a frame without a method.</param>
/// <param name="Method">Method name.</param>
/// <param name="InCoreLibrary">Whether the method is in System.Private.CoreLib or mscorlib.</param>
/// <param name="WaitsForContext">Whether the method is a synchronization context's override of <c>Wait</c>.</param>
/// <param name="WithoutTimeout">Whether the method is <c>Wait</c> or <c>WaitAll</c> and takes no timeout and no cancellation token.</param>
internal readonly record struct FrameDescription(string? Type, string Method, bool InCoreLibrary, bool WaitsForContext = false, bool WithoutTimeout = false);

/// <summary>What the code that made a thread sleep says about how long it sleeps.</summary>
/// <param name="ThreadId">The managed ID of the thread.</param>
/// <param name="Caller">The method that called <c>Thread.Sleep</c>.</param>
/// <param name="ForGood">
/// Whether every call to <c>Thread.Sleep</c> in <paramref name="Caller"/> sleeps for good; null when neither the dump nor
/// a file of the same build of its module has its IL and the names it uses.
/// </param>
/// <param name="FileSource">Where its IL or names were read outside the dump, as the dump lacks them; null when the dump has both.</param>
internal sealed record SleepCheck(int ThreadId, ClrMethod Caller, bool? ForGood, ModuleFileSource? FileSource);
