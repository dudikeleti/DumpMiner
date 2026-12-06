// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>An object on a chain of references, and the field of the previous object that references it.</summary>
/// <param name="Object">The object.</param>
/// <param name="Field">The field; null for the first object and for an array element.</param>
internal readonly record struct ChainLink(ClrObject Object, string? Field);

/// <summary>What the search for a continuation queued to a UI thread found.</summary>
internal enum ContinuationSearch
{
    /// <summary>A callback queued to the thread must run before the task the thread waits for can complete.</summary>
    Found,

    /// <summary>The thread's queue was read whole, and none of its callbacks leads to the task.</summary>
    NotQueued,

    /// <summary>The thread has no synchronization context, so the awaits that ran on it queued no continuation to it.</summary>
    NoContext,

    /// <summary>The thread's <c>Thread</c> object was not found, or its fields are not the expected ones.</summary>
    ContextNotFound,

    /// <summary>
    /// The stack does not show the task the thread waits for together with its waiter, as while <c>Task.Wait</c> still
    /// spins before it registers the waiter.
    /// </summary>
    TaskNotFound,

    /// <summary>
    /// The task the thread waits for can complete without the task it continues: another task, a timeout or a
    /// cancellation can complete it, as for <c>WaitAny</c> and <c>WaitAsync</c>.
    /// </summary>
    CanEndOtherwise,

    /// <summary>The synchronization context is not one whose queue DumpMiner reads.</summary>
    UnknownQueue,

    /// <summary>The queue, or what its callbacks lead to, is larger than the search reads.</summary>
    Truncated,
}

/// <summary>The outcome of a search for a continuation queued to a UI thread.</summary>
/// <param name="Outcome">What the search found.</param>
/// <param name="Chain">
/// On <see cref="ContinuationSearch.Found"/>, the references from the thread's <c>Thread</c> object, through its
/// synchronization context and the queued callback, to the task the thread waits for.
/// </param>
/// <param name="ContextType">The type of the thread's synchronization context, when it was found.</param>
internal sealed record QueuedContinuation(ContinuationSearch Outcome, IReadOnlyList<ChainLink>? Chain = null, string? ContextType = null);

/// <summary>
/// The synchronization context of each thread, read from its <c>Thread</c> object, and the callbacks queued to the
/// contexts of Windows Forms and WPF. Such a context runs its callbacks only on its UI thread, so when that thread
/// blocks on a task that cannot complete before one of them runs, neither can go on.
/// </summary>
internal sealed class SynchronizationContexts
{
    private const int MaxQueued = 1024;
    private const int MaxVisited = 4096;
    private const string ContinuationWrapper = "System.Runtime.CompilerServices.AsyncMethodBuilderCore+ContinuationWrapper";

    // Started, and RanToCompletion, Faulted and Canceled, in Task.m_stateFlags.
    private const int Started = 0x10000;
    private const int CompletedStates = 0x1000000 | 0x200000 | 0x400000;

    // Callbacks that the task library posts to a context, kept in static fields. Some are static methods, whose
    // delegates have no target to tell them by.
    private static readonly (string Type, string Field)[] PostedCallbacks =
    [
        ("System.Threading.Tasks.SynchronizationContextAwaitTaskContinuation", "s_postCallback"),
        ("System.Threading.Tasks.SynchronizationContextTaskScheduler", "s_postCallback"),
        ("System.Runtime.CompilerServices.YieldAwaitable+YieldAwaiter", "s_sendOrPostCallbackRunAction"),
    ];

    private readonly ClrRuntime _runtime;

    // Empty for a thread without a synchronization context.
    private readonly Dictionary<ulong, ChainLink[]> _contexts = [];
    private readonly HashSet<ulong> _postedCallbacks = [];

    public SynchronizationContexts(ClrRuntime runtime, CancellationToken cancellationToken)
        : this(runtime, runtime.EnumerateHandles(), cancellationToken)
    {
    }

