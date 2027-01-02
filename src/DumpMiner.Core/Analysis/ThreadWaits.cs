// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Code;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>What a thread waits for that only one other thread can bring about.</summary>
internal enum WaitKind
{
    /// <summary>A monitor or a <c>System.Threading.Lock</c> that the other thread holds.</summary>
    Lock,

    /// <summary>A <c>ReaderWriterLockSlim</c> that the other thread holds.</summary>
    ReaderWriterLock,

    /// <summary>A <c>ReaderWriterLockSlim</c> that lets no reader in before the other thread, which waits to write.</summary>
    WaitingWriter,

    /// <summary>A task that cannot complete before the work that the other thread runs ends.</summary>
    Task,

    /// <summary>The end of the other thread.</summary>
    Thread,

    /// <summary>The end of a cancellation callback that the other thread runs.</summary>
    CancellationCallback,

    /// <summary>The end of a static constructor that the other thread runs: until then no other thread may use the type.</summary>
    StaticConstructor,

    /// <summary>A signal that no code but the other thread's gives: an event that it sets, or a semaphore that it releases.</summary>
    Signal,
}

/// <summary>One thread that cannot go on before another one does.</summary>
/// <param name="Waiter">The thread that waits.</param>
/// <param name="On">The thread that has to go on first.</param>
/// <param name="Kind">What the wait is for.</param>
/// <param name="Object">The reader-writer lock or the task; null for the other kinds.</param>
/// <param name="ForGood">Whether nothing else ends the wait: false when it has, or may have, a timeout or a cancellation token.</param>
internal sealed record ThreadWait(ClrThread Waiter, ClrThread On, WaitKind Kind, ClrObject? Object, bool ForGood)
{
    /// <summary>The lock that <see cref="WaitKind.Lock"/> is about.</summary>
    public ContendedLock? Lock { get; init; }

    /// <summary>The type whose static constructor <see cref="WaitKind.StaticConstructor"/> is about.</summary>
    public ClrType? Initialized { get; init; }

    /// <summary>The field that <see cref="WaitKind.Signal"/> is about, and the method that gives the signal.</summary>
    public SignalField? Signal { get; init; }

    /// <summary>For <see cref="WaitKind.Task"/>, the references from the task that the other thread runs to the task waited for.</summary>
    public IReadOnlyList<ChainLink> Chain { get; init; } = [];
}

/// <summary>
/// The waits of one thread for another that the dump shows, beyond the locks of <see cref="LockTable"/>: tasks,
/// reader-writer locks, threads, cancellation callbacks, static constructors and signals. Each is a wait that the other thread has to end, so threads
/// that wait for each other in a circle are deadlocked.
/// </summary>
internal sealed class ThreadWaits
{
    /// <summary>The most threads whose stacks are searched for the tasks they run.</summary>
    private const int MaxRunners = 256;

    private const string Slim = "System.Threading.ReaderWriterLockSlim";
    private const uint WaitingWriters = 0x40000000;
    private const uint SlimReadersMask = 0x0FFFFFFF;

    // The methods of a task that run its work, and those of an async call, which is a task too, that resume it.
    private static readonly HashSet<string> RunningMethods = new(StringComparer.Ordinal)
    {
        "ExecuteEntry", "ExecuteEntryUnsafe", "ExecuteFromThreadPool", "ExecuteWithThreadLocal", "InnerInvoke", "MoveNext",
        "DispatchContinuations",
    };

    private readonly ClrRuntime _runtime;
    private readonly DumpSession? _session;
    private readonly Func<SynchronizationContexts> _contexts;
    private readonly Func<IReadOnlyDictionary<ulong, ClrObject>> _threadObjects;
    private readonly Dictionary<int, ClrThread> _byManagedId = [];
    private readonly Dictionary<ulong, ClrThread> _byAddress = [];
    private readonly Dictionary<ulong, List<ThreadWait>> _waits = [];
    private readonly List<(ClrThread Thread, string File)> _signalsNotRead = [];
    private readonly List<(ClrThread Thread, string File)> _joinsNotRead = [];
    private readonly Dictionary<ulong, (ClrObject Lock, List<ClrThread> Waiters)> _passing = [];
    private SignalCode? _code;

