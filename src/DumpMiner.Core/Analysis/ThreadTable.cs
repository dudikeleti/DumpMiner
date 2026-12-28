// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;

namespace DumpMiner.Analysis;

/// <summary>
/// One thread of a dump, as SOS's <c>clrthreads</c> lists it, with its name and what it is for: a thread the runtime
/// keeps a record of, running or ended, or an operating system thread the dump records that the runtime has no record
/// of, such as one the runtime started for itself in native code.
/// </summary>
public sealed record ThreadDetails
{
    /// <summary>The thread's managed ID; null for an operating system thread the runtime has no record of.</summary>
    public required int? ManagedThreadId { get; init; }

    /// <summary>The operating system's ID of the thread; 0 when it has none, as a thread that ended or never started.</summary>
    public required uint OSThreadId { get; init; }

    /// <summary>
    /// The thread's number among the operating system threads the dump records, from 0, as debuggers number them: the
    /// DBG column of SOS's <c>clrthreads</c>, dotnet-dump's <c>threads</c> and <c>setthread</c>, WinDbg's <c>~</c>. Null
    /// when the dump records no operating system thread for it, as for a thread that ended.
    /// </summary>
    public required int? DebuggerIndex { get; init; }

    /// <summary>Address of the runtime's native thread object (ThreadOBJ in SOS); null for a thread the runtime has no record of.</summary>
    public required string? Address { get; init; }

    /// <summary>
    /// The name the program gave the thread (<c>Thread.Name</c>), as its <c>System.Threading.Thread</c> object holds it;
    /// null when it has none, and for a thread with no such object, as the runtime's own threads that run no managed
    /// code.
    /// </summary>
    public required string? Name { get; init; }

    /// <summary>What the thread is for, as far as the runtime's records, its name and its stack tell; empty when they tell nothing.</summary>
    public required IReadOnlyList<ThreadRole> Roles { get; init; }

    /// <summary>
    /// Whether the thread was running when the dump was written. A thread that ended stays in the runtime's list until its
    /// object is collected, and one that has not started is in it with <c>unstarted</c> among its <see cref="StateFlags"/>.
    /// </summary>
    public required bool IsAlive { get; init; }

    /// <summary>Whether the thread has not started: <c>Start</c> was not called, or the operating system had yet to run it.</summary>
    internal bool IsUnstarted => !IsAlive && StateFlags?.Contains(ThreadStateBit.Unstarted) == true && !StateFlags.Contains(ThreadStateBit.Dead);

    /// <summary>The runtime's state word of the thread, in hexadecimal, as the State column of <c>clrthreads</c> shows it; null for a thread the runtime has no record of.</summary>
    public required string? State { get; init; }

    /// <summary>The bits set in <see cref="State"/>, by the names SOS's <c>threadstate</c> gives them; null for a thread the runtime has no record of.</summary>
    public required IReadOnlyList<ThreadStateBit>? StateFlags { get; init; }

    /// <summary>
    /// Whether the thread runs managed code the garbage collector must wait for (cooperative) or code it can run beside,
    /// such as native code or a wait (preemptive); null for a thread the runtime has no record of.
    /// </summary>
    public required ThreadGcMode? GcMode { get; init; }

    /// <summary>
    /// The runtime's count of locks the thread holds, as the Lock Count column of <c>clrthreads</c> shows it: -1 where the
    /// runtime does not count them, as .NET (Core) does not. Null for a thread the runtime has no record of.
    /// </summary>
    public required int? LockCount { get; init; }

    /// <summary>
    /// The COM apartment the thread is in, as the APT column of <c>clrthreads</c> shows it: read from COM's own data of
    /// the thread, which its TEB points to, not from the runtime's flags, since COM can put a thread in an apartment
    /// the runtime did not ask for. Null for a thread the runtime has no record of.
    /// </summary>
    public required ThreadApartment? Apartment { get; init; }

    /// <summary>Whether it is a background thread, which does not keep the process running; null for a thread the runtime has no record of.</summary>
    public required bool? IsBackground { get; init; }

    /// <summary>The exception the thread is throwing or handling; null when there is none.</summary>
    public required ObjectRef? CurrentException { get; init; }