    /// <param name="runtime">The runtime.</param>
    /// <param name="handles">The handles that lead to the <c>Thread</c> objects: all of the runtime's, or fewer in a test.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    internal SynchronizationContexts(ClrRuntime runtime, IEnumerable<ClrHandle> handles, CancellationToken cancellationToken)
    {
        _runtime = runtime;
        foreach (var (typeName, fieldName) in PostedCallbacks)
        {
            if (runtime.BaseClassLibrary.GetTypeByName(typeName)?.GetStaticFieldByName(fieldName) is { } field)
            {
                foreach (ClrAppDomain domain in runtime.AppDomains)
                {
                    if (field.ReadObject(domain) is { IsValid: true } callback)
                    {
                        _postedCallbacks.Add(callback.Address);
                    }
                }
            }
        }

        IDataReader memory = runtime.DataTarget.DataReader;
        foreach (ClrHandle handle in handles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (handle.HandleKind == ClrHandleKind.Strong &&
                handle.Object is { IsValid: true, Type: { Name: "System.Threading.Thread" } type } thread &&
                (type.GetFieldByName("_DONT_USE_InternalThread") ?? type.GetFieldByName("DONT_USE_InternalThread")) is { } native &&
                ContextOf(thread) is { } chain)
            {
                _contexts.TryAdd(memory.ReadPointer(native.GetAddress(thread.Address)), chain);
            }
        }
    }

    /// <summary>Searches the queue of the thread's synchronization context for a callback that the task it waits for needs.</summary>
    public QueuedContinuation Find(ThreadActivity activity)
    {
        if (!_contexts.TryGetValue(activity.Thread.Address, out ChainLink[]? toContext))
        {
            return new(ContinuationSearch.ContextNotFound);
        }

        if (toContext.Length == 0)
        {
            return new(ContinuationSearch.NoContext);
        }

        ClrObject context = toContext[^1].Object;
        string? contextType = context.Type?.Name;
        if (WaitedTasks(activity) is not { Count: > 0 } waited)
        {
            return new(ContinuationSearch.TaskNotFound, ContextType: contextType);
        }

        waited.RemoveWhere(task => CanCompleteWithoutItsAntecedent(_runtime.Heap.GetObject(task)));
        if (waited.Count == 0)
        {
            return new(ContinuationSearch.CanEndOtherwise, ContextType: contextType);
        }

        if (Queue(context) is not { } queue)
        {
            return new(ContinuationSearch.UnknownQueue, ContextType: contextType);
        }

        HashSet<ulong> visited = [];
        foreach (QueuedCallback callback in queue.Callbacks)
        {
            if (ResumesWork(callback.Callback) && Resumed(callback.State, waited, visited) is { } toTask)
            {
                return new(ContinuationSearch.Found, [.. toContext, .. callback.Path(), .. toTask], contextType);
            }

            if (visited.Count >= MaxVisited)
            {
                return new(ContinuationSearch.Truncated, ContextType: contextType);
            }
        }

        return new(queue.Complete ? ContinuationSearch.NotQueued : ContinuationSearch.Truncated, ContextType: contextType);
    }

    /// <summary>
    /// The tasks the thread waits for: incomplete tasks that its stack, from the blocking call to the end of the calling
    /// frame, refers to, together with the waiter that <c>Task.Wait</c> added to their continuations.
    /// </summary>
    internal HashSet<ulong>? WaitedTasks(ThreadActivity activity)
    {
        if (!activity.WaitsForTask)
        {
            return null;
        }

        IDataReader memory = _runtime.DataTarget.DataReader;
        int pointerSize = memory.PointerSize;
        HashSet<ulong>? stack = activity.ReadCallStack(memory, (bytes, _) =>
        {
            HashSet<ulong> words = [];
            for (; bytes.Length >= pointerSize; bytes = bytes[pointerSize..])
            {
                words.Add(ThreadActivity.Word(bytes, pointerSize));
            }

            return words;
        });
        if (stack is null)
        {
            return null;
        }

        ClrHeap heap = _runtime.Heap;
        HashSet<ulong> tasks = [];
        foreach (ulong value in stack)
        {
            if (heap.GetSegmentByAddress(value) is not null && heap.GetObject(value) is { IsValid: true, Type: { } type } task &&
                IsTask(type) && task.TryReadField("m_stateFlags", out int state) && (state & CompletedStates) == 0 &&
                HasWaiterIn(task, stack))
            {
                tasks.Add(value);
            }
        }

        return tasks;
    }

