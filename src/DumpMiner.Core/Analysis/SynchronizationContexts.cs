// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using DumpMiner.Dumps;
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

    /// <summary>The thread has no synchronization context, so there is no queue to read.</summary>
    NoContext,

    /// <summary>The thread's <c>Thread</c> object was not found, its fields are not the expected ones, or one cannot be read.</summary>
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
    internal const string ContinuationWrapper = "System.Runtime.CompilerServices.AsyncMethodBuilderCore+ContinuationWrapper";

    // Callbacks that the task library posts to a context, kept in static fields. Some are static methods, whose
    // delegates have no target to tell them by.
    private static readonly (string Type, string Field)[] PostedCallbacks =
    [
        ("System.Threading.Tasks.SynchronizationContextAwaitTaskContinuation", "s_postCallback"),
        ("System.Threading.Tasks.SynchronizationContextTaskScheduler", "s_postCallback"),
        ("System.Runtime.CompilerServices.YieldAwaitable+YieldAwaiter", "s_sendOrPostCallbackRunAction"),
    ];

    // The waiters that Task.Wait and Task.WaitAll register on the tasks they wait for.
    internal static readonly FrozenSet<string> Waiters = FrozenSet.Create(
        StringComparer.Ordinal, "System.Threading.Tasks.Task+SetOnInvokeMres", "System.Threading.Tasks.Task+SetOnCountdownMres");

    private readonly ClrRuntime _runtime;
    private readonly FrozenSet<string> _waiters;

    // A thread whose Thread object is missing was not found; an empty chain means the thread has no context.
    private readonly Dictionary<ulong, ChainLink[]> _contexts = [];
    private readonly HashSet<ulong> _postedCallbacks = [];

    public SynchronizationContexts(ClrRuntime runtime, CancellationToken cancellationToken)
        : this(runtime, runtime.EnumerateHandles(), Waiters, cancellationToken)
    {
    }

    /// <summary>A test seam: fewer handles hide <c>Thread</c> objects, fewer waiter types hide the waits.</summary>
    internal SynchronizationContexts(ClrRuntime runtime, IEnumerable<ClrHandle> handles, FrozenSet<string> waiters, CancellationToken cancellationToken)
        : this(runtime, ThreadObjects.Read(runtime, handles, onlyRunning: true, cancellationToken), waiters, cancellationToken)
    {
    }

    /// <param name="runtime">The runtime.</param>
    /// <param name="threads">The <c>Thread</c> objects, by native thread address (<see cref="ThreadObjects.Read"/>).</param>
    /// <param name="waiters">The waiters that <c>Task.Wait</c> and <c>Task.WaitAll</c> register.</param>
    /// <param name="cancellationToken">Stops the reading.</param>
    internal SynchronizationContexts(ClrRuntime runtime, IReadOnlyDictionary<ulong, ClrObject> threads, FrozenSet<string> waiters, CancellationToken cancellationToken)
    {
        _waiters = waiters;
        _runtime = runtime;
        foreach (var (typeName, fieldName) in PostedCallbacks)
        {
            if (runtime.CoreLibrary?.GetTypeByName(typeName)?.GetStaticFieldByName(fieldName) is { } field)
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

        foreach ((ulong native, ClrObject thread) in threads)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ContextOf(thread, thread.Type!) is { } chain)
            {
                _contexts.Add(native, chain);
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
        string? contextType = context.Type?.DisplayName;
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
    /// frame, refers to, directly or through an array or list of tasks, together with the waiter that <c>Task.Wait</c>
    /// or <c>Task.WaitAll</c> added to their continuations.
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
            if (heap.GetSegmentByAddress(value) is null || heap.GetObject(value) is not { IsValid: true } obj)
            {
                continue;
            }

            // Task.WaitAll keeps the tasks it waits for in an array or a list, which its frames refer to.
            foreach (ClrObject task in ClrTasks.Held(obj, MaxVisited))
            {
                if (task.Type is { } taskType && ClrTasks.IsTask(taskType) && ClrTasks.State(task) is { } state && (state & ClrTasks.Completed) == 0 &&
                    HasWaiterIn(task, stack))
                {
                    tasks.Add(task.Address);
                }
            }
        }

        return tasks;
    }

    /// <summary>
    /// The references from <paramref name="state"/>, which a queued callback resumes or a thread runs, to a waited task that
    /// cannot complete before it runs; empty when <paramref name="state"/> is that task, null when none is reached. Objects in
    /// <paramref name="visited"/> were reached before and lead to none.
    /// </summary>
    internal static List<ChainLink>? Resumed(ClrObject state, HashSet<ulong> waited, HashSet<ulong> visited)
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
                if (!visited.Add(next.Object.Address) || (next.Object.Type is { } type && ClrTasks.IsTask(type) && CanCompleteWithoutItsAntecedent(next.Object)))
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
    /// The objects that cannot go on before <paramref name="obj"/> runs or completes: the continuations of a task and the
    /// task it is attached to, the target of a callback, the state machine a .NET Framework runner resumes, the continuation that a wrapper for
    /// tracing runs, the task a state machine completes, the action or task of a continuation, and the task of a
    /// runtime-async call that awaits a task. Of a task's list of continuations, the first
    /// <paramref name="maxContinuations"/>.
    /// </summary>
    internal static IEnumerable<ChainLink> Resumes(ClrObject obj, int maxContinuations = MaxVisited)
    {
        if (obj.Type is not { } type)
        {
            yield break;
        }

        if (ClrTasks.IsTask(type))
        {
            if (Reference(obj, "m_continuationObject") is { } continuation)
            {
                yield return continuation;
            }

            if (AttachedParent(obj) is { } parent)
            {
                yield return parent;
            }
        }
        else if (ClrDelegates.IsDelegate(type))
        {
            // The action that resumes an async method: its boxed state machine on .NET, a runner on .NET Framework,
            // wrapped while the task library traces it, as for an event listener or a debugger. On .NET 11 it can also
            // be the task of a runtime-async call that awaits the method, as ASP.NET Core's own code awaits a controller's.
            if (ClrDelegates.Target(obj) is { Type: { DisplayName: { } name } targetType } target &&
                (name.Contains("AsyncStateMachineBox<", StringComparison.Ordinal) || name.EndsWith("+MoveNextRunner", StringComparison.Ordinal) ||
                    name == ContinuationWrapper || ClrTasks.IsTask(targetType)))
            {
                yield return new(target, "_target");
            }
        }
        else if (type.DisplayName?.EndsWith("+MoveNextRunner", StringComparison.Ordinal) == true)
        {
            if (Reference(obj, "m_stateMachine") is { } stateMachine)
            {
                yield return stateMachine;
            }
        }
        else if (type.DisplayName == ContinuationWrapper)
        {
            if (Reference(obj, "_continuation", "m_continuation") is { } continuation)
            {
                yield return continuation;
            }
        }
        else if (type.DisplayName == ClrTasks.RuntimeAsyncTaskContinuation)
        {
            if (Reference(obj, "RuntimeAsyncTask") is { } call)
            {
                yield return call;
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
        else if (type.DisplayName == "System.Collections.Generic.List<System.Object>")
        {
            if (Reference(obj, "_items") is { } items)
            {
                yield return items;
            }
        }
        else if (type.DisplayName == "System.Object[]" && ClrCollections.Elements(obj, maxContinuations) is { } elements)
        {
            foreach (ClrObject element in elements)
            {
                yield return new(element, null);
            }
        }
    }

    /// <summary>Where a task that is attached to another, its parent, refers to it: the parent does not complete before it.</summary>
    internal const string ParentField = "m_contingentProperties.m_parent";

    // A parallel loop or query starts its parts as such tasks.
    private static ChainLink? AttachedParent(ClrObject task) =>
        ClrTasks.State(task) is { } state && (state & 0x4) != 0 && Reference(task, "m_contingentProperties") is { } properties && Reference(properties.Object, "m_parent") is { } parent
            ? new(parent.Object, ParentField)
            : null;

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

    /// <summary>Whether a waiter that <c>Task.Wait</c> or <c>Task.WaitAll</c> added to the task's continuations is in <paramref name="stack"/>.</summary>
    private bool HasWaiterIn(ClrObject task, HashSet<ulong> stack)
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
        return Reference(continuation, "_items") is { } items && ClrCollections.Elements(items.Object, MaxVisited) is { } elements &&
            elements.Any(item => IsSynchronousWaiter(item) && stack.Contains(item.Address));
    }

    private bool IsSynchronousWaiter(ClrObject continuation) => continuation.Type?.DisplayName is { } name && _waiters.Contains(name);

    /// <summary>
    /// The callbacks queued to a Windows Forms or WPF synchronization context, in the order they were queued; null for
    /// any other context, and when the queue's fields are not the expected ones.
    /// </summary>
    private static CallbackQueue? Queue(ClrObject context) => context.Type?.DisplayName switch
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
                Reference(entry, "_args", "args") is { } args && ClrCollections.Elements(args.Object, 1)?.FirstOrDefault() is { IsValid: true } state)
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
    /// thread first sets one. Empty when the thread has no synchronization context; null when the fields are not these
    /// or a reference cannot be read.
    /// </summary>
    private ChainLink[]? ContextOf(ClrObject thread, ClrType type)
    {
        if (type.GetFieldByName("_synchronizationContext") is { IsObjectReference: true } contextField)
        {
            return ReadReference(thread, contextField) switch
            {
                { IsNull: true } => [],
                { IsValid: true } context => [new(thread, null), new(context, contextField.Name)],
                _ => null,
            };
        }

        if (type.GetFieldByName("m_ExecutionContext") is not { IsObjectReference: true } executionContextField ||
            ReadReference(thread, executionContextField) is not { } executionContext)
        {
            return null;
        }

        if (executionContext.IsNull)
        {
            return [];
        }

        if (!executionContext.IsValid || executionContext.Type?.GetFieldByName("_syncContext") is not { IsObjectReference: true } frameworkField)
        {
            return null;
        }

        return ReadReference(executionContext, frameworkField) switch
        {
            { IsNull: true } => [],
            { IsValid: true } context => [new(thread, null), new(executionContext, executionContextField.Name), new(context, frameworkField.Name)],
            _ => null,
        };
    }

    /// <summary>
    /// The object a reference field refers to, unlike <see cref="ClrObject.TryReadObjectField"/> telling a null
    /// reference, an object at address 0, from one that cannot be read, null.
    /// </summary>
    private ClrObject? ReadReference(ClrObject obj, ClrInstanceField field) =>
        _runtime.DataTarget.DataReader.ReadPointer(field.GetAddress(obj.Address), out ulong value) ? _runtime.Heap.GetObject(value) : null;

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

    /// <summary>
    /// Whether a callback that the task library posts runs the state: the continuation of an <c>await</c> or of
    /// <c>Task.Yield</c>, a task scheduled on the context, or a call that runtime async runs, whose lambdas all resume the
    /// call that is their state. Any other callback, such as one an application posts, may or may not complete a task.
    /// </summary>
    private bool ResumesWork(ClrObject callback) =>
        _postedCallbacks.Contains(callback.Address) ||
        (ClrDelegates.Target(callback)?.Type?.DisplayName is { } target &&
            (target is "System.Threading.Tasks.SynchronizationContextAwaitTaskContinuation+<>c"
                or "System.Threading.Tasks.SynchronizationContextTaskScheduler+<>c"
                or "System.Runtime.CompilerServices.YieldAwaitable+YieldAwaiter+<>c" ||
                target.StartsWith("System.Runtime.CompilerServices.RuntimeAsyncTaskContinuation+", StringComparison.Ordinal) ||
                target.StartsWith("System.Runtime.CompilerServices.AsyncHelpers+", StringComparison.Ordinal)));

    /// <summary>
    /// Whether a task can complete without the task whose continuation it is: the promises of <c>WhenAny</c> and
    /// <c>WaitAny</c>, which any of several tasks completes, the promise of <c>WaitAsync</c>, which a timeout or a
    /// token ends, and a continuation that a cancellation token can cancel before it starts. A continuation that has
    /// started runs to its end even when its token is canceled.
    /// </summary>
    internal static bool CanCompleteWithoutItsAntecedent(ClrObject task) =>
        task.Type?.DisplayName is { } name &&
        (name.StartsWith("System.Threading.Tasks.Task+TwoTaskWhenAnyPromise<", StringComparison.Ordinal) ||
            name.StartsWith("System.Threading.Tasks.TaskFactory+CompleteOnInvokePromise", StringComparison.Ordinal) ||
            name.StartsWith("System.Threading.Tasks.Task+CancellationPromise<", StringComparison.Ordinal) ||
            (ClrTasks.State(task) is { } state && (state & ClrTasks.Started) == 0 &&
                Reference(task, "m_contingentProperties") is { } properties && Reference(properties.Object, "m_cancellationRegistration") is not null));

    private sealed record CallbackQueue(List<QueuedCallback> Callbacks, bool Complete);

    /// <summary>A queued callback, its state, and the references from the context to the state.</summary>
    private readonly record struct QueuedCallback(ClrObject Callback, ClrObject State, Func<IEnumerable<ChainLink>> Path);
}
