// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>What an object has to do with an async call that waits.</summary>
internal enum AsyncRole
{
    None,

    /// <summary>Something that code completes or releases to let a call go on, such as a TaskCompletionSource, a semaphore or a channel.</summary>
    Signal,

    /// <summary>Something else that .NET keeps between a signal and the calls that wait for it.</summary>
    Link,

    /// <summary>A call that has not finished.</summary>
    Call,
}

/// <summary>Tells the role of the objects of a graph.</summary>
internal sealed class AsyncRoles(HeapGraph heap, ReferenceGraph graph)
{
    // The boxes of the builders for tasks and for pooled value tasks, and what resumes a call on .NET Framework.
    private const string StateMachineBox = "StateMachineBox<";
    private const string MoveNextRunner = "+MoveNextRunner";

    private readonly Dictionary<int, AsyncRole> _byType = [];

    public AsyncRole Of(int node)
    {
        if (graph.TypeNumber(node) is not (>= 0 and var number))
        {
            return AsyncRole.None;
        }

        if (!_byType.TryGetValue(number, out AsyncRole role))
        {
            role = OfType(graph.Types[number]);
            _byType.Add(number, role);
        }

        return role != AsyncRole.Call || IsUnfinished(heap.GetObject(graph.Address(node))) ? role : AsyncRole.None;
    }

    private static AsyncRole OfType(ClrType type) => type.DisplayName switch
    {
        null => AsyncRole.None,
        var name when name.Contains(StateMachineBox, StringComparison.Ordinal) || name.EndsWith(MoveNextRunner, StringComparison.Ordinal) || ClrTasks.IsRuntimeAsync(type) => AsyncRole.Call,
        var name when name.StartsWith("System.Threading.", StringComparison.Ordinal) => AsyncRole.Signal,

        // A task keeps several continuations in a list, and a channel its readers in a queue.
        "System.Collections.Generic.List<System.Object>" or "System.Object[]" => AsyncRole.Link,
        var name when name.StartsWith("System.Collections.", StringComparison.Ordinal) && name.Contains("<System.Threading.", StringComparison.Ordinal) => AsyncRole.Link,
        ClrTasks.RuntimeAsyncTaskContinuation or SynchronizationContexts.ContinuationWrapper => AsyncRole.Link,
        _ => ClrDelegates.IsDelegate(type) ? AsyncRole.Link : AsyncRole.None,
    };

    // The runtime clears the state machine of a call that finished, so only the task's flags tell. A runner of .NET
    // Framework and a continuation of runtime async are there only while the call waits.
    private static bool IsUnfinished(ClrObject call) =>
        call.Type is { } type && (!ClrTasks.IsTask(type) || ClrTasks.State(call) is not { } flags || (flags & ClrTasks.Completed) == 0);
}