    /// <param name="runtime">The runtime.</param>
    /// <param name="session">The open dump, whose code tells whether a wait has a timeout; null when a test has none.</param>
    /// <param name="activities">What each live thread does.</param>
    /// <param name="locks">Who holds the locks that threads wait for.</param>
    /// <param name="contexts">Finds the tasks a thread waits for; read only when a thread waits for one.</param>
    /// <param name="threadObjects">The <c>Thread</c> objects by native thread; read only when a thread waits for another to end.</param>
    /// <param name="cancellationToken">Stops the reading.</param>
    public ThreadWaits(
        ClrRuntime runtime,
        DumpSession? session,
        IReadOnlyList<ThreadActivity> activities,
        LockTable locks,
        Func<SynchronizationContexts> contexts,
        Func<IReadOnlyDictionary<ulong, ClrObject>> threadObjects,
        CancellationToken cancellationToken)
    {
        _runtime = runtime;
        _session = session;
        _contexts = contexts;
        _threadObjects = threadObjects;
        foreach (ThreadActivity activity in activities)
        {
            _byManagedId.TryAdd(activity.Thread.ManagedThreadId, activity.Thread);
            _byAddress.TryAdd(activity.Thread.Address, activity.Thread);
        }

        List<(ThreadActivity Activity, ClrObject Lock, bool Writes)> slim = [];
        List<(ThreadActivity Activity, ClrMethod User, bool Waits)> uninitialized = [];
        foreach (ThreadActivity activity in activities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (locks.WaitedBy(activity.Thread) is { Owner: { } owner } waited)
            {
                Add(new(activity.Thread, owner, WaitKind.Lock, Object: null, ForGood: true) { Lock = waited });
            }
            else if (SlimLockOf(activity) is { } slimLock)
            {
                slim.Add((activity, slimLock.Lock, slimLock.Writes));
            }
            else if (activity.Blocking == Blocking.Join)
            {
                AddJoin(activity);
            }
            else if (UserOfUninitialized(activity) is var (user, waits))
            {
                uninitialized.Add((activity, user, waits));
            }
            else
            {
                AddCancellationCallback(activity);
            }
        }

        AddSlimLocks(slim, activities);
        AddStaticConstructors(uninitialized, activities);
        AddTasks(activities, cancellationToken);
        AddSignals(activities, cancellationToken);
        AddJoinsNotRead(activities);
        Circles = ReadCircles();
        LostWaits = runtime.DataTarget.DataReader.TargetPlatform == OSPlatform.Windows ? 0
            : activities.Count(a => a is { IsBlocked: true, Blocking: not Blocking.Lock } && !_waits.ContainsKey(a.Thread.Address) && a.RefersToLost());
    }

    /// <summary>
    /// Circles of threads that each wait for the next, the last for the first, with a wait that is not for a lock of
    /// <see cref="LockTable"/>, whose own circles are <see cref="LockTable.Deadlocks"/>. Each starts at its lowest thread
    /// ID. Of threads that are in several circles, the shortest one is given.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<ThreadWait>> Circles { get; }

    /// <summary>Every wait of a thread for another, by thread ID of the one that waits.</summary>
    public IEnumerable<ThreadWait> All => _waits.Values.SelectMany(static w => w).OrderBy(static w => w.Waiter.ManagedThreadId);

    /// <summary>
    /// The threads that others wait for and that wait for a signal themselves, whose code neither the dump nor this machine
    /// has, so whether one of the others gives the signal is not known, each with the file that has the code.
    /// </summary>
    public IReadOnlyList<(ClrThread Thread, string File)> SignalsNotRead => _signalsNotRead;