    /// <summary>The highest address of the thread's stack; null when the dump does not record it, as dumps of Linux and macOS do not.</summary>
    public required string? StackBase { get; init; }

    /// <summary>The lowest address of the thread's stack; null when the dump does not record it.</summary>
    public required string? StackLimit { get; init; }

    /// <summary>
    /// Where the thread allocates its next small objects, as the GC Alloc Context column of <c>clrthreads</c> shows it;
    /// null when the thread has none (SOS shows zeros), as a thread that never allocated.
    /// </summary>
    public required ThreadAllocationContext? AllocationContext { get; init; }

    /// <summary>Address of the runtime's application domain the thread is in; null when not known.</summary>
    public required string? Domain { get; init; }

    /// <summary>
    /// The signature of the group of threads with the same stack this thread is in, as the report's groups and
    /// thread-group evidence give it; null for a thread in no group: one that ended, or that the runtime has no record of.
    /// </summary>
    public required string? StackSignature { get; init; }
}

/// <summary>Where a thread allocates its next small objects: the free space the garbage collector gave it.</summary>
/// <param name="Start">Where its next object goes.</param>
/// <param name="End">Where the space ends.</param>
public sealed record ThreadAllocationContext(string Start, string End);

/// <summary>What a thread is for. New values may be added; treat an unknown one as no role.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<ThreadRole>))]
public enum ThreadRole
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>
    /// The process's main thread, which ran <c>Main</c>: on Linux the thread whose ID is the process's; elsewhere, on
    /// .NET, the thread in the foreground whose stack, read to its start, starts in a method named <c>Main</c> (or the
    /// compiler's <c>&lt;Main&gt;</c> and <c>&lt;Main&gt;$</c>), and from .NET 11 on the thread whose stack starts in
    /// <c>System.Environment.CallEntryPoint</c>.
    /// </summary>
    Main,

    /// <summary>The thread that runs finalizers.</summary>
    Finalizer,

    /// <summary>A thread of the garbage collector, as server and background garbage collection run.</summary>
    Gc,

    /// <summary>A worker of the thread pool, which runs work items, tasks and their continuations.</summary>
    ThreadPoolWorker,

    /// <summary>An I/O completion thread of the thread pool (Windows completion port).</summary>
    ThreadPoolIo,

    /// <summary>The thread pool's gate thread (<c>.NET TP Gate</c>), which adds workers when work items wait too long.</summary>
    ThreadPoolGate,

    /// <summary>A wait thread of the thread pool, which waits for the handles registered with <c>ThreadPool.RegisterWaitForSingleObject</c>.</summary>
    ThreadPoolWait,

    /// <summary>An I/O poller of the thread pool, which collects completed I/O for its workers.</summary>
    ThreadPoolIoPoller,

    /// <summary>The thread that fires timers (<c>.NET Timer</c>): it queues each due timer's callback to the thread pool.</summary>
    Timer,

    /// <summary>The thread that waits for socket events (<c>.NET Sockets</c>) and completes asynchronous socket operations.</summary>
    SocketEngine,
}

