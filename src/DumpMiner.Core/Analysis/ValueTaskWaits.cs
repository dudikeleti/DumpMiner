// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Which async calls await a <c>ValueTask</c> that no task stands behind, by its source: the <c>IValueTaskSource</c> that
/// says when it completes, such as a read of a channel or of a socket. A task lists what continues it, so a wait for a
/// task is found from the task; a source keeps its one continuation in a way of its own, so a wait for a source is found
/// from the call that waits. Not thread-safe.
/// </summary>
internal sealed class ValueTaskWaits
{
    private const int CancellationInterval = 4096;

    // How deep in the structs of a source its core can be, as in a field of a struct field.
    private const int MaxStructDepth = 3;

    private readonly Dictionary<ulong, List<ClrObject>> _waiting = [];
    private readonly List<ClrObject> _sources = [];

    /// <param name="tasks">The tasks to look among; those that completed wait for nothing.</param>
    /// <param name="calls">Reads the calls that runtime async runs.</param>
    /// <param name="cancellationToken">Stops the reading.</param>
    public ValueTaskWaits(IEnumerable<ClrObject> tasks, RuntimeAsyncCalls calls, CancellationToken cancellationToken)
    {
        Dictionary<ClrType, WaiterKind> kinds = [];
        long count = 0;
        foreach (ClrObject task in tasks)
        {
            if (++count % CancellationInterval == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (task.Type is not { } type)
            {
                continue;
            }

            ref WaiterKind kind = ref CollectionsMarshal.GetValueRefOrAddDefault(kinds, type, out bool known);
            if (!known)
            {
                kind = KindOf(type);
            }

            if (kind == WaiterKind.None || ClrTasks.State(task) is not { } state || (state & ClrTasks.Completed) != 0)
            {
                continue;
            }

            ClrObject source = kind switch
            {
                WaiterKind.StateMachine => ClrTasks.StateMachineIn(task) is { } machine && MetadataNames.MissingFileOf(machine.Type) is not null
                    ? SourceThatResumes(task)
                    : ClrTasks.CurrentAwaiter(task, state)?.Awaited ?? default,
                WaiterKind.RuntimeAsync => calls.Of(task)?.Awaited ?? default,
                _ => task.TryReadObjectField("_source", out ClrObject wrapped) ? wrapped : default,
            };
            if (source is not { IsNull: false, IsValid: true, Type: { } sourceType } || ClrTasks.IsTask(sourceType))
            {
                continue;
            }

            ref List<ClrObject>? waiting = ref CollectionsMarshal.GetValueRefOrAddDefault(_waiting, source.Address, out bool seen);
            if (!seen)
            {
                _sources.Add(source);
            }

            (waiting ??= []).Add(task);
        }
    }

    private enum WaiterKind
    {
        None,
        StateMachine,
        RuntimeAsync,

        /// <summary>The task that <c>ValueTask.AsTask</c> makes of a source.</summary>
        AsTask,
    }

    /// <summary>The sources that calls await, each once, in the order of the calls.</summary>
    public IReadOnlyList<ClrObject> Sources => _sources;

    /// <summary>The tasks of the calls that await the source at <paramref name="source"/>.</summary>
    public IReadOnlyList<ClrObject> WaitingFor(ulong source) => _waiting.GetValueOrDefault(source) ?? [];

    /// <summary>
    /// The objects that cannot go on before <paramref name="awaited"/> completes: what continues it, and the calls that
    /// await a <c>ValueTask</c> whose source it, or its state machine, is. Without a task that can complete before it,
    /// such as the promise of <c>Task.WhenAny</c>.
    /// </summary>
    public IEnumerable<ClrObject> Waiting(ClrObject awaited) => Continuing(awaited).Where(static w => !MayEndBefore(w));

    /// <summary>What continues <paramref name="awaited"/>: what <see cref="Waiting"/> gives, and the tasks that can complete before it.</summary>
    public IEnumerable<ClrObject> Continuing(ClrObject awaited)
    {
        IEnumerable<ClrObject> waiting = SynchronizationContexts.Resumes(awaited, int.MaxValue).Select(static link => link.Object);
        if (_sources.Count > 0)
        {
            ulong stateMachine = StateMachineObject(awaited);
            waiting = waiting.Concat(WaitingFor(awaited.Address)).Concat(stateMachine == 0 ? [] : WaitingFor(stateMachine));
        }

        return waiting;
    }

    /// <summary>Whether what continues a task is itself a task that can complete before it, such as the promise of <c>Task.WhenAny</c>.</summary>
    public static bool MayEndBefore(ClrObject waiter) => waiter.Type is { } type && ClrTasks.IsTask(type) && SynchronizationContexts.CanCompleteWithoutItsAntecedent(waiter);

    /// <summary>The state machine of a call when it is an object of its own, as an async iterator's is, and any in a debug build; else 0.</summary>
    public static ulong StateMachineObject(ClrObject call) =>
        call.Type?.GetFieldByName("StateMachine") is { IsObjectReference: true } && call.TryReadObjectField("StateMachine", out ClrObject machine) && machine.IsValid ? machine.Address : 0;

    /// <summary>
    /// Whether a source is a call of an async method of its own, which completes when the method does: an async iterator,
    /// or the box of a method that returns a pooled <c>ValueTask</c>.
    /// </summary>
    public static bool IsAsyncMethod(ClrObject source) =>
        source.Type is { } type && (type.GetFieldByName("<>t__builder") is not null || type.DisplayName?.Contains("+StateMachineBox<", StringComparison.Ordinal) == true
            || (MetadataNames.MissingFileOf(type) is not null && ClrClosures.IsStateMachine(type)));

    /// <summary>
    /// Whether the source has not completed and holds each call that awaits it, to resume it when it does. False when it
    /// has completed, so a call may be about to resume; and when its type does not say: only .NET's own
    /// <c>ManualResetValueTaskSourceCore&lt;T&gt;</c>, which most sources are made of, and the operations of a channel are
    /// read. A <c>PeriodicTimer</c> counts as one that does not say: with an infinite period it never ticks, by design.
    /// </summary>
    public bool IsPending(ClrObject source) =>
        source.Type is { } type && type.DisplayName != ClrTimers.PeriodicTimerState &&
        WaitingFor(source.Address).All(call => Resumes(source, type, call.Address));

    // Without the metadata of the program's files no name tells the field with a call's awaiter. The source knows the call.
    private static ClrObject SourceThatResumes(ClrObject call)
    {
        ClrObject machine = StateMachineObject(call) is not 0 and var address ? call.Type!.Heap.GetObject(address) : call;
        return machine.EnumerateReferences(carefully: true)
            .FirstOrDefault(held => held.Type is { } type && !ClrTasks.IsTask(type) && Resumes(held, type, call.Address) && (MetadataNames.MissingFileOf(type) is null || MetadataNames.Implements(type, "System.Threading.Tasks.Sources.IValueTaskSource")));
    }

    // The metadata also has the types of a source's fields. Without it, any field that holds the call tells.
    private static bool Resumes(ClrObject source, ClrType type, ulong call) => MetadataNames.MissingFileOf(type) is null
        ? Holds(type, source.Address, room: int.MaxValue, interior: false, call, MaxStructDepth)
        : source.EnumerateReferences(carefully: true).Any(held => held.Address == call);

    private static bool Holds(ClrType type, ulong address, int room, bool interior, ulong call, int depth)
    {
        if (type.DisplayName is not { } name)
        {
            return false;
        }

        if (name.StartsWith("System.Threading.Tasks.Sources.ManualResetValueTaskSourceCore<", StringComparison.Ordinal))
        {
            // Before .NET 11 a flag says that it completed; since then completing it drops the call. The generic definition
            // (see ClrTasks.Room) has the references where every instantiation has them, but can have the flag past the end
            // of the struct: what is there says nothing, and the call still waits as far as the dump tells.
            return Continues(type) && !(type.GetFieldByName("_completed") is { ElementType: ClrElementType.Boolean } completed && completed.Offset < room && completed.Read<bool>(address, interior));
        }

        if (name.StartsWith("System.Threading.Channels.", StringComparison.Ordinal) && Continues(type))
        {
            return true;
        }

        return depth > 0 && type.Fields.Any(field => field is { ElementType: ClrElementType.Struct, Type: { } inner } &&
            Holds(inner, field.GetAddress(address, interior), ClrTasks.Room(type, field), interior: true, call, depth - 1));

        bool Continues(ClrType holder) =>
            holder.GetFieldByName("_continuationState") is { IsObjectReference: true } state && state.ReadObject(address, interior).Address == call;
    }

    private static WaiterKind KindOf(ClrType type)
    {
        if (type.DisplayName is not { } name)
        {
            return WaiterKind.None;
        }

        if (name.StartsWith("System.Threading.Tasks.ValueTask", StringComparison.Ordinal) && name.Contains("+ValueTaskSourceAsTask", StringComparison.Ordinal))
        {
            return WaiterKind.AsTask;
        }

        return ClrTasks.IsRuntimeAsyncTask(type) ? WaiterKind.RuntimeAsync
            : ClrTasks.StateMachineType(name) is not null && MayAwaitValueTask(type) ? WaiterKind.StateMachine
            : WaiterKind.None;
    }

    // Most async methods await only tasks, so most calls need not be read: the awaiter of a ValueTask holds it in _value.
    // A state machine that is an object is not known from its box's type.
    private static bool MayAwaitValueTask(ClrType box) =>
        box.GetFieldByName("StateMachine") is not { IsValueType: true, Type: { } machine } ||
        machine.Fields.Any(static f => f.Name?.StartsWith("<>u__", StringComparison.Ordinal) != false && (f.Type is null || f.Type.GetFieldByName("_value") is not null));
}