    /// <summary>
    /// The threads that others wait for and that wait for another thread to end, which only their code could name, but
    /// neither the dump nor this machine has it, each with the file that does.
    /// </summary>
    public IReadOnlyList<(ClrThread Thread, string File)> JoinsNotRead => _joinsNotRead;

    /// <summary>
    /// How many threads wait for something other than a lock of <see cref="LockTable"/> that a damaged dump lost: the blocking
    /// call refers to an object that cannot be read. Not told on Windows, as <see cref="LockTable.LostLocks"/> says.
    /// </summary>
    internal int LostWaits { get; }

    /// <summary>The waits of a thread for other threads.</summary>
    public IReadOnlyList<ThreadWait> Of(ClrThread thread) => _waits.GetValueOrDefault(thread.Address) ?? [];

    private void Add(ThreadWait wait)
    {
        if (!_waits.TryGetValue(wait.Waiter.Address, out List<ThreadWait>? waits))
        {
            _waits.Add(wait.Waiter.Address, waits = []);
        }

        if (!waits.Exists(w => w.On.Address == wait.On.Address))
        {
            waits.Add(wait);
        }
    }

    /// <summary>
    /// The <c>ReaderWriterLockSlim</c> objects that nobody holds though threads wait for them, each with those: one thread has
    /// just left it, and the next one has not entered it yet.
    /// </summary>
    public IEnumerable<(ClrObject Lock, IReadOnlyList<ClrThread> Waiters)> PassingSlimLocks => _passing.Values.Select(static p => (p.Lock, (IReadOnlyList<ClrThread>)p.Waiters));

    /// <summary>The <c>ReaderWriterLockSlim</c> that a thread waits to enter, and whether as a writer, which needs every reader gone.</summary>
    private static (ClrObject Lock, bool Writes)? SlimLockOf(ThreadActivity activity)
    {
        for (int i = 0; i < activity.CallerIndex; i++)
        {
            if (activity.Frames[i].Method is { Name: "TryEnterReadLockCore" or "TryEnterWriteLockCore" or "TryEnterUpgradeableReadLockCore" } method &&
                method.Type.Name == Slim)
            {
                return activity.CalledObject(Slim) is { } slim ? (slim, method.Name == "TryEnterWriteLockCore") : null;
            }
        }

        return null;
    }

    /// <summary>
    /// Who has to leave a <c>ReaderWriterLockSlim</c> first: its writer; for a thread that wants to write, also each
    /// reader and the thread with the upgradeable lock; for one that wants to upgrade later, the thread that has that lock. A
    /// lock without a writer turns a reader away only while a writer waits, which the reader then waits for.
    /// </summary>
    private void AddSlimLocks(List<(ThreadActivity Activity, ClrObject Lock, bool Writes)> waiting, IReadOnlyList<ThreadActivity> activities)
    {
        if (waiting.Count == 0)
        {
            return;
        }

        ILookup<long, ClrThread> readers = SlimReaders(activities);
        foreach ((ThreadActivity activity, ClrObject slim, bool writes) in waiting)
        {
            if (!slim.TryReadField("_writeLockOwnerId", out int writer) || !slim.TryReadField("_upgradeLockOwnerId", out int upgrader) ||
                !slim.TryReadField("_owners", out uint owners) || !slim.TryReadField("_lockID", out long id))
            {
                continue;
            }

            bool forGood = WaitsForGood(activity, writes ? ["EnterWriteLock"] : ["EnterReadLock", "EnterUpgradeableReadLock"], $"{Slim}::");
            if (_byManagedId.TryGetValue(writer, out ClrThread? owner))
            {
                Hold(owner, WaitKind.ReaderWriterLock);
                continue;
            }

            bool upgrades = Entered(activity, "TryEnterUpgradeableReadLockCore");
            if (writer <= 0 && upgrader <= 0 && (writes ? owners & SlimReadersMask : owners & WaitingWriters) == 0)
            {
                (_passing.TryGetValue(slim.Address, out var free) ? free : _passing[slim.Address] = (slim, [])).Waiters.Add(activity.Thread);
            }

            if (writes || upgrades)
            {
                if (_byManagedId.TryGetValue(upgrader, out ClrThread? upgradeable))
                {
                    Hold(upgradeable, WaitKind.ReaderWriterLock);
                }
            }

            if (writes)
            {
                foreach (ClrThread reader in readers[id])
                {
                    Hold(reader, WaitKind.ReaderWriterLock);
                }
            }
            else if ((owners & WaitingWriters) != 0)
            {
                foreach (var other in waiting.Where(w => w.Writes && w.Lock.Address == slim.Address))
                {
                    Hold(other.Activity.Thread, WaitKind.WaitingWriter);
                }
            }

            void Hold(ClrThread thread, WaitKind kind)
            {
                if (thread.Address != activity.Thread.Address)
                {
                    Add(new(activity.Thread, thread, kind, slim, forGood));
                }
            }
        }
    }

