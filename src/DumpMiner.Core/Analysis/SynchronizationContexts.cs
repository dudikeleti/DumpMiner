// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Buffers.Binary;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>An object on a chain of references, and the field of the previous object that references it.</summary>
/// <param name="Object">The object.</param>
/// <param name="Field">The field; null for the first object and for an array element.</param>
internal readonly record struct ChainLink(ClrObject Object, string? Field);

/// <summary>
/// The synchronization context of each thread, read from its <c>Thread</c> object, and the work queued to it. A UI
/// thread's context runs queued callbacks only on that thread, so when the thread blocks on a task whose continuation
/// is among them, neither can go on.
/// </summary>
internal sealed class SynchronizationContexts
{
    private const string TaskType = "System.Threading.Tasks.Task";
    private const ulong MaxScannedStackBytes = 64 << 10;
    private const int MaxDepth = 16;
    private const int MaxVisited = 4096;

    // RanToCompletion, Faulted and Canceled in Task.m_stateFlags.
    private const int CompletedStates = 0x1000000 | 0x200000 | 0x400000;

    private readonly ClrRuntime _runtime;
    private readonly Dictionary<ulong, ChainLink[]> _contexts = [];

    public SynchronizationContexts(ClrRuntime runtime, CancellationToken cancellationToken)
    {
        _runtime = runtime;
        foreach (ClrHandle handle in runtime.EnumerateHandles())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (handle.HandleKind == ClrHandleKind.Strong &&
                handle.Object is { IsValid: true, Type: { Name: "System.Threading.Thread" } type } thread &&
                (type.GetFieldByName("_DONT_USE_InternalThread") ?? type.GetFieldByName("DONT_USE_InternalThread")) is { } native &&
                ContextOf(thread) is { } chain)
            {
                ulong address = runtime.DataTarget.DataReader.PointerSize == sizeof(ulong)
                    ? native.Read<ulong>(thread.Address, interior: false)
                    : native.Read<uint>(thread.Address, interior: false);
                _contexts.TryAdd(address, chain);
            }
        }
    }

    /// <summary>
    /// The references from the thread's <c>Thread</c> object, through its synchronization context and a callback
    /// queued there, to a task the thread blocks on, which cannot complete before that callback runs on this thread;
    /// null when the dump shows none.
    /// </summary>
    public IReadOnlyList<ChainLink>? QueuedContinuation(ThreadActivity activity)
    {
        if (!_contexts.TryGetValue(activity.Thread.Address, out ChainLink[]? toContext) || WaitedTasks(activity) is not { Count: > 0 } waited)
        {
            return null;
        }

        // Breadth first from the context. A task found counts only when the reference into it resumes it: a queued
        // callback's target, a continuation, or the task an async method's builder completes.
        List<(ChainLink Link, int Parent, int Depth, bool Resumed)> nodes = [(toContext[^1], -1, 0, false)];
        HashSet<ulong> visited = [toContext[^1].Object.Address];
        for (int i = 0; i < nodes.Count && nodes.Count < MaxVisited; i++)
        {
            var (link, _, depth, resumed) = nodes[i];
            if (depth == MaxDepth)
            {
                continue;
            }

            foreach (var (next, field, resumes) in Next(link.Object, resumed))
            {
                if (nodes.Count == MaxVisited)
                {
                    break;
                }

                if (!visited.Add(next.Address))
                {
                    continue;
                }

                nodes.Add((new ChainLink(next, field), i, depth + 1, resumes));
                if (resumes && waited.Contains(next.Address))
                {
                    List<ChainLink> chain = [];
                    for (int at = nodes.Count - 1; at >= 0; at = nodes[at].Parent)
                    {
                        chain.Add(nodes[at].Link);
                    }

                    chain.Reverse();
                    return [.. toContext[..^1], .. chain];
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The objects an object leads to, and whether the reference resumes the object it leads to.
    /// <paramref name="resumed"/> tells whether the reference into <paramref name="obj"/> resumed it.
    /// </summary>
    private static IEnumerable<(ClrObject Next, string? Field, bool Resumes)> Next(ClrObject obj, bool resumed)
    {
        ClrType type = obj.Type!;
        if (IsTask(type))
        {
            // A task leads only to what runs when it completes.
            if (Reference(obj, "m_continuationObject") is { } continuation)
            {
                yield return (continuation, "m_continuationObject", true);
            }
        }
        else if (obj.IsDelegate)
        {
            if (Reference(obj, "_target") is { } target && ResumesWork(target.Type!))
            {
                yield return (target, "_target", true);
            }
        }
        else if (type.Name?.EndsWith("+MoveNextRunner", StringComparison.Ordinal) == true)
        {
            // .NET Framework runs an async method's continuation through a runner that holds the boxed state machine.
            if (resumed && Reference(obj, "m_stateMachine") is { } stateMachine)
            {
                yield return (stateMachine, "m_stateMachine", true);
            }
        }
        else if (type.GetFieldByName("<>t__builder") is not null)
        {
            // A boxed async state machine (.NET Framework) leads only to the task it completes.
            if (resumed && BuilderTask(obj) is { } builderTask)
            {
                yield return (builderTask, "<>t__builder.m_task", true);
            }
        }
        else if (obj.IsArray)
        {
            ClrArray array = obj.AsArray();
            if (array.Type.ComponentType?.IsObjectReference == true)
            {
                for (int i = 0; i < Math.Min(array.Length, MaxVisited); i++)
                {
                    if (array.GetObjectValue(i) is { IsValid: true } element && Traversed(element.Type!))
                    {
                        yield return (element, null, false);
                    }
                }
            }
        }
        else
        {
            foreach (ClrInstanceField field in type.Fields)
            {
                if (field.IsObjectReference && field.ReadObject(obj.Address, interior: false) is { IsValid: true } value && Traversed(value.Type!))
                {
                    yield return (value, field.Name, false);
                }
            }
        }
    }

    /// <summary>Whether running a callback with this target resumes an async method or a task.</summary>
    private static bool ResumesWork(ClrType target) =>
        IsTask(target) || target.Name?.EndsWith("+MoveNextRunner", StringComparison.Ordinal) == true;

    /// <summary>Objects the search does not enter: they lead everywhere and hold no queued work.</summary>
    private static bool Traversed(ClrType type) => type.Name is not ("System.String" or "System.Threading.Thread" or "System.Threading.ExecutionContext" or "System.RuntimeType");

    /// <summary>The task an async method's state machine completes, from its builder: <c>&lt;&gt;t__builder.m_task</c>, or <c>.m_builder.m_task</c> for a builder of a task without a result.</summary>
    private static ClrObject? BuilderTask(ClrObject stateMachine)
    {
        if (stateMachine.Type?.GetFieldByName("<>t__builder") is not { IsValueType: true } builderField)
        {
            return null;
        }

        ClrValueType builder = stateMachine.ReadValueTypeField(builderField);
        if (builder.Type?.GetFieldByName("m_builder") is { IsValueType: true } inner)
        {
            builder = builder.ReadValueTypeField(inner);
        }

        return builder.Type?.GetFieldByName("m_task") is { IsObjectReference: true } && builder.ReadObjectField("m_task") is { IsValid: true } task ? task : null;
    }

    /// <summary>
    /// The tasks the thread may block on: values in its stack from the blocking call to the end of the calling frame
    /// that refer to a task still running, which a thread waits for synchronously.
    /// </summary>
    private HashSet<ulong>? WaitedTasks(ThreadActivity activity)
    {
        if (!activity.WaitsForTask || !activity.TryGetCallStack(MaxScannedStackBytes, out ulong start, out ulong end))
        {
            return null;
        }

        IDataReader memory = _runtime.DataTarget.DataReader;
        ClrHeap heap = _runtime.Heap;
        int length = (int)(end - start);
        byte[] stack = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            ReadOnlySpan<byte> read = stack.AsSpan(0, memory.Read(start, stack.AsSpan(0, length)));
            HashSet<ulong> tasks = [];
            for (int offset = 0; offset + memory.PointerSize <= read.Length; offset += memory.PointerSize)
            {
                ulong value = memory.PointerSize == sizeof(ulong)
                    ? BinaryPrimitives.ReadUInt64LittleEndian(read[offset..])
                    : BinaryPrimitives.ReadUInt32LittleEndian(read[offset..]);
                if (!tasks.Contains(value) && heap.GetSegmentByAddress(value) is not null &&
                    heap.GetObject(value) is { IsValid: true, Type: { } type } obj && IsTask(type) &&
                    (obj.ReadField<int>("m_stateFlags") & CompletedStates) == 0 && HasSynchronousWaiter(obj))
                {
                    tasks.Add(value);
                }
            }

            return tasks;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(stack);
        }
    }

    /// <summary>Whether a thread waits for the task synchronously: <c>Task.Wait</c> adds a <c>SetOnInvokeMres</c> to its continuations.</summary>
    private static bool HasSynchronousWaiter(ClrObject task)
    {
        if (Reference(task, "m_continuationObject") is not { } continuation)
        {
            return false;
        }

        if (IsSynchronousWaiter(continuation))
        {
            return true;
        }

        // Several continuations are kept in a List<object>.
        return Reference(continuation, "_items") is { IsArray: true } items &&
            Enumerable.Range(0, items.AsArray().Length).Any(i => items.AsArray().GetObjectValue(i) is { IsValid: true } item && IsSynchronousWaiter(item));
    }

    private static bool IsSynchronousWaiter(ClrObject continuation) => continuation.Type?.Name == "System.Threading.Tasks.Task+SetOnInvokeMres";

    /// <summary>
    /// The references from a <c>Thread</c> object to its synchronization context: <c>_synchronizationContext</c> on
    /// .NET, <c>m_ExecutionContext._syncContext</c> on .NET Framework; null when it has none.
    /// </summary>
    private static ChainLink[]? ContextOf(ClrObject thread)
    {
        if (Reference(thread, "_synchronizationContext") is { } context)
        {
            return [new(thread, null), new(context, "_synchronizationContext")];
        }

        return Reference(thread, "m_ExecutionContext") is { } executionContext && Reference(executionContext, "_syncContext") is { } frameworkContext
            ? [new(thread, null), new(executionContext, "m_ExecutionContext"), new(frameworkContext, "_syncContext")]
            : null;
    }

    private static ClrObject? Reference(ClrObject obj, string field) =>
        obj.Type?.GetFieldByName(field) is { IsObjectReference: true } && obj.ReadObjectField(field) is { IsValid: true } value ? value : null;

    private static bool IsTask(ClrType type)
    {
        for (ClrType? current = type; current is not null; current = current.BaseType)
        {
            if (current.Name == TaskType)
            {
                return true;
            }
        }

        return false;
    }
}
