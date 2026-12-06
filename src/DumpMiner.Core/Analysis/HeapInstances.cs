// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>Kinds of object that rules look up by instance rather than by following references.</summary>
internal enum InstanceKind
{
    /// <summary>A <c>System.Threading.Tasks.Task</c> of any kind, such as an async method's state machine box or a promise.</summary>
    Task,

    /// <summary>A <c>TaskExceptionHolder</c>: the exceptions of a faulted or canceled task.</summary>
    TaskExceptionHolder,

    /// <summary>A <c>System.Threading.Timer</c>: what code holds to change or dispose a timer.</summary>
    ThreadingTimer,
}

/// <summary>
/// The objects of the kinds in <see cref="InstanceKind"/>, found in one pass over every object of the managed heap and
/// shared by every rule. The pass includes objects that nothing references any more but that no garbage collection has
/// freed yet; <see cref="HeapGraph"/> tells the live ones apart. Built on first use; not thread-safe.
/// </summary>
internal sealed class HeapInstances
{
    private const int CancellationInterval = 4096;

    private readonly Dictionary<InstanceKind, List<ClrObject>> _instances = [];

    internal HeapInstances(ClrHeap heap, CancellationToken cancellationToken)
    {
        Dictionary<ClrType, InstanceKind?> kinds = [];
        long count = 0;
        foreach (ClrObject obj in heap.EnumerateObjects(carefully: true))
        {
            if (++count % CancellationInterval == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (obj.Type is not { } type)
            {
                continue;
            }

            if (!kinds.TryGetValue(type, out InstanceKind? kind))
            {
                kinds.Add(type, kind = KindOf(type));
            }

            if (kind is { } found)
            {
                (CollectionsMarshal.GetValueRefOrAddDefault(_instances, found, out _) ??= []).Add(obj);
            }
        }
    }

    /// <summary>The objects of one kind, in heap order.</summary>
    public IReadOnlyList<ClrObject> Of(InstanceKind kind) => _instances.GetValueOrDefault(kind) ?? [];

    private static InstanceKind? KindOf(ClrType type) => type.Name switch
    {
        "System.Threading.Tasks.TaskExceptionHolder" => InstanceKind.TaskExceptionHolder,
        "System.Threading.Timer" => InstanceKind.ThreadingTimer,
        _ when ClrTasks.IsTask(type) => InstanceKind.Task,
        _ => null,
    };
}