/// <summary>
/// A bit of a thread's state word, named as SOS's <c>threadstate</c> names it; each value is the bit's position, from
/// the lowest. New values may be added; treat an unknown one as a bit this version does not name.
/// </summary>
[JsonConverter(typeof(KebabCaseEnumConverter<ThreadStateBit>))]
public enum ThreadStateBit
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>0x1, Thread Abort Requested.</summary>
    AbortRequested,

    /// <summary>0x2, GC Suspend Pending.</summary>
    GcSuspendPending,

    /// <summary>0x4, User Suspend Pending.</summary>
    UserSuspendPending,

    /// <summary>0x8, Debug Suspend Pending.</summary>
    DebugSuspendPending,

    /// <summary>0x10, GC On Transitions.</summary>
    GcOnTransitions,

    /// <summary>0x20, Legal to Join.</summary>
    LegalToJoin,

    /// <summary>0x40, Yield Requested.</summary>
    YieldRequested,

    /// <summary>0x80, Hijacked by the GC.</summary>
    Hijacked,

    /// <summary>0x100, Blocking GC for Stack Overflow.</summary>
    BlockingGcForStackOverflow,

    /// <summary>0x200, Background.</summary>
    Background,

    /// <summary>0x400, Unstarted.</summary>
    Unstarted,

    /// <summary>0x800, Dead.</summary>
    Dead,

    /// <summary>0x1000, CLR Owns: the runtime started the thread for a <c>Thread</c> object.</summary>
    ClrOwns,

    /// <summary>0x2000, CoInitialized.</summary>
    CoInitialized,

    /// <summary>0x4000, In Single Threaded Apartment.</summary>
    InSta,

    /// <summary>0x8000, In Multi Threaded Apartment.</summary>
    InMta,

    /// <summary>0x10000, Reported Dead.</summary>
    ReportedDead,

    /// <summary>0x20000, Fully initialized.</summary>
    FullyInitialized,

    /// <summary>0x40000, Task Reset.</summary>
    TaskReset,

    /// <summary>0x80000, Sync Suspended.</summary>
    SyncSuspended,

    /// <summary>0x100000, Debug Will Sync.</summary>
    DebugWillSync,

    /// <summary>0x200000, Stack Crawl Needed.</summary>
    StackCrawlNeeded,

    /// <summary>0x400000, Suspend Unstarted.</summary>
    SuspendUnstarted,

    /// <summary>0x800000, Aborted.</summary>
    Aborted,

    /// <summary>0x1000000, Thread Pool Worker Thread: the thread pool's gate, wait and I/O poller threads carry it too.</summary>
    ThreadPoolWorker,

    /// <summary>0x2000000, Interruptible: in a sleep, wait or join that <c>Thread.Interrupt</c> can end.</summary>
    Interruptible,

    /// <summary>0x4000000, Interrupted.</summary>
    Interrupted,

    /// <summary>0x8000000, Completion Port Thread.</summary>
    CompletionPort,

    /// <summary>0x10000000, Abort Initiated.</summary>
    AbortInitiated,

    /// <summary>0x20000000, Finalized.</summary>
    Finalized,

    /// <summary>0x40000000, Failed to Start.</summary>
    FailedToStart,

    /// <summary>0x80000000, Detached.</summary>
    Detached,
}

/// <summary>How the garbage collector treats a thread. New values may be added; treat an unknown one as not known.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<ThreadGcMode>))]
public enum ThreadGcMode
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The thread runs managed code: a garbage collection waits until it reaches a safe point.</summary>
    Cooperative,

    /// <summary>The thread runs native code or waits: a garbage collection runs beside it.</summary>
    Preemptive,
}

/// <summary>The COM apartment a thread entered. New values may be added; treat an unknown one as not known.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<ThreadApartment>))]
public enum ThreadApartment
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>
    /// None (SOS shows <c>Ukn</c>): COM keeps no apartment for the thread, or the dump lacks COM's data of it; Linux and
    /// macOS have no apartments.
    /// </summary>
    None,

    /// <summary>A single-threaded apartment (<c>STA</c>), as a Windows UI thread's.</summary>
    Sta,

    /// <summary>The multithreaded apartment (<c>MTA</c>).</summary>
    Mta,

    /// <summary>The neutral apartment (<c>NTA</c>).</summary>
    Neutral,
}

/// <summary>Reads the rows of a dump's thread table.</summary>
internal sealed class ThreadTable
{
    private const int MaxNameLength = 1024;

    private readonly ClrRuntime _runtime;
    private readonly Dictionary<ulong, ClrObject> _objects;
    private readonly Dictionary<uint, int> _debuggerIndex;
    private readonly uint[] _osThreads;
    private readonly uint? _mainOSThread;
    private readonly IDataReader _reader;
    private readonly IThreadReader? _windowsThreads;

    public ThreadTable(ClrRuntime runtime, CancellationToken cancellationToken)
    {
        _runtime = runtime;
        IDataReader reader = runtime.DataTarget.DataReader;
        _reader = reader;
        _osThreads = reader is IThreadReader threads ? [.. threads.EnumerateOSThreadIds()] : [];
        _windowsThreads = reader.TargetPlatform == OSPlatform.Windows ? reader as IThreadReader : null;
        _debuggerIndex = [];
        for (int i = 0; i < _osThreads.Length; i++)
        {
            _debuggerIndex.TryAdd(_osThreads[i], i);
        }

        _objects = ThreadObjects.Read(runtime, runtime.EnumerateHandles(), onlyRunning: false, cancellationToken);
        // A Linux process's ID is its main thread's; a Windows process's never is a thread's.
        _mainOSThread = reader.TargetPlatform == OSPlatform.Linux && reader.ProcessId > 0 ? (uint)reader.ProcessId : null;
    }