    /// <summary>
    /// The method that may use a type whose static constructor has not ended, and whether the thread is known to wait in the
    /// runtime for that; null when it does not. From .NET 9 on the runtime waits in a method of its own. Before, compiled
    /// code calls a helper of the runtime, which no frame names, and which can be another one.
    /// </summary>
    private static (ClrMethod Method, bool Waits)? UserOfUninitialized(ThreadActivity activity)
    {
        if (activity.Frames is [{ Kind: ClrStackFrameKind.Runtime, FrameName: HeapGraph.HelperFrame, Method: null }, { Kind: ClrStackFrameKind.ManagedMethod, Method: { } calling }, ..])
        {
            return (calling, false);
        }

        ClrMethod[] methods = [.. activity.Frames.Select(static f => f.Method).OfType<ClrMethod>()];
        return methods is [{ Type.Name: "System.Runtime.CompilerServices.InitHelpers" }, ..]
            && methods.FirstOrDefault(static m => m.Type.Name?.StartsWith("System.Runtime.CompilerServices.", StringComparison.Ordinal) == false) is { } user
                ? (user, true)
                : null;
    }

    /// <summary>
    /// Who runs the static constructor that each of these threads waits for: a thread whose stack holds the constructor. Of
    /// several, the one that initializes the type that the waiting method uses. So does a thread that is not known to wait:
    /// a method cannot have used the type while another thread initializes it.
    /// </summary>
    private void AddStaticConstructors(List<(ThreadActivity Activity, ClrMethod User, bool Waits)> waiting, IReadOnlyList<ThreadActivity> activities)
    {
        if (waiting.Count == 0)
        {
            return;
        }

        (ClrThread Thread, ClrType Type)[] running =
            [.. activities.SelectMany(static a => a.Frames.Select(static f => f.Method).OfType<ClrMethod>().Where(static m => m.Name == ".cctor").Select(m => (a.Thread, m.Type)))];
        CodeReader? code = null;
        foreach ((ThreadActivity activity, ClrMethod user, bool waits) in waiting)
        {
            (ClrThread Thread, ClrType Type)[] others = [.. running.Where(r => r.Thread.Address != activity.Thread.Address)];
            if ((waits && others.Length == 1 ? others : [.. others.Where(r => Uses(user, r.Type))]) is [var (thread, type)])
            {
                Add(new(activity.Thread, thread, WaitKind.StaticConstructor, Object: null, ForGood: true) { Initialized = type });
            }
        }

        // Its own methods wait before they run, and any other where it reads or writes a static field of the type.
        bool Uses(ClrMethod method, ClrType type) =>
            method.Type.MethodTable == type.MethodTable
            || method.Type.Name is { } name && name == type.Name
            || _session is not null && (code ??= new CodeReader(_session, _runtime)).Method(method) is { } il
                && il.Operations.Any(o => o.Code?.Name is "ldsfld" or "ldsflda" or "stsfld"
                    && code.Member(il, (int)o.Operand) is { } field && code.DeclaringType(field)?.MethodTable == type.MethodTable);
    }

