// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Counts the work items waiting in the thread pool: its global queues and the local queue of each worker, in the fields
/// of .NET 10 and later, the versions it is tested on. Read from the queues' own fields, so it needs the statics of the core library but no heap walk.
/// </summary>
internal static class ThreadPoolQueue
{
    // Bounds for a damaged dump: a segment chain or a queue list longer than this is not a real queue.
    private const int MaxSegments = 1 << 16;
    private const int MaxQueues = 1 << 12;

    /// <summary>
    /// The number of queued work items: 0 when the pool was never used, and null when the dump does not show the
    /// queues, as for .NET Framework, or when their fields are not the ones this reader knows.
    /// </summary>
    public static long? CountQueuedWorkItems(ClrRuntime runtime)
    {
        ClrModule coreLibrary = runtime.BaseClassLibrary;
        if (coreLibrary.GetTypeByName("System.Threading.ThreadPool") is not { } threadPool)
        {
            return 0;
        }

        if (runtime.AppDomains.FirstOrDefault() is not { } domain || threadPool.GetStaticFieldByName("s_workQueue") is not { } field)
        {
            return null;
        }

        // The queue is created with the pool's first work item.
        if (field.ReadObject(domain) is not { IsValid: true } workQueue)
        {
            return 0;
        }

        if (!workQueue.TryReadObjectField("workItems", out ClrObject workItems))
        {
            return null;
        }

        long? count = CountConcurrentQueue(workItems);
        foreach (string name in (ReadOnlySpan<string>)["highPriorityWorkItems", "lowPriorityWorkItems"])
        {
            if (workQueue.TryReadObjectField(name, out ClrObject queue))
            {
                count += CountConcurrentQueue(queue);
            }
        }

        if (workQueue.TryReadObjectField("_assignableWorkItemQueues", out ClrObject assignable) && assignable is { IsValid: true, IsArray: true })
        {
            ClrArray queues = assignable.AsArray();
            for (int i = 0; i < Math.Min(queues.Length, MaxQueues); i++)
            {
                count += CountConcurrentQueue(queues.GetObjectValue(i));
            }
        }

        return count + CountLocalQueues(coreLibrary, domain);
    }

    /// <summary>Items in a <c>ConcurrentQueue&lt;T&gt;</c>: tail minus head in each segment of its chain.</summary>
    private static long? CountConcurrentQueue(ClrObject queue)
    {
        if (!queue.IsValid)
        {
            return 0;
        }

        if (!queue.TryReadObjectField("_head", out ClrObject segment))
        {
            return null;
        }

        long count = 0;
        for (int i = 0; i < MaxSegments && segment.IsValid; i++)
        {
            if (!segment.TryReadValueTypeField("_headAndTail", out ClrValueType headAndTail) ||
                !segment.TryReadObjectField("_slots", out ClrObject slots) || !slots.IsArray ||
                !segment.TryReadField("_frozenForEnqueues", out bool frozen))
            {
                return null;
            }

            int length = slots.AsArray().Length;
            long head = headAndTail.ReadField<int>("Head");
            long tail = headAndTail.ReadField<int>("Tail");

            // A frozen segment takes no more items, and marks that by adding twice its length to the tail.
            if (frozen)
            {
                tail -= 2L * length;
            }

            count += Math.Clamp(tail - head, 0, length);

            // ClrMD answers false for a null reference as well as for a missing field; null ends the chain.
            segment = segment.TryReadObjectField("_nextSegment", out ClrObject next) ? next : default;
        }

        return count;
    }

    /// <summary>Items in the workers' local queues, where work they queue goes first.</summary>
    private static long? CountLocalQueues(ClrModule coreLibrary, ClrAppDomain domain)
    {
        // The list is created with the first worker that queues locally; before that there are no local items.
        if (coreLibrary.GetTypeByName("System.Threading.ThreadPoolWorkQueue+WorkStealingQueueList")?.GetStaticFieldByName("s_queues") is not { } field ||
            field.ReadObject(domain) is not { IsValid: true, IsArray: true } queues)
        {
            return 0;
        }

        long count = 0;
        ClrArray array = queues.AsArray();
        for (int i = 0; i < Math.Min(array.Length, MaxQueues); i++)
        {
            if (array.GetObjectValue(i) is not { IsValid: true } queue)
            {
                continue;
            }

            if (!queue.TryReadField("m_headIndex", out int head) || !queue.TryReadField("m_tailIndex", out int tail))
            {
                return null;
            }

            count += Math.Max(0, tail - head);
        }

        return count;
    }
}
