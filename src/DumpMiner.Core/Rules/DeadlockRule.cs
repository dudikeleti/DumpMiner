// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>DM0003: threads wait for each other in a cycle, through locks, tasks, reader-writer locks and more.</summary>
internal sealed class DeadlockRule : IRule
{
    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0003",
        Title = "Deadlock",
        Problem = "deadlock",
        Cost = RuleCost.Stacks,
        HeapAccess = HeapAccess.Objects,
        ReadsWaits = true,
        Description =
            "Reports threads that wait for each other in a cycle, so that none of them can continue. A thread can wait "
            + "for a lock that another one holds: Monitor, which the C# lock statement uses, System.Threading.Lock and, on "
            + ".NET, ReaderWriterLockSlim. It can also wait for a task that another one runs or that continues such a task, for "
            + "another thread to end, for a cancellation callback that another one runs or, from .NET 9 on, for a static "
            + "constructor that another one runs. Events and semaphores do not "
            + "record who gives the signal. A cycle through one of them is found, with medium confidence, when a field has it and "
            + "all the code of the program that gives the signal runs on threads of the cycle.",
        MessageFormat = CompositeFormat.Parse("Threads {0} wait for each other's locks on {1} in a cycle, so none of them can continue."),
        OtherMessageFormats = [Circle, CircleUnlessEnded],
    };

    /// <summary>For a cycle with a wait that is not for a monitor or a <c>Lock</c>: the threads, and what each one waits for.</summary>
    private static readonly CompositeFormat Circle =
        CompositeFormat.Parse("Threads {0} wait for each other in a cycle, so none of them can continue: {1}.");

    private static readonly CompositeFormat CircleUnlessEnded =
        CompositeFormat.Parse("Threads {0} wait for each other in a cycle, so none of them can continue unless a wait times out or is canceled: {1}.");

    /// <summary>The most waits that a message spells out.</summary>
    private const int MaxWaitsInMessage = 6;

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        LockTable locks = context.Locks;
        IReadOnlyList<IReadOnlyList<ThreadWait>> circles = context.Waits.Circles;
        if (locks.Deadlocks.Count == 0 && circles.Count == 0)
        {
            RuledOut none = RuleOut(context, locks);
            string[] ids = WaitsNotRead(context, out string notRead);
            return ids.Length == 0 ? none : new Inconclusive(OutcomeReason.ImageNotFound, none.Reason + notRead) { EvidenceIds = [.. none.EvidenceIds, .. ids] };
        }

        string[] notReadIds = WaitsNotRead(context, out _);
        List<Finding> findings = [];
        foreach (Deadlock deadlock in locks.Deadlocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<string?> types = [.. deadlock.Locks.Select(static l => l.Type).Distinct(StringComparer.Ordinal)];
            string threads = RuleSupport.Threads(deadlock.Threads);
            string tableId = context.AddEvidence(new LockTableEvidence
            {
                Title = $"Locks in the cycle of threads {threads}",
                Locks = [.. deadlock.Locks.Select(l => l.ToEntry())],
            });

            List<Subject> subjects =
            [
                .. deadlock.Threads.Select(t => Subject.Thread(t.ManagedThreadId)),
                .. types.OfType<string>().Select(Subject.Type),
                .. context.CallerSubjects(deadlock.Threads),
            ];

            findings.Add(context.CreateFinding(
                FindingRole.Cause,
                Severity.Critical,
                Confidence.High,
                arguments:
                [
                    new MessageArgument { Text = threads, EvidenceId = tableId },
                    new MessageArgument { Text = RuleSupport.List([.. types.Select(static t => t ?? ContendedLock.UnknownType)]), EvidenceId = tableId },
                ],
                subjects: subjects,
                evidenceIds: [tableId, .. context.AddStacksOf(deadlock.Threads), .. notReadIds]));
        }

        foreach (IReadOnlyList<ThreadWait> circle in circles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            findings.Add(Report(context, circle, notReadIds));
        }

        return new Detected(findings);
    }

    /// <summary>A cycle that passes through a wait for something other than a monitor or a <c>Lock</c>.</summary>
    private static Finding Report(RuleContext context, IReadOnlyList<ThreadWait> circle, string[] notReadIds)
    {
        ClrThread[] waiters = [.. circle.Select(static w => w.Waiter)];
        string threads = RuleSupport.Threads(waiters);
        ContendedLock[] locks = [.. circle.Select(static w => w.Lock).OfType<ContendedLock>()];
        string? tableId = locks.Length == 0 ? null : context.AddEvidence(new LockTableEvidence
        {
            Title = $"Locks in the cycle of threads {threads}",
            Locks = [.. locks.Select(static l => l.ToEntry())],
        });
        List<string> stackIds = context.AddStacksOf(waiters);
        string[] chainIds = [.. circle.Where(static w => w.Chain.Count > 1).Select(w => context.AddEvidence(DescribeChain(w)))];
        bool forGood = circle.All(static w => w.ForGood);
        SignalField[] signals = [.. circle.Select(static w => w.Signal).OfType<SignalField>()];
        List<string> waits = [.. circle.Take(MaxWaitsInMessage).Select(Describe)];
        if (circle.Count > MaxWaitsInMessage)
        {
            waits.Add(string.Create(CultureInfo.InvariantCulture, $"and so on through {RuleSupport.Count(circle.Count - MaxWaitsInMessage, "more thread", "more threads")}"));
        }

        string[] types = [.. circle.Select(static w => w.Lock?.Type ?? w.Initialized?.DisplayName ?? (w.Kind is WaitKind.Task ? null : w.Object?.Type?.DisplayName)).OfType<string>().Distinct(StringComparer.Ordinal)];
        return context.CreateFinding(
            FindingRole.Cause,
            Severity.Critical,
            forGood && signals.Length == 0 ? Confidence.High : Confidence.Medium,
            arguments:
            [
                new MessageArgument { Text = threads, EvidenceId = tableId ?? stackIds[0] },
                new MessageArgument { Text = string.Join("; ", waits), EvidenceId = chainIds.FirstOrDefault() ?? stackIds[0] },
            ],
            subjects:
            [
                .. waiters.Select(static t => Subject.Thread(t.ManagedThreadId)),
                .. types.Select(Subject.Type),
                .. context.CallerSubjects(waiters).Concat(signals.SelectMany(static s => new[] { Subject.Method(s.GivenBy), Subject.Field(s.Field) })).Distinct(),
            ],
            evidenceIds: [.. tableId is null ? Array.Empty<string>() : [tableId], .. stackIds, .. chainIds, .. notReadIds],
            messageFormat: forGood ? Circle : CircleUnlessEnded,
            doubt: signals.Length > 0 ? "Who gives a signal is read from the code that names its field; code that has the event in another way could give it too."
                : forGood ? null
                : "One of the waits has, or may have, a timeout or a cancellation token, which would end it.");
    }

    /// <summary>One wait of a cycle, as its message says it.</summary>
    private static string Describe(ThreadWait wait)
    {
        string on = RuleSupport.Id(wait.On);
        string what = wait.Kind switch
        {
            WaitKind.Lock => $"the lock on {wait.Lock?.Type ?? ContendedLock.UnknownType} that thread {on} holds",
            WaitKind.ReaderWriterLock => $"a ReaderWriterLockSlim that thread {on} holds",
            WaitKind.WaitingWriter => $"a ReaderWriterLockSlim that lets thread {on} write first",
            WaitKind.Task when wait.Chain is [_, .., { Field: SynchronizationContexts.ParentField }] => $"a task that is not done before a child task that thread {on} runs",
            WaitKind.Task => wait.Chain.Count > 1 ? $"a task that continues one that thread {on} runs" : $"a task that thread {on} runs",
            WaitKind.Thread => $"thread {on} to end",
            WaitKind.CancellationCallback => $"a cancellation callback that thread {on} runs",
            WaitKind.Signal => $"the signal of {wait.Signal!.Field}, which only {wait.Signal.GivenBy} gives, on thread {on}",
            WaitKind.StaticConstructor => $"the static constructor of {wait.Initialized?.DisplayName}, which thread {on} runs",
            _ => throw new UnreachableException(),
        };
        return $"thread {RuleSupport.Id(wait.Waiter)} waits for {what}";
    }

    private static ObjectPathEvidence DescribeChain(ThreadWait wait)
    {
        // Without the threads, so that the same defect has the same signature in another dump.
        var root = new PathRoot { Kind = RootKind.Stack, Name = "task that a thread runs" };
        List<PathStep> steps = [.. wait.Chain.Select(static link => new PathStep { Address = Hex.Address(link.Object.Address), Type = link.Object.Type?.DisplayName ?? "?", Field = link.Field })];
        return new ObjectPathEvidence
        {
            Title = $"From the task that thread {RuleSupport.Id(wait.On)} runs to the task that thread {RuleSupport.Id(wait.Waiter)} waits for",
            Root = root with { Name = $"task that thread {RuleSupport.Id(wait.On)} runs" },
            Steps = steps,
            Signature = OwnerSignature.Compute(root, steps),
        };
    }

    /// <summary>
    /// The threads that others wait for, and that wait themselves for a signal or for another thread to end, but whose code
    /// neither the dump nor this machine has, so whether they are in a deadlock is not known: as sentences for a message and
    /// as evidence.
    /// </summary>
    private static string[] WaitsNotRead(RuleContext context, out string sentences)
    {
        (string Sentence, string Id)[] notRead =
        [
            .. NotRead(context, context.Waits.SignalsNotRead, "signals-not-checked", static one => one ? "waits for a signal" : "wait for signals",
                static one => $"whether only a thread that waits for {(one ? "it" : "one of them")} can give {(one ? "the signal" : "its signal")}"),
            .. NotRead(context, context.Waits.JoinsNotRead, "joins-not-checked", static one => one ? "waits for another thread to end" : "wait for other threads to end",
                static one => one ? "which one that is" : "which ones those are"),
        ];
        sentences = string.Concat(notRead.Select(static n => n.Sentence));
        return [.. notRead.Select(static n => n.Id)];
    }

    private static IEnumerable<(string Sentence, string Id)> NotRead(
        RuleContext context, IReadOnlyList<(ClrThread Thread, string File)> waiting, string name, Func<bool, string> wait, Func<bool, string> shown)
    {
        if (waiting.Count == 0)
        {
            yield break;
        }

        bool one = waiting.Count == 1;
        string threads = $"{(one ? "Thread" : "Threads")} {RuleSupport.Threads(waiting.Select(static s => s.Thread))} {wait(one)}";
        string why = $"neither the dump nor this machine has the code of {RuleSupport.List([.. waiting.Select(static s => s.File).Distinct()])}, which would show {shown(one)}";
        yield return ($" {threads}, but {why}.", context.AddEvidence(new CounterEvidence
        {
            Title = $"{threads}, and a deadlock through {(one ? "it" : "them")} is not reported: {why}",
            Name = name,
            Value = waiting.Count,
            Unit = CounterUnit.Count,
        }));
    }

    private static RuledOut RuleOut(RuleContext context, LockTable locks)
    {
        int waiters = locks.Locks.Sum(l => l.Waiters.Count);
        int others = context.Waits.All.Where(static w => w.Kind != WaitKind.Lock).Select(static w => w.Waiter.Address).Distinct().Count();
        string? notable = null;
        string reason = (waiters, others, locks.UnknownWaiters.Count) switch
        {
            (0, > 0, _) => $"{RuleSupport.Count(others, "thread waits", "threads wait")} for another thread, but following each wait to the thread it is for never comes back to the same thread.",
            (0, _, 0) => "No thread waits for a lock, so no threads are deadlocked on locks.",
            (0, _, _) => "No thread waits for a lock that could be identified.",
            _ => WhyNoCycle(context, locks, waiters, out notable),
        };
        reason += RuleSupport.UnidentifiedLockWaits(locks, more: waiters > 0);

        if (locks.Locks.Count == 0)
        {
            return new RuledOut(reason) { Notable = notable, RestsOnObjects = notable is not null };
        }

        string tableId = context.AddEvidence(new LockTableEvidence
        {
            Title = RuleSupport.Count(locks.Locks.Count, "lock that threads wait for", "locks that threads wait for"),
            Locks = [.. locks.Locks.Select(l => l.ToEntry())],
        });
        return new RuledOut(reason) { Notable = notable, RestsOnObjects = notable is not null, EvidenceIds = [tableId] };
    }

    /// <summary>
    /// Why the waits are no deadlock, without the word "cycle", which reads to many as contradicting the waits it counts:
    /// each chain of waits, from a waiter to the owner of its lock and on, ends at a thread that waits for no lock.
    /// <paramref name="notable"/> says that the threads can be deadlocked all the same, when such a thread waits for
    /// something else.
    /// </summary>
    private static string WhyNoCycle(RuleContext context, LockTable locks, int waiters, out string? notable)
    {
        notable = null;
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
            int more = endsThatWait.Count - MaxWaitsInMessage;
            string held = RuleSupport.List(
            [
                .. endsThatWait.Take(MaxWaitsInMessage).Select(static e => string.Create(CultureInfo.InvariantCulture, $"thread {e.Key}, which itself waits for {e.Value}")),
                .. more > 0 ? [RuleSupport.Count(more, "more thread that waits", "more threads that wait")] : Array.Empty<string>(),
            ]);
            notable = $"{waiting} for a lock, and the waits lead to {held}: if what ends that wait needs one of the locks, the threads are deadlocked.";
            return $"{waiting} for a lock, and no circle of locks holds them, but the waits lead to {held}. The dump does not show that what ends that wait needs one of the locks; if it does, the threads are deadlocked.";
        }

        string holders = ends.Count == 1
            ? string.Create(CultureInfo.InvariantCulture, $"thread {ends.Min}, which does not wait for a lock")
            : $"threads {RuleSupport.Threads(ends)}, which do not wait for a lock";
        string resume = waiters == 1 ? "it continues" : "they continue";
        return (chained, locks.Locks.Count) switch
        {
            (false, 1) => $"{waiting} for a lock held by {holders}, so {resume} once the lock is released.",
            (false, _) => $"{waiting} for locks held by {holders}, so {resume} once the locks are released.",
            _ => $"{waiting} for locks, and each chain of waits, from a thread to the owner of the lock it waits for, ends at {holders}, so {resume} once the locks are released.",
        };
    }
}