    /// <summary>
    /// The threads that wait for a signal that only a thread that waits for them, directly or not, can give. Who gives a
    /// signal is read from the code, and only for these, as every other wait for a signal is no part of a circle.
    /// </summary>
    private void AddSignals(IReadOnlyList<ThreadActivity> activities, CancellationToken cancellationToken)
    {
        if (_session is null)
        {
            return;
        }

        ILookup<ulong, ulong> waiters = _waits.Values.SelectMany(static w => w).ToLookup(static w => w.On.Address, static w => w.Waiter.Address);
        foreach (ThreadActivity activity in activities.Where(a => a is { Blocking: Blocking.Wait, WaitsForTask: false, Caller: not null } && waiters.Contains(a.Thread.Address)).ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            SignalCode code = _code ??= new SignalCode(_session, _runtime);
            if (_waits.ContainsKey(activity.Thread.Address))
            {
                continue;
            }

            if (code.WaitedOn(activity.Caller!) is not var (field, forGood))
            {
                if (code.MissingFile(activity.Caller!) is { } file)
                {
                    _signalsNotRead.Add((activity.Thread, file));
                }

                continue;
            }

            HashSet<ulong> stuck = [activity.Thread.Address];
            List<ulong> pending = [activity.Thread.Address];
            for (int next = 0; next < pending.Count; next++)
            {
                pending.AddRange(waiters[pending[next]].Where(stuck.Add));
            }

            if (code.GivenBy(
                field,
                activity,
                [.. activities.Where(a => a.Thread.Address != activity.Thread.Address && stuck.Contains(a.Thread.Address))],
                activities.Where(a => !stuck.Contains(a.Thread.Address))) is var (thread, signal))
            {
                Add(new(activity.Thread, thread.Thread, WaitKind.Signal, Object: null, forGood) { Signal = signal });
            }
            else if (code.MissingFile(activity.Caller!) is { } file)
            {
                _signalsNotRead.Add((activity.Thread, file));
            }
        }
    }

    private static bool Entered(ThreadActivity activity, string method) =>
        activity.Frames.Take(activity.CallerIndex).Any(f => f.Method?.Name == method && f.Method.Type.Name == Slim);

    /// <summary>The threads that read under each <c>ReaderWriterLockSlim</c>, by its ID: every thread counts its own reads, in a list of its own.</summary>
    private ILookup<long, ClrThread> SlimReaders(IReadOnlyList<ThreadActivity> activities)
    {
        List<(long Lock, ClrThread Thread)> readers = [];
        if (_runtime.CoreLibrary?.GetTypeByName(Slim)?.ThreadStaticFields.FirstOrDefault(static f => f.Name == "t_rwc") is { IsObjectReference: true } field)
        {
            foreach (ClrThread thread in activities.Select(static a => a.Thread))
            {
                ClrObject count = field.ObjectOn(thread);
                for (int i = 0; i < 64 && count is { IsNull: false, IsValid: true }; i++)
                {
                    if (count.TryReadField("readercount", out int reads) && reads > 0 && count.TryReadField("lockID", out long id))
                    {
                        readers.Add((id, thread));
                    }

                    if (!count.TryReadObjectField("next", out ClrObject next))
                    {
                        break;
                    }

                    count = next;
                }
            }
        }

        return readers.ToLookup(static r => r.Lock, static r => r.Thread);
    }

