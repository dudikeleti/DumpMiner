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
        ReadsWaits = true,
        Description =
            "Reports a Monitor, a System.Threading.Lock, a Mutex, a SemaphoreSlim that the program uses as a lock or, on .NET, a ReaderWriterLockSlim that a thread holds to write or in upgradeable mode, which only one thread at a time can have, "
            + "that three or more threads wait for at once, outside a deadlock. Their work is serialized behind whatever the owner does while it holds the lock. A dump shows "
            + "one moment, so the finding has medium confidence: a second dump a few seconds later with the same owner "
            + "and waiters confirms it. When the owner itself waits for a task, a signal or another thread, the finding says "
            + "so: if what ends that wait needs the lock, the threads are deadlocked, and the locks alone do not show it.",
        // Readers who see threads queued on a lock ask whether it is a deadlock first; the message answers when it can.
        MessageFormat = CompositeFormat.Parse(Queue + " The dump shows no deadlock: that thread waits for no other, so they continue once it releases the lock."),
        OtherMessageFormats = [ChangesHands, OwnerWaitsForLock, OwnerWaitsForTask, OwnerWaitsForSignal, OwnerWaitsForThread, OwnerInIo, OwnerInNativeCode, MutexQueue, MutexQueueWithLead],
    };

    private const string Queue = "{0} wait for the lock on {1}, held by thread {2}.";

    /// <summary>For a lock that no thread holds at that moment, because it is so busy that the dump caught it between two owners.</summary>
    private static readonly CompositeFormat ChangesHands = CompositeFormat.Parse(
        "{0} wait for the lock on {1}, which no thread held at the moment of the dump: it was passing from one thread to the next.");

    // Most runtimes keep the owner of a Mutex where a dump does not show it, and a semaphore has none.
    private static readonly CompositeFormat MutexQueue = CompositeFormat.Parse("{0} wait for the lock on {1}, in {2}. The dump does not show which thread holds it.");
    private static readonly CompositeFormat MutexQueueWithLead = CompositeFormat.Parse(
        "{0} wait for the lock on {1}, in {2}. The dump does not show which thread holds it, but thread {3} is in the same method and does not wait for it.");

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
            ? [new MessageArgument { Text = activity?.CallerName() ?? "code of .NET", EvidenceId = evidenceId }]
            : [];

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        LockTable locks = context.Locks;
        HashSet<ContendedLock> deadlocked = [.. locks.Deadlocks.SelectMany(d => d.Locks), .. context.Waits.Circles.SelectMany(c => c).Select(w => w.Lock).OfType<ContendedLock>()];
        List<Finding> findings = [];
        foreach (ContendedLock contended in locks.Locks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (contended.Waiters.Count < MinWaiters || (contended.Owner is null && !contended.ChangesHands) || deadlocked.Contains(contended))
            {
                continue;
            }

            string tableId = context.AddEvidence(new LockTableEvidence
            {
                Title = $"Lock on {contended.Type ?? ContendedLock.UnknownType}",
                Locks = [contended.ToEntry()],
            });
            findings.Add(Report(context, contended.Type, contended.Owner, contended.Waiters, tableId));
        }

        // A reader-writer lock is busy when a writer holds it, or a reader that can upgrade: other readers do not keep each
        // other out.
        HashSet<ulong> inCircle = [.. context.Waits.Circles.SelectMany(static c => c).Select(static w => w.Waiter.Address)];
        List<IGrouping<ulong, ThreadWait>> exclusive =
        [
            .. context.Waits.All
                .Where(w => w is { Kind: WaitKind.ReaderWriterLock, Object: { } slim } && !inCircle.Contains(w.On.Address) &&
                    slim.TryReadField("_writeLockOwnerId", out int writer) && slim.TryReadField("_upgradeLockOwnerId", out int upgrader) &&
                    (w.On.ManagedThreadId == writer || w.On.ManagedThreadId == upgrader))
                .GroupBy(static w => w.Object!.Value.Address),
        ];
        foreach (IGrouping<ulong, ThreadWait> busy in exclusive.Where(static g => g.Count() >= MinWaiters))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ThreadWait first = busy.First();
            findings.Add(Report(context, first.Object!.Value.Type?.DisplayName, first.On, [.. busy.Select(static w => w.Waiter)], tableId: null));
        }

        foreach ((ClrObject slim, IReadOnlyList<ClrThread> waiters) in context.Waits.PassingSlimLocks.Where(static p => p.Waiters.Count >= MinWaiters))
        {
            findings.Add(Report(context, slim.Type?.DisplayName, owner: null, waiters, tableId: null));
        }

        List<WaitHandleQueue> queues = WaitHandles.Read(context.Runtime, context.Stacks.Activities, MinWaiters, cancellationToken);
        foreach (WaitHandleQueue queue in queues.Where(static q => q.IsMutex))
        {
            ClrThread[] waiters = [.. queue.Waiters.Select(static w => w.Thread)];
            findings.Add(queue.Owner is null ? ReportWithoutOwner(context, queue, waiters, "nor, for one with a name, whether a thread of another process holds it") : Report(context, queue.Type!, queue.Owner, waiters, tableId: null));
        }

        List<(int Waiters, string File)> notRead = [];
        if (context.Session is { } session)
        {
            foreach (WaitHandleQueue queue in SemaphoreLocks.Read(session, context.Runtime, [.. context.Stacks.Activities.Where(a => !inCircle.Contains(a.Thread.Address))], MinWaiters, out notRead, cancellationToken))
            {
                findings.Add(ReportWithoutOwner(context, queue, [.. queue.Waiters.Select(static w => w.Thread)], "nor whether an async call holds it, which has no thread while it awaits"));
            }
        }

        if (findings.Count > 0)
        {
            return new Detected(findings);
        }

        // A queue for a handle that nothing names can be one for a Mutex.
        string unnamed = queues.Find(static q => q.Type is null) is { } other
            ? $" {RuleSupport.Count(other.Waiters.Count, "thread", "threads")} wait for one wait handle, and nothing that was read shows whether it is a Mutex or an event."
            : "";

        if (notRead is [var (count, file), ..])
        {
            return new Inconclusive(
                OutcomeReason.ImageNotFound,
                $"{RuleSupport.Count(count, "thread", "threads")} wait for one SemaphoreSlim, but neither the dump nor this machine has the code of {file}, which would show whether it is used as a lock.{unnamed}");
        }

        int most = locks.Locks.Where(l => l.Owner is not null && !deadlocked.Contains(l)).Select(l => l.Waiters.Count).Concat(exclusive.Select(static g => g.Count())).DefaultIfEmpty(0).Max();
        if (most > 0)
        {
            return new RuledOut($"No lock held by a live thread outside a deadlock has {MinWaiters} or more waiting threads; the most any has is {most}.{unnamed}");
        }

        // Every identified waiter, if any, is in a deadlock or waits for a lock without a live owner: say which, so that
        // the reason does not read as denying a deadlock that DM0003 reports.
        bool inDeadlock = deadlocked.Count > 0;
        bool ownerless = locks.Locks.Any(l => l.Owner is null) || context.Waits.PassingSlimLocks.Any();
        string reason = (inDeadlock, ownerless) switch
        {
            (true, false) => "Every thread that waits for a lock is in a deadlock, which is reported as a deadlock, not as contention.",
            (true, true) => "Every thread that waits for a lock is in a deadlock or waits for a lock that no live thread holds.",
            (false, true) => "Every thread that waits for a lock waits for one that no live thread holds.",
            (false, false) when context.Waits.All.Any(static w => w.Kind is WaitKind.ReaderWriterLock or WaitKind.WaitingWriter) =>
                "Every thread that waits for a lock waits for a ReaderWriterLockSlim that only readers hold, or is in a deadlock.",
            (false, false) => locks.UnknownWaiters.Count == 0 ? "No thread waits for a lock." : "No thread waits for a lock that could be identified.",
        };
        return new RuledOut(reason + RuleSupport.UnidentifiedLockWaits(locks, more: inDeadlock || ownerless) + unnamed);
    }

    private static Finding ReportWithoutOwner(RuleContext context, WaitHandleQueue queue, ClrThread[] waiters, string unknown)
    {
        List<string> evidenceIds = [.. context.AddStacksOf(waiters)];
        string? leadId = queue.Lead is { } lead ? context.AddStacksOf([lead.Thread]).Single() : null;
        string waitersId = evidenceIds[0];
        if (leadId is not null && !evidenceIds.Contains(leadId))
        {
            evidenceIds.Add(leadId);
        }

        return context.CreateFinding(
            FindingRole.Cause,
            Severity.Medium,
            Confidence.Medium,
            arguments:
            [
                new MessageArgument { Text = RuleSupport.Count(waiters.Length, "thread", "threads"), EvidenceId = waitersId },
                new MessageArgument { Text = queue.Type!, EvidenceId = waitersId },
                new MessageArgument { Text = queue.Waiters[0].CallerName()!, EvidenceId = waitersId },
                .. leadId is null ? Array.Empty<MessageArgument>() : [new MessageArgument { Text = RuleSupport.Id(queue.Lead!.Thread), EvidenceId = leadId }],
            ],
            subjects:
            [
                Subject.Type(queue.Type!),
                .. queue.Lead is null ? Array.Empty<Subject>() : [Subject.Thread(queue.Lead.Thread.ManagedThreadId)],
                .. context.CallerSubjects(waiters),
            ],
            evidenceIds: evidenceIds,
            messageFormat: leadId is null ? MutexQueue : MutexQueueWithLead,
            doubt: $"One dump shows one moment, so it cannot show whether threads queue for this lock over time or only at this instant, {unknown}.");
    }

    private static Finding Report(RuleContext context, string? lockType, ClrThread? owner, IReadOnlyList<ClrThread> waiters, string? tableId)
    {
        List<string> evidenceIds = [.. tableId is null ? Array.Empty<string>() : [tableId], .. owner is null ? [] : context.AddStacksOf([owner])];
        string? ownerId = owner is null || evidenceIds.Count == 0 ? null : evidenceIds[^1];
        evidenceIds.AddRange(context.AddStacksOf(waiters).Except(evidenceIds));
        string lockId = tableId ?? evidenceIds[^1];
        ThreadActivity? activity = owner is null ? null : context.Stacks.ActivityOf(owner);
        CompositeFormat? format = owner is null ? ChangesHands : FormatFor(owner, context.Locks, activity);
        return context.CreateFinding(
            FindingRole.Cause,
            Severity.Medium,
            Confidence.Medium,
            arguments:
            [
                new MessageArgument { Text = RuleSupport.Count(waiters.Count, "thread", "threads"), EvidenceId = lockId },
                new MessageArgument { Text = lockType ?? ContendedLock.UnknownType, EvidenceId = lockId },
                .. owner is null ? Array.Empty<MessageArgument>() : [new MessageArgument { Text = RuleSupport.Id(owner), EvidenceId = ownerId ?? lockId }],
                .. WaitPlace(activity, format, ownerId ?? lockId),
            ],
            subjects:
            [
                .. lockType is null ? Array.Empty<Subject>() : [Subject.Type(lockType)],
                .. owner is null ? Array.Empty<Subject>() : [Subject.Thread(owner.ManagedThreadId)],
                .. context.CallerSubjects(owner is null ? waiters : [owner, .. waiters]),
            ],
            evidenceIds: evidenceIds,
            messageFormat: format,
            doubt: "One dump shows one moment, so it cannot show whether threads queue for this lock over time or only at this instant.");
    }
}
