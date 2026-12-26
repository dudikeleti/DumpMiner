// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>Threads that wait for one <c>WaitHandle</c>.</summary>
/// <param name="Type">The type of the wait handle, such as <c>System.Threading.Mutex</c>; null when nothing that was read leads to it.</param>
/// <param name="IsMutex">Whether the wait handle is a <c>Mutex</c>, which one thread at a time holds, or a <c>SemaphoreSlim</c> that is used as one.</param>
/// <param name="Waiters">The threads that wait, by managed thread ID.</param>
/// <param name="Owner">The thread that holds the <c>Mutex</c>; null when the dump does not show it, or it is a thread of another process.</param>
/// <param name="Lead">
/// For a <c>Mutex</c> without a known owner, the only other thread that is in a method in which threads wait, but does not
/// wait there itself: it is past the wait, or on its way to it.
/// </param>
internal sealed record WaitHandleQueue(string? Type, bool IsMutex, IReadOnlyList<ThreadActivity> Waiters, ClrThread? Owner, ThreadActivity? Lead);

/// <summary>
/// Finds the threads that wait for the same wait handle, and what it is. The runtime has no list of them: a waiting
/// thread's stack holds the operating system's handle, a <c>SafeWaitHandle</c>, and the <c>Mutex</c> or event it belongs
/// to is found from the objects around the wait.
/// </summary>
internal static class WaitHandles
{
    private const string SafeHandle = "Microsoft.Win32.SafeHandles.SafeWaitHandle";

    private const string Mutex = "System.Threading.Mutex";

    // How far from the objects on a waiting thread's stack the wait handle is looked for: a lambda's captured variables hold
    // the object whose field it is.
    private const int MaxDepth = 2;
    private const int MaxObjects = 4096;

    /// <summary>The wait handles that at least <paramref name="minWaiters"/> threads wait for, most waiters first.</summary>
    /// <param name="runtime">The runtime.</param>
    /// <param name="activities">What each live thread does.</param>
    /// <param name="minWaiters">The fewest threads.</param>
    /// <param name="cancellationToken">Stops the reading.</param>
    public static List<WaitHandleQueue> Read(ClrRuntime runtime, IReadOnlyList<ThreadActivity> activities, int minWaiters, CancellationToken cancellationToken)
    {
        Dictionary<ulong, (ClrObject Handle, List<ThreadActivity> Waiters)> queues = [];
        foreach (ThreadActivity activity in activities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (WaitedFor(activity) is not { } handle)
            {
                continue;
            }

            if (!queues.TryGetValue(handle.Address, out var queue))
            {
                queues.Add(handle.Address, queue = (handle, []));
            }

            queue.Waiters.Add(activity);
        }

        return
        [
            .. queues.Values
                .Where(q => q.Waiters.Count >= minWaiters)
                .OrderByDescending(static q => q.Waiters.Count).ThenBy(static q => q.Waiters[0].Thread.ManagedThreadId)
                .Select(q => Describe(runtime, activities, q.Handle, q.Waiters)),
        ];
    }

    /// <summary>
    /// The handle that a thread waits for in <c>WaitHandle.WaitOne</c>; null for a thread that waits in another way, or whose
    /// stack holds several handles, as in <c>WaitHandle.WaitAny</c>.
    /// </summary>
    private static ClrObject? WaitedFor(ThreadActivity activity)
    {
        if (activity is not { Blocking: Blocking.Wait, WaitsForTask: false, CallerIndex: > 0 })
        {
            return null;
        }

        int call = activity.CallerIndex - 1;
        while (call >= 0 && activity.Frames[call].Method is null)
        {
            call--;
        }

        if (call < 0 || !IsWaitOne(activity.Frames[call].Method!))
        {
            return null;
        }

        (ClrObject Object, int Index)[] handles = [.. activity.Roots().Where(r => r.Index <= activity.CallerIndex && r.Object.Type?.Name == SafeHandle)];
        return HandleOf([.. handles.Select(static h => (h.Object.Address, h.Index))], call) is { } address ? handles.First(h => h.Object.Address == address).Object : null;

        static bool IsWaitOne(ClrMethod method) =>
            method.Type.Name is "System.Threading.WaitSubsystem" || (method.Type.Name is "System.Threading.WaitHandle" && ThreadActivity.CalledMethod(method.Name)?.StartsWith("WaitOne", StringComparison.Ordinal) == true);
    }