    /// <summary>Whether the dump records an operating system thread with the ID.</summary>
    public bool HasOSThread(uint osThreadId) => _debuggerIndex.ContainsKey(osThreadId);

    /// <summary>
    /// Every thread of the runtime, in its order, as <c>clrthreads</c> lists them, then the operating system threads the
    /// runtime has no record of, in the dump's order.
    /// </summary>
    public IReadOnlyList<ThreadDetails> Rows(ThreadStacks stacks, CancellationToken cancellationToken)
    {
        List<ThreadDetails> rows = [];
        HashSet<uint> known = [];
        foreach (ClrThread thread in _runtime.Threads)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ThreadGroupEvidence? group = stacks.GroupOf(thread);
            rows.Add(group is null
                ? Row(thread, [], outermostRead: false, stackSignature: null)
                : Row(thread, group.Frames, outermostRead: group.Frames.Count == group.FrameCount, group.StackSignature));
            if (thread.OSThreadId != 0)
            {
                known.Add(thread.OSThreadId);
            }
        }

        rows.AddRange(_osThreads.Where(known.Add).Select(OSThreadRow));
        return rows;
    }

    /// <summary>The row of a thread the runtime keeps a record of.</summary>
    /// <param name="thread">The thread.</param>
    /// <param name="frames">Its frames, innermost first, as stacks name them, which tell the runtime's own threads apart.</param>
    /// <param name="outermostRead">Whether <paramref name="frames"/> run to the start of the stack, not only its innermost frames.</param>
    /// <param name="stackSignature">The signature of its group of threads with the same stack; null when it is in none.</param>
    public ThreadDetails Row(ClrThread thread, IReadOnlyList<Frame> frames, bool outermostRead, string? stackSignature)
    {
        uint state = (uint)thread.State;
        string? name = _objects.TryGetValue(thread.Address, out ClrObject obj) ? NameOf(obj) : null;
        MemoryRange allocation = thread.AllocationContext;
        return new ThreadDetails
        {
            ManagedThreadId = thread.ManagedThreadId,
            OSThreadId = thread.OSThreadId,
            DebuggerIndex = DebuggerIndex(thread.OSThreadId),
            Address = Hex.Address(thread.Address),
            Name = name,
            Roles = Roles(thread, state, name, frames, outermostRead),
            IsAlive = thread.IsAlive,
            State = string.Create(CultureInfo.InvariantCulture, $"0x{state:x}"),
            StateFlags = Flags(state),
            GcMode = thread.GCMode == GCMode.Cooperative ? ThreadGcMode.Cooperative : ThreadGcMode.Preemptive,
            LockCount = unchecked((int)thread.LockCount),
            Apartment = ApartmentOf(thread.OSThreadId),
            IsBackground = (state & Background) != 0,
            CurrentException = thread.LastThrown is { } exception
                ? new ObjectRef { Address = Hex.Address(exception.Address), Type = exception.Type.DisplayName ?? HeapGraph.UnknownType }
                : null,
            StackBase = thread.StackBase == 0 ? null : Hex.Address(thread.StackBase),
            StackLimit = thread.StackLimit == 0 ? null : Hex.Address(thread.StackLimit),
            AllocationContext = allocation.Start == 0 && allocation.End == 0 ? null : new ThreadAllocationContext(Hex.Address(allocation.Start), Hex.Address(allocation.End)),
            Domain = thread.CurrentAppDomain is { Address: not 0 } domain ? Hex.Address(domain.Address) : null,
            StackSignature = stackSignature,
        };
    }

    // .NET names the field _name and .NET Framework m_Name. A dump can lack the metadata that types the field as a
    // string, and the runtime then types it as any reference, so the object it refers to is checked instead.
    private static string? NameOf(ClrObject thread)
    {
        if ((thread.Type?.GetFieldByName("_name") ?? thread.Type?.GetFieldByName("m_Name")) is not { IsObjectReference: true } field)
        {
            return null;
        }

        ClrObject name = field.ReadObject(thread.Address, interior: false);
        return name is { IsValid: true, Type.IsString: true } ? name.AsString(MaxNameLength) : null;
    }

    /// <summary>The row of an operating system thread the runtime has no record of.</summary>
    public ThreadDetails OSThreadRow(uint osThreadId) => new()
    {
        ManagedThreadId = null,
        OSThreadId = osThreadId,
        DebuggerIndex = DebuggerIndex(osThreadId),
        Address = null,
        Name = null,
        Roles = osThreadId == _mainOSThread ? [ThreadRole.Main] : [],
        IsAlive = true,
        State = null,
        StateFlags = null,
        GcMode = null,
        LockCount = null,
        Apartment = null,
        IsBackground = null,
        CurrentException = null,
        StackBase = null,
        StackLimit = null,
        AllocationContext = null,
        Domain = null,
        StackSignature = null,
    };

    /// <summary>
    /// The thread pool's own threads, and others the runtime starts for itself, told apart by the method their stack
    /// starts in. The pool's gate, wait and I/O poller threads carry the pool's worker flag too, but run no work items.
    /// </summary>
    internal static ThreadRole? RoleOfFrame(string type, string method) => (type, method) switch
    {
        ("System.Environment", "CallEntryPoint") => ThreadRole.Main,
        ("System.Threading.PortableThreadPool+GateThread", "GateThreadStart") => ThreadRole.ThreadPoolGate,
        ("System.Threading.PortableThreadPool+WaitThread", "WaitThreadStart") => ThreadRole.ThreadPoolWait,
        ("System.Threading.PortableThreadPool+IOCompletionPoller", "Poll") => ThreadRole.ThreadPoolIoPoller,
        ("System.Threading.TimerQueue", "TimerThread") => ThreadRole.Timer,
        ("System.Net.Sockets.SocketAsyncEngine", "EventLoop") => ThreadRole.SocketEngine,
        _ => null,
    };

    /// <summary>Whether a role is one of the thread pool's own threads, which carry its worker flag but run no work items.</summary>
    internal static bool IsPoolHelper(ThreadRole role) => role is ThreadRole.ThreadPoolGate or ThreadRole.ThreadPoolWait or ThreadRole.ThreadPoolIoPoller;

    // The names the runtime's libraries give the threads they start, where the stack may not show the method.
    private static ThreadRole? RoleOfName(string? name) => name switch
    {
        ".NET TP Gate" => ThreadRole.ThreadPoolGate,
        ".NET Timer" => ThreadRole.Timer,
        ".NET Sockets" => ThreadRole.SocketEngine,
        _ => null,
    };

    // Only Linux names the main thread, by the process's ID. Elsewhere no ID tells it: on Windows managed ID 1 is a thread
    // in the background that runs no Main, and the main thread the dump lists first can have ended. Before .NET 11 the
    // runtime calls Main from native code, so Main's frame starts the main thread's stack; a thread the runtime starts
    // begins in Thread.StartCallback instead. .NET Framework can run Main on a thread of its host, in any domain.
    private bool IsMain(ClrThread thread, uint state, IReadOnlyList<Frame> frames, bool outermostRead) => _mainOSThread is { } main
        ? thread.OSThreadId == main
        : _runtime.ClrInfo.Flavor == ClrFlavor.Core && (state & Background) == 0
            && OutermostManagedFrame(thread, frames, outermostRead) is { } outermost && IsEntryPointName(outermost);

    // The name of the managed frame that starts the stack: from the frames given when they run to the start, else from a
    // walk of the whole stack, which only a thread in the foreground with a deep stack needs.
    private static string? OutermostManagedFrame(ClrThread thread, IReadOnlyList<Frame> frames, bool outermostRead) => outermostRead
        ? frames.LastOrDefault(static f => f.Kind == FrameKind.Managed)?.Name
        : ThreadWalk.Frames(thread).LastOrDefault(static f => f.Kind == ClrStackFrameKind.ManagedMethod && f.Method is not null)?.Method is { } method
            ? ClrMapping.MethodName(method)
            : null;

    /// <summary>
    /// Whether a frame, named <c>Namespace.Type.Method</c>, is of a method named as programs name their entry point:
    /// <c>Main</c> in C# and Visual Basic, <c>main</c> by F#'s custom, <c>&lt;Main&gt;</c> for an async Main and
    /// <c>&lt;Main&gt;$</c> for top-level statements. Where the dump lacks the name of a method that a stack starts in, it counts
    /// as one: the runtime starts any other thread in a method of its own.
    /// </summary>
    internal static bool IsEntryPointName(string frame) =>
        frame[(frame.LastIndexOf('.') + 1)..] is "Main" or "main" or "<Main>" or "<Main>$" || ClrMapping.IsToken(frame);

    // COM keeps a thread's apartment in its own data of the thread, which the TEB's ReservedForOle points to: the flags of
    // SOleTlsData, as SOS reads them. Offsets from Windows' winternl.h and SOS's ComThreadState.
    private ThreadApartment ApartmentOf(uint osThreadId)
    {
        if (_windowsThreads is null || osThreadId == 0 || _windowsThreads.GetThreadTeb(osThreadId) is not (not 0 and var teb))
        {
            return ThreadApartment.None;
        }

        bool wide = _reader.PointerSize == 8;
        if (!_reader.ReadPointer(teb + (wide ? 0x1758UL : 0xf80UL), out ulong ole) || ole == 0 || !_reader.Read(ole + (wide ? 0x14UL : 0x0cUL), out uint flags))
        {
            return ThreadApartment.None;
        }

        return (flags & ComApartmentThreaded) != 0 ? ThreadApartment.Sta
            : (flags & ComMultiThreaded) != 0 ? ThreadApartment.Mta
            : (flags & ComNeutral) != 0 ? ThreadApartment.Neutral
            : ThreadApartment.None;
    }

    private IReadOnlyList<ThreadRole> Roles(ClrThread thread, uint state, string? name, IReadOnlyList<Frame> frames, bool outermostRead)
    {
        SortedSet<ThreadRole> roles = [];
        if (IsMain(thread, state, frames, outermostRead))
        {
            roles.Add(ThreadRole.Main);
        }

        if (thread.IsFinalizer)
        {
            roles.Add(ThreadRole.Finalizer);
        }

        if (thread.IsGc)
        {
            roles.Add(ThreadRole.Gc);
        }

        if (RoleOfName(name) is { } named)
        {
            roles.Add(named);
        }

        foreach (string frame in frames.Where(static f => f.Kind == FrameKind.Managed).Select(static f => f.Name))
        {
            int dot = frame.LastIndexOf('.');
            if (dot > 0 && RoleOfFrame(frame[..dot], frame[(dot + 1)..]) is { } role)
            {
                roles.Add(role);
            }
        }

        bool helper = roles.Any(IsPoolHelper);
        if ((state & ThreadPoolWorkerFlag) != 0 && !helper)
        {
            roles.Add(ThreadRole.ThreadPoolWorker);
        }

        if ((state & CompletionPortFlag) != 0 && !helper)
        {
            roles.Add(ThreadRole.ThreadPoolIo);
        }

        return [.. roles];
    }

    private static ThreadStateBit[] Flags(uint state)
    {
        var flags = new List<ThreadStateBit>(System.Numerics.BitOperations.PopCount(state));
        for (int bit = 0; bit < 32; bit++)
        {
            if ((state & (1u << bit)) != 0)
            {
                flags.Add((ThreadStateBit)bit);
            }
        }

        return [.. flags];
    }

    private int? DebuggerIndex(uint osThreadId) => osThreadId != 0 && _debuggerIndex.TryGetValue(osThreadId, out int index) ? index : null;

    private const uint Background = 0x200;
    private const uint InSta = 0x4000;
    private const uint InMta = 0x8000;
    private const uint ComApartmentThreaded = 0x80;
    private const uint ComMultiThreaded = 0x100;
    private const uint ComNeutral = 0x800;
    private const uint ThreadPoolWorkerFlag = 0x1000000;
    private const uint CompletionPortFlag = 0x8000000;
}