    /// <summary>
    /// The thread whose end another one waits for: up to .NET 10 the frames of <c>Thread.Join</c> refer to its <c>Thread</c>
    /// object; from .NET 11 on, outside Windows, to the handle of the event that it sets when it ends. On Windows they then
    /// wait for a copy of the operating system's handle, which nothing in the dump ties to a thread: the object's address
    /// may be left in their memory, and otherwise the calling method tells (see <see cref="NamedByCaller"/>).
    /// </summary>
    private void AddJoin(ThreadActivity activity)
    {
        HashSet<ulong> called = [.. activity.Roots().Where(r => r.Index < activity.CallerIndex).Select(static r => r.Object.Address)];
        if (Joined(called) is not { } joined)
        {
            // ClrMD can leave out the roots of a frame, and the compiler can drop them: read the memory of the frames, where
            // only one thread may be named, because it can hold values of earlier calls.
            IDataReader memory = _runtime.DataTarget.DataReader;
            int size = memory.PointerSize;
            HashSet<ulong> words = activity.ReadCallStack(memory, (bytes, _) =>
            {
                HashSet<ulong> values = [];
                for (; bytes.Length >= size; bytes = bytes[size..])
                {
                    values.Add(ThreadActivity.Word(bytes, size));
                }

                return values;
            }) ?? [];
            joined = Joined(words) ?? Joined(NamedByCaller(activity));
        }

        if (joined is not null)
        {
            Add(new(activity.Thread, joined, WaitKind.Thread, Object: null, WaitsForGood(activity, ["Join()"], "System.Threading.Thread::")));
        }

        ClrThread? Joined(HashSet<ulong> references)
        {
            ClrThread? only = null;
            foreach ((ulong native, ClrObject thread) in _threadObjects())
            {
                if (native != activity.Thread.Address && (references.Contains(thread.Address) || EndEvent(thread) is { } end && references.Contains(end)) &&
                    _byAddress.TryGetValue(native, out ClrThread? found))
                {
                    if (only is not null)
                    {
                        return null;
                    }

                    only = found;
                }
            }

            return only;
        }
    }

    /// <summary>
    /// What the frame of the method that called <c>Thread.Join</c> tells of the thread it joins: what the fields that its code
    /// takes the thread from have in the objects that the frame refers to; where a variable has it, those objects.
    /// </summary>
    private HashSet<ulong> NamedByCaller(ThreadActivity activity)
    {
        if (_session is null || activity.Caller is not { } caller || (_code ??= new SignalCode(_session, _runtime)).JoinedOn(caller) is not { } fields)
        {
            return [];
        }

        IEnumerable<ClrObject> held = fields is [{ IsStatic: true }, ..] ? [default] : activity.Roots().Where(r => r.Index == activity.CallerIndex).Select(static r => r.Object);
        return [.. fields.Aggregate(held, (from, field) => from.Select(o => _code.ValueOf(field, o)).OfType<ClrObject>()).Select(static o => o.Address)];
    }

    private void AddJoinsNotRead(IReadOnlyList<ThreadActivity> activities)
    {
        HashSet<ulong> waitedFor = [.. All.Select(static w => w.On.Address)];
        foreach (ThreadActivity activity in activities.Where(a => a is { Blocking: Blocking.Join, Caller: not null } && !_waits.ContainsKey(a.Thread.Address) && waitedFor.Contains(a.Thread.Address)))
        {
            if (_code?.MissingFile(activity.Caller!) is { } file)
            {
                _joinsNotRead.Add((activity.Thread, file));
            }
        }
    }

    /// <summary>The handle of the event that a thread sets when it ends, which only the managed threads of .NET 11 have; null when there is none.</summary>
    private static ulong? EndEvent(ClrObject thread)
    {
        foreach (ClrInstanceField field in thread.Type!.Fields)
        {
            if (field is { IsObjectReference: true, Name: { } name, Type.Name: "System.Threading.ManualResetEvent" } &&
                thread.TryReadObjectField(name, out ClrObject ended) && ended is { IsNull: false, IsValid: true } &&
                ended.TryReadObjectField("_waitHandle", out ClrObject handle) && !handle.IsNull)
            {
                return handle.Address;
            }
        }

        return null;
    }

