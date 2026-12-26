// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Finds the threads that queue for a <c>SemaphoreSlim</c> that the program uses as a lock. Threads wait for a semaphore
/// in other programs too: consumers for the next item, and callers for one of several places. What tells a lock is the
/// code, in which each method that gives the semaphore back also waits for it, and that it lets one thread in at a time.
/// </summary>
internal static class SemaphoreLocks
{
    /// <summary>The semaphores that at least <paramref name="minWaiters"/> threads queue for, most waiters first; none without the program's code.</summary>
    /// <param name="session">The dump, from which the program's code is read.</param>
    /// <param name="runtime">The runtime.</param>
    /// <param name="activities">What each live thread does.</param>
    /// <param name="minWaiters">The fewest threads.</param>
    /// <param name="notRead">How many threads queue for each semaphore that would be one if the code said so, which neither the dump nor this machine has, and the file with it.</param>
    /// <param name="cancellationToken">Stops the reading.</param>
    public static List<WaitHandleQueue> Read(
        DumpSession session, ClrRuntime runtime, IReadOnlyList<ThreadActivity> activities, int minWaiters, out List<(int Waiters, string File)> notRead, CancellationToken cancellationToken)
    {
        Dictionary<ulong, (ClrObject Semaphore, List<ThreadActivity> Waiters)> queues = [];
        foreach (ThreadActivity activity in activities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (activity.IsBlocked && activity.Caller is not null && activity.CalledObject(SemaphoreWaiters.SemaphoreType) is { } semaphore)
            {
                if (!queues.TryGetValue(semaphore.Address, out var queue))
                {
                    queues.Add(semaphore.Address, queue = (semaphore, []));
                }

                queue.Waiters.Add(activity);
            }
        }

        notRead = [];
        List<WaitHandleQueue> locks = [];
        SignalCode? code = null;
        foreach ((ClrObject semaphore, List<ThreadActivity> waiters) in queues.Values.Where(q => q.Waiters.Count >= minWaiters).OrderByDescending(static q => q.Waiters.Count))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (SemaphoreWaiters.CurrentCount(semaphore) != 0)
            {
                continue;
            }

            // A semaphore that is made without a highest count does not say how many it lets in, so one thread has to be seen there.
            waiters.Sort(static (a, b) => a.Thread.ManagedThreadId.CompareTo(b.Thread.ManagedThreadId));
            ThreadActivity? lead = WaitHandles.LeadOf(activities, waiters);
            if (lead is null && SemaphoreWaiters.MaxCount(semaphore) != 1)
            {
                continue;
            }

            code ??= new SignalCode(session, runtime);
            ClrMethod[] others = [.. waiters.Select(static w => w.Caller!).DistinctBy(static m => m.MethodDesc).Where(m => !code.TakesTurns(m))];
            if (others.Length == 0)
            {
                locks.Add(new WaitHandleQueue(SemaphoreWaiters.SemaphoreType, IsMutex: true, waiters, Owner: null, lead));
            }
            else if (others.Select(code.MissingFile).ToList() is var files && files.TrueForAll(static f => f is not null))
            {
                notRead.Add((waiters.Count, files[0]!));
            }
        }

        return locks;
    }
}