    /// <summary>
    /// The handle that a call waits for: the only one in the outermost of the call's frames that holds any, or else the only
    /// one that any frame holds. One wait can be inside another: where .NET 11 locks a file for a <c>Mutex</c> with a name,
    /// as on macOS and Linux Arm64, the threads of one process wait for a <c>Mutex</c> without a name first.
    /// </summary>
    /// <param name="handles">The handles that the thread's frames hold, each with the index of its frame.</param>
    /// <param name="call">The index of the frame of <c>WaitOne</c> that the waiting method called.</param>
    internal static ulong? HandleOf((ulong Handle, int Frame)[] handles, int call)
    {
        int outermost = handles.Select(static h => h.Frame).Where(f => f <= call).DefaultIfEmpty(-1).Max();
        return Only(handles.Where(h => h.Frame == outermost)) ?? Only(handles);
    }

    private static ulong? Only(IEnumerable<(ulong Handle, int Frame)> handles) =>
        handles.Select(static h => h.Handle).Distinct().Take(2).ToArray() is [var only] ? only : null;

    private static WaitHandleQueue Describe(ClrRuntime runtime, IReadOnlyList<ThreadActivity> activities, ClrObject handle, List<ThreadActivity> waiters)
    {
        waiters.Sort(static (a, b) => a.Thread.ManagedThreadId.CompareTo(b.Thread.ManagedThreadId));
        ClrObject? inner = OfRuntime(runtime, handle);
        ClrType? type = TypeOf(runtime, handle, waiters);
        bool isMutex = inner is { } known ? IsMutexOfRuntime(known) : DerivesFromMutex(type);
        if (!isMutex)
        {
            return new(type?.Name, IsMutex: false, waiters, Owner: null, Lead: null);
        }

        ClrThread? owner = inner is { } mutex && OwnerOf(mutex) is { } id ? activities.FirstOrDefault(a => a.Thread.ManagedThreadId == id)?.Thread : null;
        return new(type?.Name ?? Mutex, IsMutex: true, waiters, owner, owner is null ? LeadOf(activities, waiters) : null);
    }

    private static bool DerivesFromMutex(ClrType? type) => type is not null && (type.Name == Mutex || ClrMapping.DerivesFrom(type, Mutex));

    /// <summary>
    /// The object behind the handle where .NET implements waiting itself, as .NET 11 does outside Windows: the handle's
    /// value is a GC handle to it.
    /// </summary>
    private static ClrObject? OfRuntime(ClrRuntime runtime, ClrObject handle) =>
        runtime.BaseClassLibrary.GetTypeByName("System.Threading.WaitSubsystem+WaitableObject") is not null &&
        handle.TryReadField("handle", out nuint value) &&
        ObjectReader.At(runtime.Heap, runtime.DataTarget.DataReader.ReadPointer(value)) is { Type.Name: { } type } target &&
        type.StartsWith("System.Threading.WaitSubsystem+", StringComparison.Ordinal)
            ? target.Object
            : null;

    private static bool IsMutexOfRuntime(ClrObject inner) =>
        inner.Type?.Name == "System.Threading.WaitSubsystem+NamedMutex" || (inner.TryReadObjectField("_ownershipInfo", out ClrObject ownership) && !ownership.IsNull);