    /// <summary>
    /// The references from <paramref name="state"/>, which a queued callback resumes, to a waited task that cannot
    /// complete before it runs; empty when <paramref name="state"/> is that task, null when none is reached. Objects in
    /// <paramref name="visited"/> were reached before and lead to none.
    /// </summary>
    private static List<ChainLink>? Resumed(ClrObject state, HashSet<ulong> waited, HashSet<ulong> visited)
    {
        if (waited.Contains(state.Address))
        {
            return [];
        }

        if (!visited.Add(state.Address))
        {
            return null;
        }

        List<(ChainLink Link, int Parent)> nodes = [(new(state, null), -1)];
        for (int i = 0; i < nodes.Count && visited.Count < MaxVisited; i++)
        {
            foreach (ChainLink next in Resumes(nodes[i].Link.Object))
            {
                if (!visited.Add(next.Object.Address) || (next.Object.Type is { } type && IsTask(type) && CanCompleteWithoutItsAntecedent(next.Object)))
                {
                    continue;
                }

                nodes.Add((next, i));
                if (waited.Contains(next.Object.Address))
                {
                    List<ChainLink> chain = [];
                    for (int at = nodes.Count - 1; at > 0; at = nodes[at].Parent)
                    {
                        chain.Add(nodes[at].Link);
                    }

                    chain.Reverse();
                    return chain;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The objects that cannot go on before <paramref name="obj"/> runs or completes: the continuations of a task, the
    /// target of a callback, the state machine a .NET Framework runner resumes, the continuation that a wrapper for
    /// tracing runs, the task a state machine completes, and the action or task of a continuation.
    /// </summary>
    private static IEnumerable<ChainLink> Resumes(ClrObject obj)
    {
        if (obj.Type is not { } type)
        {
            yield break;
        }

        if (IsTask(type))
        {
            if (Reference(obj, "m_continuationObject") is { } continuation)
            {
                yield return continuation;
            }
        }
        else if (ClrDelegates.IsDelegate(type))
        {
            // The action that resumes an async method: its boxed state machine on .NET, a runner on .NET Framework,
            // wrapped while the task library traces it, as for an event listener or a debugger.
            if (ClrDelegates.Target(obj) is { Type.Name: { } name } target &&
                (name.Contains("AsyncStateMachineBox<", StringComparison.Ordinal) || name.EndsWith("+MoveNextRunner", StringComparison.Ordinal) ||
                    name == ContinuationWrapper))
            {
                yield return new(target, "_target");
            }
        }
        else if (type.Name?.EndsWith("+MoveNextRunner", StringComparison.Ordinal) == true)
        {
            if (Reference(obj, "m_stateMachine") is { } stateMachine)
            {
                yield return stateMachine;
            }
        }
        else if (type.Name == ContinuationWrapper)
        {
            if (Reference(obj, "_continuation", "m_continuation") is { } continuation)
            {
                yield return continuation;
            }
        }
        else if (BuilderTask(obj) is { } builderTask)
        {
            yield return builderTask;
        }
        else if (ClrMapping.DerivesFrom(type, "System.Threading.Tasks.TaskContinuation"))
        {
            if (Reference(obj, "m_task", "m_action") is { } next)
            {
                yield return next;
            }
        }
        else if (type.Name == "System.Collections.Generic.List<System.Object>")
        {
            if (Reference(obj, "_items") is { } items)
            {
                yield return items;
            }
        }
        else if (type.Name == "System.Object[]" && Elements(obj) is { } elements)
        {
            foreach (ClrObject element in elements)
            {
                yield return new(element, null);
            }
        }
    }

    /// <summary>
    /// The task an async method's state machine completes, from its builder: <c>&lt;&gt;t__builder.m_task</c>, or
    /// <c>&lt;&gt;t__builder.m_builder.m_task</c> for the builder of a task without a result.
    /// </summary>
    private static ChainLink? BuilderTask(ClrObject stateMachine)
    {
        if (stateMachine.Type?.GetFieldByName("<>t__builder") is not { IsValueType: true } builderField)
        {
            return null;
        }

        ClrValueType builder = stateMachine.ReadValueTypeField(builderField);
        string field = "<>t__builder.m_task";
        if (builder.Type?.GetFieldByName("m_builder") is { IsValueType: true } inner)
        {
            builder = builder.ReadValueTypeField(inner);
            field = "<>t__builder.m_builder.m_task";
        }

        return builder.Type?.GetFieldByName("m_task") is { IsObjectReference: true } && builder.ReadObjectField("m_task") is { IsValid: true } task
            ? new(task, field)
            : null;
    }

    /// <summary>Whether a waiter that <c>Task.Wait</c> added to the task's continuations is in <paramref name="stack"/>.</summary>
    private static bool HasWaiterIn(ClrObject task, HashSet<ulong> stack)
    {
        if (Reference(task, "m_continuationObject") is not { Object: var continuation })
        {
            return false;
        }

        if (IsSynchronousWaiter(continuation))
        {
            return stack.Contains(continuation.Address);
        }

        // Several continuations are kept in a List<object>.
        return Reference(continuation, "_items") is { } items && Elements(items.Object) is { } elements &&
            elements.Any(item => IsSynchronousWaiter(item) && stack.Contains(item.Address));
    }

    private static bool IsSynchronousWaiter(ClrObject continuation) => continuation.Type?.Name == "System.Threading.Tasks.Task+SetOnInvokeMres";

    /// <summary>
    /// The callbacks queued to a Windows Forms or WPF synchronization context, in the order they were queued; null for
    /// any other context, and when the queue's fields are not the expected ones.
    /// </summary>
    private static CallbackQueue? Queue(ClrObject context) => context.Type?.Name switch
    {
        "System.Windows.Forms.WindowsFormsSynchronizationContext" => WindowsFormsQueue(context),
        "System.Windows.Threading.DispatcherSynchronizationContext" => DispatcherQueue(context),
        _ => null,
    };

    /// <summary>
    /// <c>Post</c> calls <c>BeginInvoke</c> on the context's marshaling control, which queues an entry whose first
    /// argument is the posted state. The fields have no underscore on .NET Framework.
    /// </summary>
    private static CallbackQueue? WindowsFormsQueue(ClrObject context)
    {
        if (Reference(context, "_controlToSendTo", "controlToSendTo") is not { } control)
        {
            return null;
        }

        // The control creates its queue on the first BeginInvoke.
        if (Reference(control.Object, "_threadCallbackList", "threadCallbackList") is not { } queue)
        {
            return new([], Complete: true);
        }

        if (Reference(queue.Object, "_array") is not { } array || !array.Object.IsArray || array.Object.AsArray() is not { Rank: 1 } entries ||
            !queue.Object.TryReadField("_head", out int head) || !queue.Object.TryReadField("_size", out int size) ||
            size < 0 || size > entries.Length || head < 0 || (entries.Length > 0 && head >= entries.Length))
        {
            return null;
        }

        List<QueuedCallback> callbacks = [];
        for (int i = 0; i < Math.Min(size, MaxQueued); i++)
        {
            if (entries.GetObjectValue((head + i) % entries.Length) is { IsValid: true } entry &&
                Reference(entry, "_method", "method") is { } method &&
                Reference(entry, "_args", "args") is { } args && Elements(args.Object, 1)?.FirstOrDefault() is { IsValid: true } state)
            {
                callbacks.Add(new(method.Object, state, () => [control, queue, array, new(entry, null), args, new(state, null)]));
            }
        }

        return new(callbacks, Complete: size <= MaxQueued);
    }

    /// <summary>
    /// <c>Post</c> calls <c>BeginInvoke</c> on the context's dispatcher, which queues an operation whose argument is the
    /// posted state. The dispatcher's queue links its items in the order they were queued.
    /// </summary>
    private static CallbackQueue? DispatcherQueue(ClrObject context)
    {
        if (Reference(context, "_dispatcher") is not { } dispatcher || Reference(dispatcher.Object, "_queue") is not { } queue)
        {
            return null;
        }

        List<QueuedCallback> callbacks = [];
        ChainLink? item = Reference(queue.Object, "_head");
        int position = 0;
        for (; item is { } current && position < MaxQueued; item = Reference(current.Object, "_sequentialNext"), position++)
        {
            if (Reference(current.Object, "_data") is { } operation && Reference(operation.Object, "_method") is { } method &&
                Reference(operation.Object, "_args") is { } state)
            {
                int last = position;
                callbacks.Add(new(method.Object, state.Object, () => [dispatcher, queue, .. Items(queue.Object, last), operation, state]));
            }
        }

        return new(callbacks, Complete: item is null);

        static IEnumerable<ChainLink> Items(ClrObject queue, int last)
        {
            ChainLink? item = Reference(queue, "_head");
            for (int i = 0; item is { } current && i <= last; item = Reference(current.Object, "_sequentialNext"), i++)
            {
                yield return current;
            }
        }
    }

    /// <summary>
    /// The references from a <c>Thread</c> object to its synchronization context: <c>_synchronizationContext</c> on
    /// .NET, <c>m_ExecutionContext._syncContext</c> on .NET Framework, which creates the execution context when the
    /// thread first sets one. Empty when the thread has no synchronization context, null when the fields are not these.
    /// </summary>
    private static ChainLink[]? ContextOf(ClrObject thread)
    {
        ClrType type = thread.Type!;
        if (type.GetFieldByName("_synchronizationContext") is not null)
        {
            return Reference(thread, "_synchronizationContext") is { } context ? [new(thread, null), context] : [];
        }

        if (type.GetFieldByName("m_ExecutionContext") is null)
        {
            return null;
        }

        if (Reference(thread, "m_ExecutionContext") is not { } executionContext)
        {
            return [];
        }

        if (executionContext.Object.Type?.GetFieldByName("_syncContext") is null)
        {
            return null;
        }

        return Reference(executionContext.Object, "_syncContext") is { } frameworkContext ? [new(thread, null), executionContext, frameworkContext] : [];
    }

    /// <summary>
    /// The object that the first of <paramref name="fields"/> the type has refers to, with that field; null when the type
    /// has none of them or the reference is null.
    /// </summary>
    private static ChainLink? Reference(ClrObject obj, params ReadOnlySpan<string> fields)
    {
        foreach (string field in fields)
        {
            if (obj.Type?.GetFieldByName(field) is { IsObjectReference: true })
            {
                return obj.TryReadObjectField(field, out ClrObject value) && value.IsValid ? new(value, field) : null;
            }
        }

        return null;
    }

    /// <summary>The objects in a one-dimensional array of references, up to <paramref name="max"/>; null for any other object.</summary>
    private static IEnumerable<ClrObject>? Elements(ClrObject obj, int max = MaxVisited)
    {
        if (!obj.IsArray || obj.AsArray() is not { Rank: 1 } array || array.Type.ComponentType?.IsObjectReference != true)
        {
            return null;
        }

        return Read(array, Math.Clamp(array.Length, 0, max));

        static IEnumerable<ClrObject> Read(ClrArray array, int count)
        {
            for (int i = 0; i < count; i++)
            {
                if (array.GetObjectValue(i) is { IsValid: true } element)
                {
                    yield return element;
                }
            }
        }
    }

    private static bool IsTask(ClrType type) => type.Name == "System.Threading.Tasks.Task" || ClrMapping.DerivesFrom(type, "System.Threading.Tasks.Task");

    /// <summary>
    /// Whether a callback that the task library posts runs the state: the continuation of an <c>await</c> or of
    /// <c>Task.Yield</c>, or a task scheduled on the context. Any other callback, such as one an application posts, may
    /// or may not complete a task.
    /// </summary>
    private bool ResumesWork(ClrObject callback) =>
        _postedCallbacks.Contains(callback.Address) ||
        ClrDelegates.Target(callback)?.Type?.Name is "System.Threading.Tasks.SynchronizationContextAwaitTaskContinuation+<>c"
            or "System.Threading.Tasks.SynchronizationContextTaskScheduler+<>c"
            or "System.Runtime.CompilerServices.YieldAwaitable+YieldAwaiter+<>c";

    /// <summary>
    /// Whether a task can complete without the task whose continuation it is: the promises of <c>WhenAny</c> and
    /// <c>WaitAny</c>, which any of several tasks completes, the promise of <c>WaitAsync</c>, which a timeout or a
    /// token ends, and a continuation that a cancellation token can cancel before it starts. Once started, a task
    /// scheduled on the context runs there even when canceled.
    /// </summary>
    private static bool CanCompleteWithoutItsAntecedent(ClrObject task) =>
        task.Type?.Name is { } name &&
        (name.StartsWith("System.Threading.Tasks.Task+TwoTaskWhenAnyPromise<", StringComparison.Ordinal) ||
            name.StartsWith("System.Threading.Tasks.TaskFactory+CompleteOnInvokePromise", StringComparison.Ordinal) ||
            name.StartsWith("System.Threading.Tasks.Task+CancellationPromise<", StringComparison.Ordinal) ||
            (task.TryReadField("m_stateFlags", out int state) && (state & Started) == 0 &&
                Reference(task, "m_contingentProperties") is { } properties && Reference(properties.Object, "m_cancellationRegistration") is not null));

    private sealed record CallbackQueue(List<QueuedCallback> Callbacks, bool Complete);

    /// <summary>A queued callback, its state, and the references from the context to the state.</summary>
    private readonly record struct QueuedCallback(ClrObject Callback, ClrObject State, Func<IEnumerable<ChainLink>> Path);
}