    /// <summary>
    /// Disposing a cancellation registration waits until its callback ends when another thread runs it: the source keeps
    /// the ID of that thread.
    /// </summary>
    private void AddCancellationCallback(ThreadActivity activity)
    {
        for (int i = 0; i < activity.CallerIndex; i++)
        {
            if (activity.Frames[i].Method is { Name: "WaitForCallbackToComplete" } && activity.CalledObject(activity.Frames[i].Method!.Type.Name!) is { } registrations &&
                registrations.TryReadField("ThreadIDExecutingCallbacks", out int id) && registrations.TryReadField("ExecutingCallbackId", out long callback) && callback != 0 &&
                _byManagedId.TryGetValue(id, out ClrThread? runner) && runner.Address != activity.Thread.Address)
            {
                Add(new(activity.Thread, runner, WaitKind.CancellationCallback, Object: null, ForGood: true));
                return;
            }
        }
    }

    /// <summary>
    /// Waits for tasks. A task that another thread runs completes only after that thread goes on, and so does each task
    /// that continues it. Only threads that could close a circle are searched for the tasks they run: those that wait for
    /// another thread themselves, or for a task.
    /// </summary>
    private void AddTasks(IReadOnlyList<ThreadActivity> activities, CancellationToken cancellationToken)
    {
        List<ThreadActivity> waiters = [.. activities.Where(static a => a.WaitsForTask)];
        if (waiters.Count == 0)
        {
            return;
        }

        List<(ThreadActivity Activity, List<ClrObject> Tasks)> runners = [];
        foreach (ThreadActivity activity in activities.Where(a => _waits.ContainsKey(a.Thread.Address)).Concat(waiters).Take(MaxRunners))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (RunTasks(activity) is { Count: > 0 } tasks)
            {
                runners.Add((activity, tasks));
            }
        }

        if (runners.Count == 0)
        {
            return;
        }