    /// <summary>The managed ID of the thread that holds a <c>Mutex</c> of <see cref="OfRuntime"/>.</summary>
    private static int? OwnerOf(ClrObject inner)
    {
        ClrObject thread =
            inner.TryReadObjectField("_ownershipInfo", out ClrObject ownership) && ownership.IsValid && ownership.TryReadObjectField("_thread", out ClrObject holder) ? holder
            // One with a name, which other processes can hold too.
            : inner.TryReadObjectField("_processDataHeader", out ClrObject header) && header.IsValid && header.TryReadObjectField("_processData", out ClrObject data) && data.IsValid
                && data.TryReadObjectField("_lockOwnerThread", out ClrObject named) ? named
            : default;
        return thread.IsValid && thread.TryReadField("_managedThreadId", out int id) ? id : null;
    }

    /// <summary>The type of the <c>WaitHandle</c> that has the handle, from what the waiting threads' stacks lead to, and then from the static fields of their modules.</summary>
    private static ClrType? TypeOf(ClrRuntime runtime, ClrObject handle, List<ThreadActivity> waiters)
    {
        HashSet<ulong> seen = [];
        List<ClrObject> level = [.. waiters[0].Roots().Select(static r => r.Object).Where(o => seen.Add(o.Address))];
        for (int depth = 0; depth <= MaxDepth && seen.Count < MaxObjects; depth++)
        {
            foreach (ClrObject obj in level)
            {
                if (IsOf(obj, handle))
                {
                    return obj.Type;
                }
            }

            level = [.. level.Where(static o => o.Type is { IsArray: false, IsString: false }).SelectMany(static o => o.EnumerateReferences()).Where(o => o.IsValid && seen.Add(o.Address)).Take(MaxObjects)];
        }

        ClrAppDomain[] domains = [.. runtime.AppDomains];
        foreach (ClrModule module in waiters.SelectMany(static w => w.Frames).Select(static f => f.Method?.Type.Module).OfType<ClrModule>().Where(m => m.Address != runtime.BaseClassLibrary.Address).DistinctBy(static m => m.Address))
        {
            foreach (ClrType type in StaticTypes(module))
            {
                foreach (ClrStaticField field in type.StaticFields.Where(static f => f.IsObjectReference))
                {
                    foreach (ClrAppDomain domain in domains)
                    {
                        if (field.IsInitialized(domain) && field.ReadObject(domain) is { IsValid: true } value && IsOf(value, handle))
                        {
                            return value.Type;
                        }
                    }
                }
            }
        }

        return null;
    }

    // Damaged metadata only leaves the wait handle without a type here.
    private static ClrType[] StaticTypes(ClrModule module)
    {
        try
        {
            return HeapGraph.TypesWithStaticFields(module);
        }
        catch (InvalidDataException)
        {
            return [];
        }
    }

    /// <summary>Whether the object is the wait handle: .NET Framework names the field without the underscore.</summary>
    private static bool IsOf(ClrObject obj, ClrObject handle) =>
        ((obj.TryReadObjectField("_waitHandle", out ClrObject safe) && safe.Address == handle.Address)
            || (obj.TryReadObjectField("safeWaitHandle", out ClrObject framework) && framework.Address == handle.Address))
        && obj.Type is { } type && ClrMapping.DerivesFrom(type, "System.Threading.WaitHandle");

    /// <summary>The only other thread that is in a method in which the waiters wait, but does not wait there itself.</summary>
    internal static ThreadActivity? LeadOf(IReadOnlyList<ThreadActivity> activities, List<ThreadActivity> waiters)
    {
        HashSet<ulong> methods = [.. waiters.Select(static w => w.Caller?.MethodDesc ?? 0)];
        HashSet<ulong> waiting = [.. waiters.Select(static w => w.Thread.Address)];
        ThreadActivity[] others = [.. activities.Where(a => !waiting.Contains(a.Thread.Address) && a.Frames.Any(f => f.Method is { } method && methods.Contains(method.MethodDesc))).Take(2)];
        return others is [var only] ? only : null;
    }
}
