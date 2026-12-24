// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;

namespace DumpMiner.Rules;

/// <summary>DM0003: threads wait for each other's locks in a cycle.</summary>
internal sealed class DeadlockRule : IRule
{
    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0003",
        Title = "Deadlock",
        Problem = "deadlock",
        Cost = RuleCost.Stacks,
        HeapAccess = HeapAccess.Objects,
        Description =
            "Reports threads that wait for each other's locks in a cycle, so that none of them can continue. It covers "
            + "Monitor, which the C# lock statement uses, and System.Threading.Lock: owners come from the sync block "
            + "table up to .NET 10 and on .NET Framework, and from the lock's owner field and the runtime's data "
            + "descriptor from .NET 11. Events, semaphores, tasks and reader-writer locks do not record an owner, so a cycle that "
            + "passes through one of them is not found.",
        MessageFormat = CompositeFormat.Parse("Threads {0} wait for each other's locks on {1} in a cycle, so none of them can continue."),
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        LockTable locks = context.Locks;
        if (locks.Deadlocks.Count == 0)
        {
            return RuleOut(context, locks);
        }

        List<Finding> findings = [];
        foreach (Deadlock deadlock in locks.Deadlocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<string> types = [.. deadlock.Locks.Select(l => l.LockObject.Type).Distinct(StringComparer.Ordinal)];
            string threads = RuleSupport.List([.. deadlock.Threads.Select(RuleSupport.Id)]);
            string tableId = context.AddEvidence(new LockTableEvidence
            {
                Title = $"Locks in the cycle of threads {threads}",
                Locks = [.. deadlock.Locks.Select(l => l.ToEntry())],
            });

            List<Subject> subjects =
            [
                .. deadlock.Threads.Select(t => Subject.Thread(t.ManagedThreadId)),
                .. types.Select(Subject.Type),
                .. context.CallerSubjects(deadlock.Threads),
            ];

            findings.Add(context.CreateFinding(
                FindingRole.Cause,
                Severity.Critical,
                Confidence.High,
                arguments:
                [
                    new MessageArgument { Text = threads, EvidenceId = tableId },
                    new MessageArgument { Text = RuleSupport.List(types), EvidenceId = tableId },
                ],
                subjects: subjects,
                evidenceIds: [tableId, .. context.AddStacksOf(deadlock.Threads)]));
        }

        return new Detected(findings);
    }

    private static RuledOut RuleOut(RuleContext context, LockTable locks)
    {
        int waiters = locks.Locks.Sum(l => l.Waiters.Count);
        string reason = waiters == 0
            ? locks.UnknownWaiters.Count == 0 ? "No thread waits for a lock, so no threads are deadlocked on locks." : "No thread waits for a lock that could be identified."
            : WhyNoCycle(context, locks, waiters);
        reason += RuleSupport.UnidentifiedLockWaits(locks, more: waiters > 0);

        if (locks.Locks.Count == 0)
        {
            return new RuledOut(reason);
        }

        string tableId = context.AddEvidence(new LockTableEvidence
        {
            Title = RuleSupport.Count(locks.Locks.Count, "lock that threads wait for", "locks that threads wait for"),
            Locks = [.. locks.Locks.Select(l => l.ToEntry())],
        });
        return new RuledOut(reason) { EvidenceIds = [tableId] };
    }

    /// <summary>
    /// Why the waits are no deadlock, without the word "cycle", which reads to many as contradicting the waits it counts:
    /// each chain of waits, from a waiter to the owner of its lock and on, ends at a thread that waits for no lock.
    /// </summary>
    private static string WhyNoCycle(RuleContext context, LockTable locks, int waiters)
    {
        string waiting = RuleSupport.Count(waiters, "thread waits", "threads wait");
        HashSet<ulong> unidentified = [.. locks.UnknownWaiters.Select(t => t.Address)];
        SortedSet<int> ends = [];
        SortedDictionary<int, string> endsThatWait = [];
        bool chained = false;
        foreach (ContendedLock start in locks.Locks)
        {
            HashSet<ContendedLock> passed = [start];
            ContendedLock current = start;
            while (current.Owner is { } owner && locks.WaitedBy(owner) is { } next && passed.Add(next))
            {
                chained = true;
                current = next;
            }

            // A chain that ends at a lock without a live owner, or at an owner whose own lock is unknown, does not
            // show that the waiters will continue.
            if (current.Owner is not { } end || unidentified.Contains(end.Address) || locks.WaitedBy(end) is not null)
            {
                return $"{waiting} for a lock, but following each wait to the thread that holds the lock never comes back to the same thread.";
            }

            ends.Add(end.ManagedThreadId);
            if (RuleSupport.WaitsForOther(context.Stacks.ActivityOf(end)) is { } other)
            {
                endsThatWait[end.ManagedThreadId] = other;
            }
        }

        if (endsThatWait.Count > 0)
        {
            // The owner of a lock can wait for a task that needs the lock: no lock shows that circle.
            string held = RuleSupport.List([.. endsThatWait.Select(e => string.Create(CultureInfo.InvariantCulture, $"thread {e.Key}, which itself waits for {e.Value}"))]);
            return $"{waiting} for a lock, and no circle of locks holds them, but the waits lead to {held}. If what ends that wait needs one of the locks, the threads are deadlocked, which this rule does not check.";
        }

        string holders = ends.Count == 1
            ? string.Create(CultureInfo.InvariantCulture, $"thread {ends.Min}, which does not wait for a lock")
            : $"threads {RuleSupport.List([.. ends.Select(id => id.ToString(CultureInfo.InvariantCulture))])}, which do not wait for a lock";
        string resume = waiters == 1 ? "it continues" : "they continue";
        return (chained, locks.Locks.Count) switch
        {
            (false, 1) => $"{waiting} for a lock held by {holders}, so {resume} once the lock is released.",
            (false, _) => $"{waiting} for locks held by {holders}, so {resume} once the locks are released.",
            _ => $"{waiting} for locks, and each chain of waits, from a thread to the owner of the lock it waits for, ends at {holders}, so {resume} once the locks are released.",
        };
    }
}