        foreach (ThreadActivity waiter in waiters.Take(MaxRunners))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_contexts().WaitedTasks(waiter) is not { Count: > 0 } waited)
            {
                continue;
            }

            waited.RemoveWhere(task => SynchronizationContexts.CanCompleteWithoutItsAntecedent(_runtime.Heap.GetObject(task)));
            foreach ((ThreadActivity runner, List<ClrObject> tasks) in runners.Where(r => r.Activity.Thread.Address != waiter.Thread.Address))
            {
                HashSet<ulong> visited = [];
                foreach (ClrObject task in tasks)
                {
                    if (SynchronizationContexts.Resumed(task, waited, visited) is { } chain)
                    {
                        ClrObject target = chain is [.., var last] ? last.Object : task;
                        Add(new(waiter.Thread, runner.Thread, WaitKind.Task, target, waiter.WaitsUntilTaskCompletes) { Chain = [new(task, null), .. chain] });
                        break;
                    }
                }
            }
        }
    }

    /// <summary>The incomplete tasks whose work, or whose async method, is on the thread's stack outside its blocking call.</summary>
    private static List<ClrObject> RunTasks(ThreadActivity activity)
    {
        List<ClrObject> tasks = [];
        HashSet<ulong> seen = [];
        foreach ((ClrObject obj, int index) in activity.Roots())
        {
            if (index > activity.CallerIndex && activity.Frames[index].Method is { Name: { } name } method && RunningMethods.Contains(name) &&
                obj.Type is { } type && ClrTasks.IsTask(type) && (method.Type.Name == type.Name || ClrTasks.IsTask(method.Type)) &&
                ClrTasks.State(obj) is { } state && (state & ClrTasks.Completed) == 0 && seen.Add(obj.Address))
            {
                tasks.Add(obj);
            }
        }

        return tasks;
    }

    /// <summary>
    /// Whether the code calls the form of a method that waits without a timeout: one of <paramref name="methods"/> is on the
    /// stack, or, when the compiler inlined it, is the only form of it that the IL of the caller calls.
    /// </summary>
    private bool WaitsForGood(ThreadActivity activity, string[] methods, string type)
    {
        foreach (ClrStackFrame frame in activity.Frames.Take(activity.CallerIndex))
        {
            if (frame.Method is { } method && methods.Any(m => m.EndsWith(')') ? method.Signature?.EndsWith($".{m}", StringComparison.Ordinal) == true : method.Name == m))
            {
                return true;
            }
        }

        if (_session is null || activity.Caller is not { } caller || MethodBodyReader.Read(_session, caller).IL is not { MetadataSource: not null } il)
        {
            return false;
        }

        // Join and Join(int) share a name, and TryEnterReadLock ends with the name of EnterReadLock.
        string[] forms = [.. il.Instructions.Select(static i => i.Operand).OfType<string>().Where(o => o.Contains(type, StringComparison.Ordinal))];
        string[] stems = [.. methods.Select(static m => m.TrimEnd('(', ')'))];
        List<string> calls = [.. forms.Where(o => stems.Any(s => o.Contains($"{type}{s}(", StringComparison.Ordinal) || o.Contains($"{type}Try{s}(", StringComparison.Ordinal)))];
        return calls.Count > 0 && calls.TrueForAll(c => methods.Any(m => c.Contains(m.EndsWith(')') ? $"{type}{m}" : $"{type}{m}(", StringComparison.Ordinal)));
    }

    /// <summary>The circles with a wait that is not for a lock of <see cref="LockTable"/>.</summary>
    private List<IReadOnlyList<ThreadWait>> ReadCircles()
    {
        Dictionary<int, IReadOnlyList<ThreadWait>> waits = _waits.Values.ToDictionary(static w => w[0].Waiter.ManagedThreadId, static w => (IReadOnlyList<ThreadWait>)w);
        List<List<int>> circles = FindCircles(waits.ToDictionary(static w => w.Key, static w => (IReadOnlyList<int>)[.. w.Value.Select(static o => o.On.ManagedThreadId)]));
        return
        [
            .. circles
                .Select(circle => (IReadOnlyList<ThreadWait>)[.. circle.Select((id, i) => waits[id].First(w => w.On.ManagedThreadId == circle[(i + 1) % circle.Count]))])
                .Where(static circle => circle.Any(static w => w.Kind != WaitKind.Lock)),
        ];
    }

    /// <summary>
    /// For each knot of threads that wait for each other, directly or not, the shortest circle through its lowest thread
    /// ID, from that one on. <paramref name="waits"/> holds the threads that each thread waits for.
    /// </summary>
    internal static List<List<int>> FindCircles(IReadOnlyDictionary<int, IReadOnlyList<int>> waits)
    {
        ILookup<int, int> waiters = waits.SelectMany(static w => w.Value, static (w, on) => (Waiter: w.Key, On: on)).ToLookup(static w => w.On, static w => w.Waiter);
        List<List<int>> circles = [];
        HashSet<int> done = [];
        foreach (int start in waits.Keys.Order())
        {
            if (done.Contains(start) || ShortestCircle(start) is not { } circle)
            {
                continue;
            }

            HashSet<int> knot = Reach(start, id => waits.GetValueOrDefault(id) ?? []);
            knot.IntersectWith(Reach(start, id => waiters[id]));
            done.UnionWith(knot);
            circles.Add(circle);
        }

        return circles;

        List<int>? ShortestCircle(int start)
        {
            Dictionary<int, int> cameFrom = [];
            Queue<int> queue = new([start]);
            while (queue.TryDequeue(out int thread))
            {
                foreach (int on in waits.GetValueOrDefault(thread) ?? [])
                {
                    if (on == start)
                    {
                        List<int> circle = [thread];
                        while (circle[0] != start)
                        {
                            circle.Insert(0, cameFrom[circle[0]]);
                        }

                        return circle;
                    }

                    if (cameFrom.TryAdd(on, thread))
                    {
                        queue.Enqueue(on);
                    }
                }
            }

            return null;
        }

        static HashSet<int> Reach(int from, Func<int, IEnumerable<int>> next)
        {
            HashSet<int> reached = [from];
            Stack<int> pending = new([from]);
            while (pending.TryPop(out int thread))
            {
                foreach (int other in next(thread).Where(reached.Add))
                {
                    pending.Push(other);
                }
            }

            return reached;
        }
    }
}
