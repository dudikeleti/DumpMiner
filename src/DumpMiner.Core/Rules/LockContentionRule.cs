// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>DM0004: many threads wait for the same lock.</summary>
internal sealed class LockContentionRule : IRule
{
    /// <summary>
    /// Fewest waiters reported. A hot lock often has a waiter or two at any moment; a queue of three or more at the
    /// instant of the dump is rarely chance.
    /// </summary>
    internal const int MinWaiters = 3;

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0004",
        Title = "Lock contention",
        Problem = "lock-contention",
        Cost = RuleCost.Stacks,
        HeapAccess = HeapAccess.Objects,
        Description =
            "Reports a Monitor or System.Threading.Lock held by a live thread that three or more threads wait for at "
            + "once, outside a deadlock. Their work is serialized behind whatever the owner does while it holds the lock. A dump shows "
            + "one moment, so the finding has medium confidence: a second dump a few seconds later with the same owner "
            + "and waiters confirms it. When the owner itself waits for a task, a signal or another thread, the finding says "
            + "so: if what ends that wait needs the lock, the threads are deadlocked, and the locks alone do not show it.",
        // Readers who see threads queued on a lock ask whether it is a deadlock first; the message answers when it can.
        MessageFormat = CompositeFormat.Parse(Queue + " The dump shows no deadlock: that thread waits for no other, so they continue once it releases the lock."),
        OtherMessageFormats = [OwnerWaitsForLock, OwnerWaitsForTask, OwnerWaitsForSignal, OwnerWaitsForThread, OwnerInIo, OwnerInNativeCode],
    };

    private const string Queue = "{0} wait for the lock on {1}, held by thread {2}.";

    /// <summary>For an owner that itself waits for another lock, or for a lock that could not be identified.</summary>
    private static readonly CompositeFormat OwnerWaitsForLock = CompositeFormat.Parse(Queue);

    // An owner that waits for something other than a lock can be part of a deadlock that no lock's owner shows: the task it
    // waits for can need the lock it holds. These say what the dump shows, and what would make it a deadlock.
    private static readonly CompositeFormat OwnerWaitsForTask = CompositeFormat.Parse(Queue + " That thread itself waits for a task, in {3}: if the task needs this lock, the threads are deadlocked.");
    private static readonly CompositeFormat OwnerWaitsForSignal = CompositeFormat.Parse(Queue + " That thread itself waits for a signal, in {3}: if the code that gives it needs this lock, the threads are deadlocked.");
    private static readonly CompositeFormat OwnerWaitsForThread = CompositeFormat.Parse(Queue + " That thread itself waits for another thread to end, in {3}: if that one needs this lock, the threads are deadlocked.");
    private static readonly CompositeFormat OwnerInIo = CompositeFormat.Parse(Queue + " That thread is in a synchronous I/O call, in {3}: they wait at least until it ends.");
    private static readonly CompositeFormat OwnerInNativeCode = CompositeFormat.Parse(Queue + " That thread is in native code that {3} called: they wait at least until it returns.");

    /// <summary>The message for what the owner does while it holds the lock; null when it waits for nothing.</summary>
    private static CompositeFormat? FormatFor(ClrThread owner, LockTable locks, ThreadActivity? activity) =>
        locks.WaitedBy(owner) is not null || locks.UnknownWaiters.Any(t => t.Address == owner.Address) ? OwnerWaitsForLock : activity?.WaitsFor switch
        {
            WaitTarget.Lock => OwnerWaitsForLock,
            WaitTarget.Task => OwnerWaitsForTask,
            WaitTarget.Signal => OwnerWaitsForSignal,
            WaitTarget.Thread => OwnerWaitsForThread,
            WaitTarget.Io => OwnerInIo,
            WaitTarget.NativeCode => OwnerInNativeCode,
            _ => null,
        };

    /// <summary>The method in which the owner waits, for the messages that name it.</summary>
    private static MessageArgument[] WaitPlace(ThreadActivity? activity, CompositeFormat? format, string evidenceId) =>
        format?.MinimumArgumentCount == 4
            ? [new MessageArgument { Text = activity?.Caller is { } caller ? ClrMapping.MethodName(caller) : "code of .NET", EvidenceId = evidenceId }]
            : [];

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        LockTable locks = context.Locks;
        HashSet<ContendedLock> deadlocked = [.. locks.Deadlocks.SelectMany(d => d.Locks)];
        List<Finding> findings = [];
        foreach (ContendedLock contended in locks.Locks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (contended.Waiters.Count < MinWaiters || contended.Owner is null || deadlocked.Contains(contended))
            {
                continue;
            }

            string tableId = context.AddEvidence(new LockTableEvidence
            {
                Title = $"Lock on {contended.LockObject.Type}",
                Locks = [contended.ToEntry()],
            });
            ClrThread owner = contended.Owner!;
            List<Subject> subjects = [Subject.Type(contended.LockObject.Type), Subject.Thread(owner.ManagedThreadId)];
            subjects.AddRange(context.CallerSubjects([owner, .. contended.Waiters]));
            List<string> ownerStack = context.AddStacksOf([owner]);
            List<string> evidenceIds = [tableId, .. ownerStack];
            evidenceIds.AddRange(context.AddStacksOf(contended.Waiters).Except(evidenceIds));

            string ownerId = ownerStack is [var ownerStackId] ? ownerStackId : tableId;
            CompositeFormat? format = FormatFor(owner, locks, context.Stacks.ActivityOf(owner));
            findings.Add(context.CreateFinding(
                FindingRole.Cause,
                Severity.Medium,
                Confidence.Medium,
                arguments:
                [
                    new MessageArgument { Text = RuleSupport.Count(contended.Waiters.Count, "thread", "threads"), EvidenceId = tableId },
                    new MessageArgument { Text = contended.LockObject.Type, EvidenceId = tableId },
                    new MessageArgument { Text = RuleSupport.Id(owner), EvidenceId = ownerId },
                    .. WaitPlace(context.Stacks.ActivityOf(owner), format, ownerId),
                ],
                subjects: subjects,
                evidenceIds: evidenceIds,
                messageFormat: format,
                doubt: "One dump shows one moment, so it cannot show whether threads queue for this lock over time or only at this instant."));
        }

        if (findings.Count > 0)
        {
            return new Detected(findings);
        }

        int most = locks.Locks.Where(l => l.Owner is not null && !deadlocked.Contains(l)).Select(l => l.Waiters.Count).DefaultIfEmpty(0).Max();
        if (most > 0)
        {
            return new RuledOut($"No lock held by a live thread outside a deadlock has {MinWaiters} or more waiting threads; the most any has is {most}.");
        }

        // Every identified waiter, if any, is in a deadlock or waits for a lock without a live owner: say which, so that
        // the reason does not read as denying a deadlock that DM0003 reports.
        bool inDeadlock = deadlocked.Count > 0;
        bool ownerless = locks.Locks.Any(l => l.Owner is null);
        string reason = (inDeadlock, ownerless) switch
        {
            (true, false) => "Every thread that waits for a lock is in a deadlock, which is reported as a deadlock, not as contention.",
            (true, true) => "Every thread that waits for a lock is in a deadlock or waits for a lock that no live thread holds.",
            (false, true) => "Every thread that waits for a lock waits for one that no live thread holds.",
            (false, false) => locks.UnknownWaiters.Count == 0 ? "No thread waits for a lock." : "No thread waits for a lock that could be identified.",
        };
        return new RuledOut(reason + RuleSupport.UnidentifiedLockWaits(locks, more: inDeadlock || ownerless));
    }
}
