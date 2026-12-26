// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Modules;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>DM0010: async calls that wait for a task that nothing but hung calls can reach, so they wait forever.</summary>
/// <param name="maxWaitingObjects">
/// How many objects the waits of all tasks may hold together. Each task's wait is followed from the task, and the waits
/// of many tasks can share the calls above them, so this bounds the walk when they share a large tree of calls.
/// </param>
/// <param name="maxFindings">How many findings the rule reports; it says how many more it left out.</param>
internal sealed class AsyncHangRule(int maxWaitingObjects = AsyncHangRule.MaxWaitingObjects, int maxFindings = AsyncHangRule.MaxFindings) : IRule
{
    private const int MaxWaitingObjects = 1_000_000;

    // Each finding is another method that awaits, so another place in the code to look at: a limit of five would leave a lock
    // that was never released behind five methods with more calls.
    private const int MaxFindings = 20;

    private const int CancellationInterval = 4096;

    // How many roots to search from for the path to a hung call of a method: each search can visit a million objects.
    private const int MaxPathRoots = 2;

    // What holds the continuations of a task that has more than one.
    private const string ContinuationList = "System.Collections.Generic.List<System.Object>";
    private const string ObjectArray = "System.Object[]";

    private static readonly CompositeFormat CompletionSourceCalls =
        CompositeFormat.Parse("{0} of {1} wait forever: each awaits the task of a TaskCompletionSource that nothing but hung calls can reach.");

    private static readonly CompositeFormat CompletionSourceCall =
        CompositeFormat.Parse("{0} of {1} waits forever: it awaits the task of a TaskCompletionSource that nothing but hung calls can reach.");

    private static readonly CompositeFormat SemaphoreCalls =
        CompositeFormat.Parse("{0} of {1} wait forever: each awaits a SemaphoreSlim that nothing but hung calls can reach.");

    private static readonly CompositeFormat SemaphoreCall =
        CompositeFormat.Parse("{0} of {1} waits forever: it awaits a SemaphoreSlim that nothing but hung calls can reach.");

    private static readonly CompositeFormat NeverStartedCalls =
        CompositeFormat.Parse("{0} of {1} wait forever: each awaits a task that was never started, which nothing but hung calls can reach.");

    private static readonly CompositeFormat NeverStartedCall =
        CompositeFormat.Parse("{0} of {1} waits forever: it awaits a task that was never started, which nothing but hung calls can reach.");

    private static readonly CompositeFormat ValueTaskSourceCalls =
        CompositeFormat.Parse("{0} of {1} wait forever: each awaits a ValueTask whose source nothing but hung calls can reach.");

    private static readonly CompositeFormat ValueTaskSourceCall =
        CompositeFormat.Parse("{0} of {1} waits forever: it awaits a ValueTask whose source nothing but hung calls can reach.");

    private static readonly CompositeFormat StaticSourceCalls =
        CompositeFormat.Parse("{0} of {1} may wait forever: each awaits the task of a TaskCompletionSource that only static fields of the program can reach, such as {2}.");

    private static readonly CompositeFormat StaticSourceCall =
        CompositeFormat.Parse("{0} of {1} may wait forever: it awaits the task of a TaskCompletionSource that only static fields of the program can reach, such as {2}.");

    private static readonly CompositeFormat UnnamedStaticSourceCalls =
        CompositeFormat.Parse("{0} of {1} may wait forever: each awaits the task of a TaskCompletionSource that only static fields of the program can reach.");

    private static readonly CompositeFormat UnnamedStaticSourceCall =
        CompositeFormat.Parse("{0} of {1} may wait forever: it awaits the task of a TaskCompletionSource that only static fields of the program can reach.");

    private static readonly CompositeFormat UnheldLockCalls =
        CompositeFormat.Parse("{0} of {1} may wait forever: each awaits the lock {2}, a SemaphoreSlim that no call or thread that can still run holds.");

    private static readonly CompositeFormat UnheldLockCall =
        CompositeFormat.Parse("{0} of {1} may wait forever: it awaits the lock {2}, a SemaphoreSlim that no call or thread that can still run holds.");

    /// <summary>
    /// How many calls of the program must await one completion source that only the program's static fields can reach
    /// before the rule reports them: a few calls that wait for a signal, such as for the program to stop, are common.
    /// </summary>
    internal const int MinCallsOnStaticSource = 10;

    /// <summary>
    /// How many calls of the program must await one <c>SemaphoreSlim</c> that nothing holds before the rule reports them:
    /// one call is what a lock looks like that a pause holds across calls by design, until a resume.
    /// </summary>
    internal const int MinCallsOnUnheldLock = 2;

    /// <summary>
    /// How many calls of one method must wait for a kind of task before the rule tells of them although something can
    /// still complete it: that many callers behind one limit are why a service looks hung.
    /// </summary>
    private const int NotableCalls = 50;

    // How many waits of one SemaphoreSlim the rule reads, and how many steps it follows through the state machines,
    // delegates and closures of a call or a frame to the objects that its code uses.
    private const int MaxLockWaits = 1_000_000;
    private const int MaxCodeSteps = 3;

    private readonly int _maxWaitingObjects = maxWaitingObjects >= 0 ? maxWaitingObjects : throw new ArgumentOutOfRangeException(nameof(maxWaitingObjects));
    private readonly int _maxFindings = maxFindings > 0 ? maxFindings : throw new ArgumentOutOfRangeException(nameof(maxFindings));

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0010",
        Title = "Async hang",
        Problem = "async-hang",
        Cost = RuleCost.Heap,
        HeapAccess = HeapAccess.Objects,
        Libraries =
        [
            "Microsoft.AspNetCore.dll",
            "Microsoft.AspNetCore.Routing.dll",
            "Microsoft.AspNetCore.Server.Kestrel.Core.dll",
            "Microsoft.Extensions.DependencyInjection.dll",
            "Microsoft.Extensions.Hosting.dll",
            "System.Reactive.dll",
        ],
        Description =
            "Reports async methods of the program whose calls wait forever: each awaits, directly or through the "
            + "calls it awaits, a task that nothing but hung calls can reach, so no code can complete it. Such a task is "
            + "the task of a TaskCompletionSource, or a SemaphoreSlim wait, that was dropped or that only hung calls "
            + "hold, as when a table of pending calls forgets a call without completing it; or a task that was created "
            + "but never started; or a ValueTask of a source that was dropped, such as a read of a channel whose writer is "
            + "gone. Calls that await each other in a circle, or a call that awaits its own task, wait forever whatever "
            + "references their tasks, and are reported too. Code that can still run, through a root, a weak or dependent handle, or an object that "
            + "waits for its finalizer, and calls whose wait can end, may complete such a task, so their waits are not "
            + "reported. Only calls that are still referenced count. Task.WhenAny, WaitAsync and a cancellation token end "
            + "a wait on their own, and Task.Delay(Timeout.Infinite) waits forever by design, so these are not reported. "
            + $"When {MinCallsOnStaticSource} or more calls await one TaskCompletionSource that only static fields of the "
            + "program can reach, and no thread that can run again, handle, timer or call that can resume references it, "
            + "they are reported "
            + "with low confidence: they wait forever unless code reads such a field and completes it, which a dump cannot "
            + $"show. When {MinCallsOnUnheldLock} or more calls of the program await a SemaphoreSlim that callers have taken "
            + "whole, that an object the calls use holds in a field, and that their code releases through that field, as a "
            + "lock is used, and no pending call or thread that can still run references the semaphore or that object, "
            + "except those that wait for it, they are reported with medium confidence: code that reaches the lock through "
            + "a static field can still release it, which a dump cannot show either. Calls that wait to write to a full channel "
            + "are reported with medium confidence too, when no pending call, thread or timer that can still run references the "
            + "channel or its reader, directly or through a few objects; when a static field holds the channel, or the program "
            + "has a service provider, only if a task that one of the objects on the way holds is over, such as that of the call "
            + "that read it. Calls that wait for a connection of an HTTP handler are reported with medium confidence when every connection "
            + "that the handler allows to one server is held by a response that no pending call, thread or timer that can still run "
            + "references, directly or through a few objects: only reading or disposing it gives the connection back. Calls and threads "
            + "that wait for a process to end are reported with low confidence when the program redirected the output of the process and "
            + "never asked for it: a process that fills the pipe stops until something reads it. Calls that wait for a Dataflow block "
            + "whose first item every linked block declined, and calls that read an answer while the question is still in a StreamWriter that "
            + "nothing flushed, are reported with medium confidence. A call that the host of a hosted service waits for before it signals ApplicationStarted, and that itself "
            + "awaits a task which a callback of ApplicationStarted completes, or a Task.Delay with that token, keeps the application from "
            + "starting: with high confidence when nothing but the signal completes the task, else with medium. One finding per method and kind of task "
            + $"it waits for, at most {MaxFindings} findings.",
        MessageFormat = CompletionSourceCalls,
        OtherMessageFormats =
        [
            CompletionSourceCall, SemaphoreCalls, SemaphoreCall, NeverStartedCalls, NeverStartedCall, ValueTaskSourceCalls, ValueTaskSourceCall,
            StaticSourceCalls, StaticSourceCall, UnnamedStaticSourceCalls, UnnamedStaticSourceCall, UnheldLockCalls, UnheldLockCall,
            UnreadChannel.Calls, UnreadChannel.OneCall, UnreadChannel.CallsAndEnd, UnreadChannel.OneCallAndEnd,
            HeldConnections.Calls, HeldConnections.OneCall, HeldConnections.TimedCalls, HeldConnections.OneTimedCall,
            UnreadChildren.ManyCalls, UnreadChildren.OneCall, UnreadChildren.ManyThreads, UnreadChildren.OneThread,
            AsyncCircle.EachOther, AsyncCircle.EachOtherAndMore, AsyncCircle.Itself, AsyncCircle.ItselfAndMore, AsyncCircle.Themselves, AsyncCircle.ThemselvesAndMore,
            StartWait.Of, StartWait.Itself, EndlessWaits.ManyBehindItem, EndlessWaits.OneBehindItem, EndlessWaits.ManyUnsent, EndlessWaits.OneUnsent,
        ],
    };

    private enum WaitKind
    {
        CompletionSource,
        Semaphore,
        NeverStarted,

        /// <summary>The source of a <c>ValueTask</c> that no task stands behind.</summary>
        ValueTaskSource,
    }

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.IsNetFramework)
        {
            return RuleContext.RuntimeNotSupported(".NET Framework resumes async methods through MoveNextRunner objects, which this check does not follow, so an async hang is not ruled out.");
        }

        // A completion source referenced from memory the dump lacks would look unreferenced.
        if (context.HeapShortfall(HeapAccess.Objects) is { } shortfall)
        {
            return shortfall;
        }

        HeapGraph heap = context.Heap;
        using var references = new References(context, cancellationToken);
        int budget = _maxWaitingObjects;
        List<AsyncCircle> circles = AsyncCircle.Find(context, ref budget, cancellationToken);
        (List<PendingWait> waits, int unnamed, int pastLimit) = Waits(context, budget, cancellationToken);

        // A call that runtime async runs can be of a method that the dump does not name, and a wait that is not followed
        // whole could look like one that something else can end.
        string[] notFollowedIds = NotFollowed(context, unnamed, pastLimit, out string notFollowed);
        List<List<AsyncCircle>> circleGroups = AsyncCircle.Groups(circles);
        StartWaits starts = StartWait.Find(context, cancellationToken);
        List<List<StartWait>> startGroups = StartWait.Groups(starts.Found);
        List<Func<string[], Finding>> endless = EndlessWaits.Find(context, budget, () => references.Holders, cancellationToken);
        if (waits.Count == 0 && endless.Count == 0 && circleGroups.Count == 0 && startGroups.Count == 0 && UnreadChildren.Find(context, NoWaits).Count == 0)
        {
            string calls = pastLimit > 0 ? "No async call that the rule followed" : "No async call of the program";
            return new RuledOut($"{calls} awaits a task that waits for its completion source, a semaphore or to be started, or the source of a ValueTask.{notFollowed}")
            {
                EvidenceIds = notFollowedIds,
            };
        }

        HashSet<ulong> inCircles = [.. circles.SelectMany(static c => c.Objects)];
        Marking marking = WaitsThatCanEnd(context.Runtime, heap, waits, inCircles, skipRoot: null, cancellationToken);
        HashSet<ulong> forTheStart = [.. starts.Found.Select(static w => w.Task.Address)];
        List<WaitGroup> groups = Groups(marking.Hung.Where(w => !forTheStart.Contains(w.Task.Address)));
        List<SleepCheck> sleeps = [];
        HashSet<string>? quietStacks = null;
        MayStillEnd found = WhereQuiet(QuietStacks);
        List<CausalLink> links = [];

        // What may still end, after what cannot: each gets the evidence of what the dump leaves open.
        List<Func<string[], Finding>> open =
        [
            .. endless,
            .. LockGroups(found.Unheld).Select(g => (Func<string[], Finding>)(ids => ReportUnheldLock(context, heap, marking, g, ids, cancellationToken))),
            .. UnreadChannel.Groups(found.Unread).Select(g => (Func<string[], Finding>)(ids => UnreadChannel.Report(context, g, ids, links))),
            .. HeldConnections.Groups(found.Connections).Select(g => (Func<string[], Finding>)(ids => HeldConnections.Report(context, g, references.Holders, ids))),
            .. found.StaticGroups.Select(g => (Func<string[], Finding>)(ids => ReportStaticSource(context, heap, marking, g.Method, g.Calls, ids, cancellationToken))),
            .. UnreadChildren.Find(context, NotHung(waits, WaitKind.CompletionSource, marking)).Select(g => (Func<string[], Finding>)(ids => g.Report(context, ids))),
        ];
        string[] waitsNotCheckedIds =
        [
            .. StartsNotChecked(context, starts, waits, marking, out string startsNotChecked),
            .. LocksNotChecked(context, found.UncheckedLocks, out string locksNotChecked),
            .. SourcesNotChecked(context, marking.Undecided, out string sourcesNotChecked),
            .. UnreadChannel.NotReported(context, found.LookedUp, out string channelsNotReported),
        ];
        if (circleGroups.Count == 0 && startGroups.Count == 0 && groups.Count == 0 && open.Count == 0)
        {
            string[] notCheckedIds = SleepsNotChecked(context, sleeps, out string notChecked);
            string[] evidenceIds = [.. notFollowedIds, .. notCheckedIds, .. waitsNotCheckedIds];
            string notes = notFollowed + notChecked + sourcesNotChecked + channelsNotReported;

            // These wait for good unless code that could not be read says otherwise, such as that of a thread that may sleep
            // for good with what completes them on its stack.
            if (startsNotChecked.Length + locksNotChecked.Length > 0 || (notChecked.Length > 0 && WhereQuiet(() => [.. QuietStacks(), .. sleeps.Where(static s => s.ForGood is null).Select(static s => HeapGraph.StackRootName(s.ThreadId))]).Any))
            {
                return new Inconclusive(OutcomeReason.ImageNotFound, $"{startsNotChecked}{locksNotChecked}{notChecked}{notFollowed}{sourcesNotChecked}{channelsNotReported}".TrimStart()) { EvidenceIds = evidenceIds };
            }

            string canEnd = waits.Count == 1
                ? "1 task that an async call of the program awaits can still be completed: something that does not wait for it can reach it."
                : $"{Count(waits.Count)} tasks that async calls of the program await can still be completed: something that does not wait for them can reach them.";

            // A server's idle connections wait for the source of a ValueTask, that of their socket's next read.
            WaitGroup? many = Groups(waits.Where(static w => w.Kind != WaitKind.ValueTaskSource)) is [{ Calls.Count: >= NotableCalls } largest, ..] ? largest : null;
            string? notable = many is null ? null : $"{Count(many.Calls.Count)} async calls of {many.Method} wait, each for {Awaited(many.Kind)}.";
            return new RuledOut($"{(notable is null ? "" : $"{notable} ")}{canEnd}{notes}")
            {
                Notable = notable,
                EvidenceIds = evidenceIds,
                Subjects = many is null ? [] : [Subject.Method(many.Method)],
            };
        }

        string[] leftOutIds = LeftOut(context, circleGroups.Count + startGroups.Count + groups.Count + open.Count);
        string[] caveatIds = [.. notFollowedIds, .. waitsNotCheckedIds, .. leftOutIds];

        // No stack matters to a circle or to a start that waits for itself. Only the findings on what may still end cite the
        // threads that sleep, and they come after the others.
        int others = _maxFindings - Math.Min(circleGroups.Count + startGroups.Count, _maxFindings);
        string[] reachableIds = others > 0 && groups.Count + open.Count > 0 ? [.. StackGapEvidence(context, heap), .. caveatIds] : [];
        bool citesSleeps = groups.Count < others && open.Count > 0;
        string[] sleepIds = citesSleeps ? [.. SleepEvidence.ReadOutsideTheDump(context, sleeps), .. SleepsNotChecked(context, sleeps, out _)] : [];
        Confidence confidence = GivenStackGaps(Confidence.High, heap.UnscannedStacks);
        return new Detected(
        [
            .. circleGroups.Take(_maxFindings).Select(g => AsyncCircle.Report(context, g, references.Holders, caveatIds)),
            .. startGroups.Take(_maxFindings - circleGroups.Count).Select(g => StartWait.Report(context, g, references.Holders, caveatIds)),
            .. groups.Take(others).Select(g => Report(context, heap, marking, g.Method, g.Kind, g.Calls, reachableIds, confidence, cancellationToken)),
            .. open.Take(others - groups.Count).Select(report => report([.. reachableIds, .. sleepIds])),
        ])
        {
            Links = links,
        };

        // The stacks that cannot hold or complete anything, read once, when a check needs them.
        HashSet<string> QuietStacks() => quietStacks ??= StacksThatRunNoCode(context, sleeps);

        // What may still end, were some stacks of threads that cannot hold or complete anything.
        MayStillEnd WhereQuiet(Func<HashSet<string>> quiet)
        {
            (List<UnheldLock> unheld, List<UncheckedLock> uncheckedLocks) = UnheldLocks(context, heap, waits, inCircles, marking, quiet, cancellationToken);
            (List<UnreadChannel> unread, List<UnreadChannel> lookedUp) = UnreadChannels(context, waits, inCircles, marking, unheld, quiet, references, cancellationToken);
            List<WaitGroup> staticGroups = Groups(OnlyStaticFieldsReach(context, heap, waits, inCircles, marking, quiet, MinCallsOnStaticSource, cancellationToken, out _));
            return new MayStillEnd(unheld, uncheckedLocks, unread, lookedUp, staticGroups, HeldBy(context, waits, inCircles, marking, unheld, quiet, references, cancellationToken));
        }
    }

    /// <summary>
    /// The live tasks, and sources of a <c>ValueTask</c>, that calls of the program's async methods wait for and that only
    /// one party can complete, each with what waits for it; and how many more only calls wait for whose methods the dump
    /// does not name, and how many were not followed because the objects that wait went past
    /// <paramref name="budget"/>.
    /// </summary>
    private static (List<PendingWait> Waits, int Unnamed, int PastLimit) Waits(RuleContext context, int budget, CancellationToken cancellationToken)
    {
        HeapGraph heap = context.Heap;
        ValueTaskWaits valueTasks = context.ValueTaskWaits;
        List<PendingWait> waits = [];
        int unnamed = 0;
        int pastLimit = 0;
        foreach (ClrObject task in context.Instances.Of(InstanceKind.Task))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (heap.IsLive(task.Address) && LeafKind(task) is { } kind)
            {
                Add(task, kind, isPending: true);
            }
        }

        // An async method that returns a ValueTask is a source too, but what it waits for in turn is what its callers wait for.
        foreach (ClrObject source in valueTasks.Sources.Where(static s => !ValueTaskWaits.IsAsyncMethod(s)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Add(source, WaitKind.ValueTaskSource, valueTasks.IsPending(source));
        }

        return (waits, unnamed, pastLimit);

        void Add(ClrObject awaited, WaitKind kind, bool isPending)
        {
            if (Chain(awaited, context.RuntimeAsync, valueTasks, ref budget, cancellationToken) is not { } chain)
            {
                pastLimit++;
            }
            else if (chain.Calls.Count > 0)
            {
                waits.Add(new PendingWait(awaited, kind, isPending, chain));
            }
            else if (chain.Unnamed)
            {
                unnamed++;
            }
        }
    }

    /// <summary>The full channels that calls wait to write to and that nothing which can still run reads, and those of them that are not reported.</summary>
    private static (List<UnreadChannel> Unread, List<UnreadChannel> Open) UnreadChannels(
        RuleContext context, List<PendingWait> waits, HashSet<ulong> inCircles, Marking marking, List<UnheldLock> unheld, Func<HashSet<string>> quietStacks, References references, CancellationToken cancellationToken)
    {
        return UnreadChannel.Find(context, NotHung(waits, WaitKind.ValueTaskSource, marking), CannotRun(inCircles, marking, unheld), quietStacks, () => references.Holders, cancellationToken);
    }

    /// <summary>The HTTP connections that calls wait for and that nothing which can still run gives back.</summary>
    private static List<HeldConnections> HeldBy(
        RuleContext context, List<PendingWait> waits, HashSet<ulong> inCircles, Marking marking, List<UnheldLock> unheld, Func<HashSet<string>> quietStacks, References references, CancellationToken cancellationToken) =>
        HeldConnections.Find(context, NotHung(waits, WaitKind.CompletionSource, marking), CannotRun(inCircles, marking, unheld), quietStacks, () => references.Holders, cancellationToken);

    private static readonly Dictionary<ulong, (ClrObject Task, WaitChain Chain)> NoWaits = [];

    // The waits of a kind that code which can still run reaches, by the task.
    private static Dictionary<ulong, (ClrObject Task, WaitChain Chain)> NotHung(List<PendingWait> waits, WaitKind kind, Marking marking)
    {
        HashSet<ulong> hung = [.. marking.Hung.Select(static w => w.Task.Address)];
        return waits.Where(w => w.Kind == kind && !hung.Contains(w.Task.Address)).ToDictionary(static w => w.Task.Address, static w => (w.Task, w.Chain));
    }

    private static HashSet<ulong> CannotRun(HashSet<ulong> inCircles, Marking marking, List<UnheldLock> unheld) =>
        [.. inCircles, .. marking.Hung.Concat(unheld.SelectMany(static l => l.Candidate.Waits)).SelectMany(static w => w.Chain.Objects)];

    /// <summary>
    /// What the checks of this rule make of every wait, whether or not the rule would report it: for each task that calls
    /// wait for and that only one party can complete, or source of a <c>ValueTask</c>, whether code that does not wait can
    /// still complete it and what reaches it; and for each live object that waits for one, the state machine boxes of
    /// async calls and the continuations of runtime-async ones among them, whether it can still go on. A call that waits
    /// for several tasks, as through <c>Task.WhenAll</c>, goes on only when all of them complete, so the gravest verdict of
    /// its tasks is its own. The verdicts are the rule's, without its limit on findings: a source that only static fields
    /// reach is suspect only when many calls share it, as a gate that never opens; one call's own source in a static table,
    /// such as a reply still expected, can end. Null on .NET Framework, whose async calls resume through objects the checks
    /// do not follow, and when the dump lacks objects a task could be reached through.
    /// </summary>
    internal static AsyncWaitVerdicts? Classify(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.IsNetFramework || context.HeapShortfall(HeapAccess.Objects) is not null)
        {
            return null;
        }

        HeapGraph heap = context.Heap;
        using var references = new References(context, cancellationToken);
        int budget = MaxWaitingObjects;
        List<AsyncCircle> circles = AsyncCircle.Find(context, ref budget, cancellationToken);
        (List<PendingWait> waits, int unnamed, int pastLimit) = Waits(context, budget, cancellationToken);
        HashSet<ulong> inCircles = [.. circles.SelectMany(static c => c.Objects)];
        Dictionary<ulong, AsyncChainWait> tasks = circles
            .SelectMany(static c => c.Tasks)
            .ToDictionary(static t => t.Address, static _ => new AsyncChainWait { Kind = AsyncWaitKind.Circle, Verdict = AsyncWaitVerdict.Hung, ReachedFrom = null, Field = null });
        Dictionary<ulong, AsyncWaitVerdict> waiting = inCircles.ToDictionary(static o => o, static _ => AsyncWaitVerdict.Hung);
        StartWaits starts = StartWait.Find(context, cancellationToken);
        foreach (StartWait wait in starts.Found.Where(w => w.NeverEnds(context, () => references.Holders)))
        {
            tasks[wait.Task.Address] = new AsyncChainWait { Kind = AsyncWaitKind.ApplicationStart, Verdict = AsyncWaitVerdict.Hung, ReachedFrom = null, Field = null };
            foreach (ulong waiter in Chain(wait.Task, context.RuntimeAsync, context.ValueTaskWaits, ref budget, cancellationToken)?.Objects ?? [])
            {
                waiting[waiter] = AsyncWaitVerdict.Hung;
            }
        }

        if (waits.Count == 0)
        {
            return new AsyncWaitVerdicts(tasks, waiting, unnamed, pastLimit);
        }

        Marking marking = WaitsThatCanEnd(context.Runtime, heap, waits, inCircles, skipRoot: null, cancellationToken);
        List<SleepCheck> sleeps = [];
        HashSet<string>? quietStacks = null;
        (List<UnheldLock> unheld, List<UncheckedLock> unread) = UnheldLocks(context, heap, waits, inCircles, marking, QuietStacks, cancellationToken);
        (List<UnreadChannel> unreadChannels, _) = UnreadChannels(context, waits, inCircles, marking, unheld, QuietStacks, references, cancellationToken);
        List<PendingWait> staticOnly = OnlyStaticFieldsReach(context, heap, waits, inCircles, marking, QuietStacks, MinCallsOnStaticSource, cancellationToken, out Marking? withoutStatics);

        foreach (PendingWait wait in marking.Hung)
        {
            tasks.TryAdd(wait.Task.Address, Verdict(wait, AsyncWaitVerdict.Hung, from: null, field: null));
        }

        foreach (UnheldLock held in unheld)
        {
            foreach (PendingWait wait in held.Candidate.Waits)
            {
                tasks.TryAdd(wait.Task.Address, Verdict(wait, AsyncWaitVerdict.UnheldLock, from: null, held.Candidate.Field));
            }
        }

        foreach (UnreadChannel channel in unreadChannels)
        {
            foreach ((ClrObject write, _) in channel.Waits)
            {
                tasks.TryAdd(write.Address, new AsyncChainWait { Kind = AsyncWaitKind.ValueTaskSource, Verdict = AsyncWaitVerdict.UnreadChannel, ReachedFrom = null, Field = channel.Field });
            }
        }

        // The static field, when one is the first root that reaches the task; a stale word on a quiet stack may be first.
        foreach (PendingWait wait in staticOnly)
        {
            HeapRoot? field = marking.TasksReachedFrom.GetValueOrDefault(wait.Task.Address) is { Kind: RootKind.StaticField } root ? root : null;
            tasks.TryAdd(wait.Task.Address, Verdict(wait, AsyncWaitVerdict.OnlyStaticFields, field, field: null));
        }

        foreach (UncheckedLock notRead in unread)
        {
            foreach (PendingWait wait in notRead.Candidate.Waits)
            {
                tasks.TryAdd(wait.Task.Address, Verdict(wait, AsyncWaitVerdict.NotChecked, from: null, notRead.Candidate.Field));
            }
        }

        HashSet<ulong> undecided = [.. starts.NotChecked(context, NotHung(waits, WaitKind.CompletionSource, marking).Values.Select(static w => w.Task)).Select(static t => t.Address)];
        foreach (PendingWait wait in marking.Undecided.Concat(waits.Where(w => undecided.Contains(w.Task.Address))))
        {
            tasks.TryAdd(wait.Task.Address, Verdict(wait, AsyncWaitVerdict.NotChecked, from: null, field: null));
        }

        // What else reaches a task than the program's static fields says best what can complete it.
        foreach (PendingWait wait in waits)
        {
            ulong task = wait.Task.Address;
            tasks.TryAdd(task, Verdict(wait, AsyncWaitVerdict.CanEnd, withoutStatics?.TasksReachedFrom.GetValueOrDefault(task) ?? marking.TasksReachedFrom.GetValueOrDefault(task), field: null));
            AsyncWaitVerdict verdict = tasks[task].Verdict;
            foreach (ulong waiter in wait.Chain.Objects)
            {
                ref AsyncWaitVerdict known = ref CollectionsMarshal.GetValueRefOrAddDefault(waiting, waiter, out bool exists);
                known = exists && known < verdict ? known : verdict;
            }
        }

        return new AsyncWaitVerdicts(tasks, waiting, unnamed, pastLimit);

        HashSet<string> QuietStacks() => quietStacks ??= StacksThatRunNoCode(context, sleeps);

        static AsyncChainWait Verdict(PendingWait wait, AsyncWaitVerdict verdict, HeapRoot? from, string? field) => new()
        {
            Kind = wait.Kind switch
            {
                WaitKind.CompletionSource => AsyncWaitKind.CompletionSource,
                WaitKind.Semaphore => AsyncWaitKind.Semaphore,
                WaitKind.NeverStarted => AsyncWaitKind.NeverStarted,
                WaitKind.ValueTaskSource => AsyncWaitKind.ValueTaskSource,
                _ => throw new UnreachableException(),
            },
            Verdict = verdict,
            ReachedFrom = from is null ? null : new PathRoot { Kind = from.Kind, Name = from.Name },
            Field = field,
        };
    }

    private static string Awaited(WaitKind kind) => kind switch
    {
        WaitKind.CompletionSource => "the task of a TaskCompletionSource",
        WaitKind.Semaphore => "a SemaphoreSlim",
        WaitKind.NeverStarted => "a task that was not started",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>The calls of each method that wait, by the kind of task they wait for, the method with the most calls first.</summary>
    private static List<WaitGroup> Groups(IEnumerable<PendingWait> waits) =>
        [
            .. waits
                .SelectMany(static w => w.Chain.Calls.Select(call => (Call: call, Wait: w)))
                .GroupBy(static c => (c.Call.Method, c.Wait.Kind))
                .Select(static g => new WaitGroup(g.Key.Method, g.Key.Kind, [.. g.DistinctBy(static c => c.Call.Address)]))
                .OrderByDescending(static g => g.Calls.Count)
                .ThenBy(static g => g.Method, StringComparer.Ordinal),
        ];

    /// <summary>
    /// The waits for a completion source that at least <paramref name="minCalls"/> calls of the program await, and that
    /// code can still complete only through the program's own static fields: marked again without them as roots, and
    /// without the stacks that <paramref name="quietStacks"/> gives (<see cref="StacksThatRunNoCode"/>), nothing reaches
    /// their tasks. A thread that runs code of the program, unless it sleeps for good, a handle, a timer, a work item, an
    /// event of .NET, such as <c>AppDomain.ProcessExit</c>, or a call that can resume, would reach them through a root of
    /// its own. <paramref name="withoutStatics"/> is that second marking, null when no wait was a candidate.
    /// </summary>
    private static List<PendingWait> OnlyStaticFieldsReach(
        RuleContext context,
        HeapGraph heap,
        List<PendingWait> waits,
        HashSet<ulong> inCircles,
        Marking marking,
        Func<HashSet<string>> quietStacks,
        int minCalls,
        CancellationToken cancellationToken,
        out Marking? withoutStatics)
    {
        withoutStatics = null;
        HashSet<ulong> hung = [.. marking.Hung.Select(static w => w.Task.Address)];
        List<PendingWait> candidates =
        [
            .. waits.Where(w => w.Kind == WaitKind.CompletionSource && w.Chain.Calls.Count >= minCalls && !hung.Contains(w.Task.Address)),
        ];
        if (candidates.Count == 0)
        {
            return [];
        }

        HashSet<string> idleStacks = quietStacks();
        withoutStatics = WaitsThatCanEnd(context.Runtime, heap, waits, inCircles, Skip, cancellationToken);
        HashSet<ulong> unreached = [.. withoutStatics.Hung.Select(static w => w.Task.Address)];
        return [.. candidates.Where(w => unreached.Contains(w.Task.Address))];

        bool Skip(HeapRoot root) => root.Kind switch
        {
            RootKind.StaticField => ClrTasks.IsProgramMethod(root.Name),
            RootKind.Stack => idleStacks.Contains(root.Name),
            _ => false,
        };
    }

    /// <summary>
    /// The stacks, by root name, of the threads that can neither complete a task nor release a lock that their frames
    /// hold. A thread that runs no code of the program, such as an idle thread-pool thread, cannot until it is given
    /// work, which reaches what it needs through a root of its own; a stale word on its stack would hide every call. Nor
    /// can a thread that sleeps for good, whatever its frames hold, as a program's main thread does in
    /// Thread.Sleep(Timeout.Infinite) under the frame that started the calls. Adds to <paramref name="sleeps"/> what the
    /// code of each thread in <c>Thread.Sleep</c> says about how long it sleeps.
    /// </summary>
    private static HashSet<string> StacksThatRunNoCode(RuleContext context, List<SleepCheck> sleeps)
    {
        HashSet<string> quiet =
        [
            .. context.Stacks.Groups
                .Where(static g => g.FrameCount == g.Frames.Count && !g.Frames.Any(static f => f.Kind == FrameKind.Managed && ClrTasks.IsProgramMethod(f.Name)))
                .SelectMany(static g => g.Threads)
                .Select(static t => HeapGraph.StackRootName(t.ManagedThreadId)),
        ];
        if (context.Session is not { } session)
        {
            return quiet;
        }

        // Threads that one method made sleep share what its code says.
        Dictionary<ulong, SleepCheck?> byCaller = [];
        foreach (ThreadActivity activity in context.Stacks.Activities)
        {
            if (activity is not { Blocking: Blocking.Sleep, Caller: { } caller })
            {
                continue;
            }

            if (!byCaller.TryGetValue(caller.MethodDesc, out SleepCheck? sleep))
            {
                byCaller[caller.MethodDesc] = sleep = activity.CheckSleep(session);
            }

            if (sleep is not null)
            {
                sleeps.Add(sleep with { ThreadId = activity.Thread.ManagedThreadId });
                if (sleep.ForGood is true)
                {
                    quiet.Add(HeapGraph.StackRootName(activity.Thread.ManagedThreadId));
                }
            }
        }

        return quiet;
    }

    /// <summary>
    /// The <c>SemaphoreSlim</c> locks that calls of the program wait for and that no call or thread that can still run
    /// holds, and those that would be reported but whose code could not be read. A lock qualifies when callers have
    /// taken it whole (its count is 0), when at least <see cref="MinCallsOnUnheldLock"/> calls await its waits, which
    /// code that can still run reaches (those that nothing but hung calls reach are hung), and when an object that the
    /// code of such a call uses holds it in a field. It is held when the code of a pending task reaches it or that
    /// object, unless the task waits for the lock itself or is hung; or when the stack of a thread does, unless the
    /// thread runs no code (<paramref name="quietStacks"/>) or waits for the lock in <c>SemaphoreSlim.Wait</c>: on a
    /// wait in its list, or on its own lock, when no more threads do so than the semaphore counts. An unheld lock is
    /// reported when the code of each method whose calls wait for it releases it through that field, as a lock is
    /// used; a semaphore that its waiters do not release is a signal, which code that has not run yet releases.
    /// </summary>
    private static (List<UnheldLock> Unheld, List<UncheckedLock> Unchecked) UnheldLocks(
        RuleContext context, HeapGraph heap, List<PendingWait> waits, HashSet<ulong> inCircles, Marking marking, Func<HashSet<string>> quietStacks, CancellationToken cancellationToken)
    {
        HashSet<ulong> hung = [.. marking.Hung.Select(static w => w.Task.Address)];
        Dictionary<ulong, PendingWait> lockWaits = waits
            .Where(w => w.Kind == WaitKind.Semaphore && !hung.Contains(w.Task.Address))
            .ToDictionary(static w => w.Task.Address);
        if (lockWaits.Count == 0)
        {
            return ([], []);
        }

        ClrHeap clrHeap = context.Runtime.Heap;
        List<LockCandidate> candidates = [];
        foreach (ClrObject semaphore in context.Instances.Of(InstanceKind.SemaphoreSlim))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!heap.IsLive(semaphore.Address) || SemaphoreWaiters.CurrentCount(semaphore) != 0)
            {
                continue;
            }

            HashSet<ulong> nodes = [.. SemaphoreWaiters.Waits(semaphore, MaxLockWaits).Select(static n => n.Address)];
            List<PendingWait> lockCalls = [.. nodes.Select(lockWaits.GetValueOrDefault).OfType<PendingWait>()];
            if (lockCalls.SelectMany(static w => w.Chain.Calls).DistinctBy(static c => c.Address).Count() >= MinCallsOnUnheldLock
                && OwnerField(clrHeap, heap, semaphore.Address, lockCalls) is { } field)
            {
                candidates.Add(new LockCandidate(semaphore, field, nodes, lockCalls));
            }
        }

        if (candidates.Count == 0)
        {
            return ([], []);
        }

        // Which candidate locks each object that code works on is, or holds.
        HashSet<ulong> locks = [.. candidates.Select(static c => c.Lock.Address)];
        Dictionary<ulong, ulong[]> locksOf = [];

        // The pending tasks that can still run whose code reaches each lock: a completed task no longer references its
        // state machine or delegate.
        HashSet<ulong> cannotRun = [.. marking.Hung.SelectMany(static w => w.Chain.Objects), .. inCircles];
        Dictionary<ulong, List<ulong>> tasksReaching = [];
        foreach (ClrObject task in context.Instances.Of(InstanceKind.Task))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (cannotRun.Contains(task.Address) || ClrTasks.State(task) is not { } state || (state & ClrTasks.Completed) != 0)
            {
                continue;
            }

            foreach (ulong reached in DataOfCode(clrHeap, [task, .. Continuations(context.RuntimeAsync.Of(task)?.Methods)]).SelectMany(LocksOf).Distinct())
            {
                (CollectionsMarshal.GetValueRefOrAddDefault(tasksReaching, reached, out _) ??= []).Add(task.Address);
            }
        }

        // The threads whose stacks reach each lock, refer to it, or refer to one of its waits.
        Dictionary<ulong, LockCandidate> byWait = [];
        foreach (LockCandidate candidate in candidates)
        {
            foreach (ulong node in candidate.Nodes)
            {
                byWait.TryAdd(node, candidate);
            }
        }

        HashSet<string> quiet = quietStacks();
        Dictionary<(ulong Lock, string Stack), StackTouch> touches = [];
        foreach (HeapRoot root in heap.RootReferences)
        {
            if (root.Kind != RootKind.Stack || quiet.Contains(root.Name))
            {
                continue;
            }

            if (byWait.TryGetValue(root.Object, out LockCandidate? waited))
            {
                CollectionsMarshal.GetValueRefOrAddDefault(touches, (waited.Lock.Address, root.Name), out _) |= StackTouch.Wait;
            }

            ClrObject obj = clrHeap.GetObject(root.Object);
            if (obj.Type is not { } type || ClrTasks.IsTask(type))
            {
                continue;
            }

            // The methods of a runtime-async call that runs again wait for the one that runs, and only its stack leads to them.
            IEnumerable<ulong> locksReached = ClrTasks.IsRuntimeAsyncContinuation(type) ? DataOfCode(clrHeap, [obj, .. Continuations(context.RuntimeAsync.MethodsFrom(obj))]).SelectMany(LocksOf).Distinct()
                : IsCode(obj, type) ? DataOfCode(clrHeap, [obj]).SelectMany(LocksOf).Distinct()
                : LocksOf(obj);
            foreach (ulong reached in locksReached)
            {
                CollectionsMarshal.GetValueRefOrAddDefault(touches, (reached, root.Name), out _) |= reached == root.Object ? StackTouch.Lock : StackTouch.Reaches;
            }
        }

        Dictionary<string, ThreadActivity> activities = context.Stacks.Activities.ToDictionary(static a => HeapGraph.StackRootName(a.Thread.ManagedThreadId));
        Dictionary<string, LockCheck> checks = [];
        List<UnheldLock> unheld = [];
        List<UncheckedLock> notChecked = [];
        foreach (LockCandidate candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            HashSet<ulong> waiting = [.. candidate.Waits.SelectMany(static w => w.Chain.Objects)];
            if (tasksReaching.GetValueOrDefault(candidate.Lock.Address)?.Exists(task => !waiting.Contains(task)) == true ||
                ThreadsWaiting(candidate, touches, activities) is not { } threads)
            {
                continue;
            }

            List<LockCheck> lockChecks = [];
            foreach (Call call in candidate.Waits.SelectMany(static w => w.Chain.Calls).DistinctBy(static c => c.Method))
            {
                string key = $"{call.Method} {candidate.Field}";
                if (!checks.TryGetValue(key, out LockCheck? check))
                {
                    checks[key] = check = CheckLock(context, clrHeap, call, candidate.OwnerField);
                }

                lockChecks.Add(check);
            }

            if (lockChecks.TrueForAll(static c => c.Releases == true))
            {
                unheld.Add(new UnheldLock(candidate, threads, lockChecks));
            }
            else if (!lockChecks.Exists(static c => c.Releases == false))
            {
                notChecked.Add(new UncheckedLock(candidate, [.. lockChecks.Where(static c => c.Releases is null)]));
            }
        }

        return (unheld, notChecked);

        static IEnumerable<ClrObject> Continuations(IEnumerable<SuspendedMethod>? methods) => methods?.Select(static m => m.Continuation) ?? [];

        ulong[] LocksOf(ClrObject data)
        {
            if (!locksOf.TryGetValue(data.Address, out ulong[]? found))
            {
                locksOf[data.Address] = found = locks.Contains(data.Address)
                    ? [data.Address]
                    : [.. data.EnumerateReferenceAddresses(carefully: true, considerDependantHandles: false).Where(locks.Contains).Distinct()];
            }

            return found;
        }
    }

    /// <summary>
    /// The managed IDs of the threads that wait for the lock in <c>SemaphoreSlim.Wait</c>; null when the stack of a
    /// thread that does not reaches the lock, so the thread may hold it. A thread waits for the lock when it blocks in
    /// <c>SemaphoreSlim.Wait</c> and its stack refers to a wait in the lock's list, which such a wait makes when the list
    /// is not empty, or else to the lock itself, which it waits on when the list is empty: then no more such threads can
    /// wait than the semaphore counts, and if more refer to it, which is which cannot be told.
    /// </summary>
    private static List<int>? ThreadsWaiting(
        LockCandidate candidate, Dictionary<(ulong Lock, string Stack), StackTouch> touches, Dictionary<string, ThreadActivity> activities)
    {
        List<int> waiting = [];
        List<int> onItsLock = [];
        foreach (((ulong lockAddress, string stack), StackTouch touch) in touches)
        {
            if (lockAddress != candidate.Lock.Address)
            {
                continue;
            }

            bool inWait = activities.TryGetValue(stack, out ThreadActivity? activity) && WaitsInSemaphore(activity);
            if (inWait && (touch & StackTouch.Wait) != 0)
            {
                waiting.Add(activity!.Thread.ManagedThreadId);
            }
            else if (inWait && (touch & StackTouch.Lock) != 0)
            {
                onItsLock.Add(activity!.Thread.ManagedThreadId);
            }
            else if ((touch & (StackTouch.Lock | StackTouch.Reaches)) != 0)
            {
                return null;
            }
        }

        return onItsLock.Count <= (SemaphoreWaiters.ThreadsWaiting(candidate.Lock) ?? 0) ? [.. waiting, .. onItsLock] : null;
    }

    /// <summary>Whether the thread blocks in <c>SemaphoreSlim.Wait</c>.</summary>
    private static bool WaitsInSemaphore(ThreadActivity activity) =>
        activity.IsBlocked && activity.Frames.Take(activity.CallerIndex).Any(static f => f.Method?.Type.DisplayName == SemaphoreWaiters.SemaphoreType);

    /// <summary>
    /// The field that holds the lock in an object that the code of a call that waits for it uses
    /// (<see cref="DataOfCode"/>); null when there is none, as for a lock in a static field or in a local.
    /// </summary>
    private static ClrInstanceField? OwnerField(ClrHeap clrHeap, HeapGraph heap, ulong lockAddress, List<PendingWait> waits)
    {
        foreach (Call call in waits.SelectMany(static w => w.Chain.Calls))
        {
            foreach (ClrObject data in DataOfCode(clrHeap, [clrHeap.GetObject(call.Address)]))
            {
                if (heap.FieldTo(data.Address, lockAddress) is { } field)
                {
                    return field;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The objects that the code of a call or a frame works on: those that <paramref name="start"/> references, and
    /// those that the state machines, delegates and closures among them reference, through at most
    /// <see cref="MaxCodeSteps"/> such steps; but not other tasks, which are calls of their own, nor other continuations
    /// of a runtime-async call, each of which keeps the locals of another method.
    /// </summary>
    private static IEnumerable<ClrObject> DataOfCode(ClrHeap heap, IReadOnlyCollection<ClrObject> start)
    {
        HashSet<ulong> seen = [.. start.Select(static c => c.Address)];
        List<ClrObject> code = [.. start];
        for (int step = 0; step < MaxCodeSteps && code.Count > 0; step++)
        {
            List<ClrObject> next = [];
            foreach (ClrObject current in code)
            {
                foreach (ulong reference in current.EnumerateReferenceAddresses(carefully: true, considerDependantHandles: false))
                {
                    if (!seen.Add(reference) || heap.GetObject(reference) is not { IsValid: true, Type: { } type } obj || ClrTasks.IsTask(type) || ClrTasks.IsRuntimeAsyncContinuation(type))
                    {
                        continue;
                    }

                    if (IsCode(obj, type))
                    {
                        next.Add(obj);
                    }
                    else
                    {
                        yield return obj;
                    }
                }
            }

            code = next;
        }
    }

    /// <summary>
    /// Whether an object is code that a call runs rather than data it works on: a delegate, or an object whose type name
    /// holds a type that the compiler nests in the type it compiles, whose name starts with <c>&lt;</c>: a closure, an
    /// async method's state machine of its own, or a box made for a state machine that is not a task, such as that of a
    /// pooled <c>ValueTask</c> builder.
    /// </summary>
    internal static bool IsCode(ClrObject obj, ClrType type) => obj.IsDelegate || type.DisplayName?.Contains("+<", StringComparison.Ordinal) == true;

    /// <summary>
    /// Whether the code of the async method that <paramref name="call"/> runs releases the lock through the field that
    /// holds it, read from the dump or, where the dump lacks it, from the same build of its module's file.
    /// </summary>
    private static LockCheck CheckLock(RuleContext context, ClrHeap heap, Call call, ClrInstanceField field)
    {
        if (context.Session is { } open && call.RuntimeAsyncMethod is { } method)
        {
            return Check(method.Type.Module, MethodBodyReader.Read(open, method).IL);
        }

        ClrType? machine = call.Awaiting != 0 ? heap.GetObjectType(call.Awaiting) : heap.GetObjectType(call.Address)?.GetFieldByName("StateMachine")?.Type;
        if (context.Session is not { } session || machine is null)
        {
            return new LockCheck(call.Method, null, Releases: null, FileSource: null);
        }

        // ClrMD lists no method whose native code it cannot describe, as when a heap dump lacks the code's GC information;
        // the module's metadata still defines MoveNext, and its IL needs no native code.
        MethodIL? il = machine.Methods.FirstOrDefault(static m => m.Name == "MoveNext") is { } moveNext
            ? MethodBodyReader.Read(session, moveNext).IL
            : MethodBodyReader.ReadDefined(session, machine, "MoveNext")?.IL;
        return Check(machine.Module, il);

        LockCheck Check(ClrModule module, MethodIL? il) => il is { MetadataSource: not null }
            ? new LockCheck(call.Method, module, SemaphoreWaiters.ReleasesField(il.Instructions, field.ContainingType.DisplayName ?? "", field.Name ?? ""), MethodBodyReader.ReadOutsideTheDump(il))
            : new LockCheck(call.Method, module, Releases: null, FileSource: null);
    }

    /// <summary>The calls of each method that wait for unheld locks of one field, the method with the most calls first.</summary>
    private static List<LockGroup> LockGroups(List<UnheldLock> locks) =>
        [
            .. locks
                .SelectMany(static l => l.Candidate.Waits.SelectMany(w => w.Chain.Calls.Select(call => (Call: call, Wait: w, Lock: l))))
                .GroupBy(static c => (c.Call.Method, c.Lock.Candidate.Field))
                .Select(static g => new LockGroup(g.Key.Method, g.Key.Field, [.. g.DistinctBy(static c => c.Call.Address)]))
                .OrderByDescending(static g => g.Calls.Count)
                .ThenBy(static g => g.Method, StringComparer.Ordinal),
        ];

    /// <summary>How many of <paramref name="findings"/> findings are past the rule's limit, as evidence; none when all fit.</summary>
    private string[] LeftOut(RuleContext context, int findings)
    {
        int leftOut = findings - _maxFindings;
        return leftOut <= 0
            ? []
            :
            [
                context.AddEvidence(new CounterEvidence
                {
                    Title = $"{(leftOut == 1 ? "1 more finding of this rule is" : $"{Count(leftOut)} more findings of this rule are")} left out: it reports at most {_maxFindings}",
                    Name = "findings-left-out",
                    Value = leftOut,
                    Unit = CounterUnit.Count,
                }),
            ];
    }

    /// <summary>
    /// The tasks that the start of the application waits for and that a callback of <c>ApplicationStarted</c> may be what
    /// completes, whose code neither the dump nor this machine has: as a sentence for a message and as evidence.
    /// </summary>
    private static string[] StartsNotChecked(RuleContext context, StartWaits starts, List<PendingWait> waits, Marking marking, out string sentence)
    {
        int count = starts.NotChecked(context, NotHung(waits, WaitKind.CompletionSource, marking).Values.Select(static w => w.Task)).Count;
        if (count == 0)
        {
            sentence = string.Empty;
            return [];
        }

        string tasks = RuleSupport.Count(count, "task", "tasks");
        string why = $"neither the dump nor this machine has the code of {RuleSupport.List([.. starts.Missing])}, which would show whether {(count == 1 ? "it completes" : "they complete")} only once the application has started";
        sentence = $" The start of the application waits for {tasks}, but {why}.";
        return
        [
            context.AddEvidence(new CounterEvidence
            {
                Title = $"{tasks} that the start of the application waits for {(count == 1 ? "is" : "are")} not reported: {why}",
                Name = "start-waits-not-checked",
                Value = count,
                Unit = CounterUnit.Count,
            }),
        ];
    }

    /// <summary>
    /// The locks that no call or thread that can still run holds, but whose waiters' code neither the dump nor this
    /// machine has, so whether they are locks or signals is not known: as a sentence for a message and as evidence.
    /// </summary>
    private static string[] LocksNotChecked(RuleContext context, List<UncheckedLock> locks, out string sentence)
    {
        int calls = locks.Sum(static l => l.Calls);
        sentence = locks.Count == 0
            ? string.Empty
            : $" {(calls == 1 ? "1 call awaits" : $"{Count(calls)} calls await")} a SemaphoreSlim that no call or thread that can still run holds, but neither the dump nor this machine "
                + $"has the code of {Files(locks.SelectMany(static l => l.Unread))}, which would show whether {(locks.Count == 1 ? "it is a lock" : "each is a lock")} its waiters release, so {(calls == 1 ? "it is" : "they are")} not reported.";
        return
        [
            .. locks.Select(l => context.AddEvidence(new CounterEvidence
            {
                Title = $"{(l.Calls == 1 ? "1 call" : $"{Count(l.Calls)} calls")} that {(l.Calls == 1 ? "awaits" : "await")} {l.Candidate.Field}, a SemaphoreSlim that no call or thread that can still run holds, "
                    + $"{(l.Calls == 1 ? "is" : "are")} not reported: neither the dump nor this machine has the code of {RuleSupport.List([.. l.Unread.Select(static c => c.Method)])} in {Files(l.Unread)}, "
                    + $"which would show whether {(l.Unread.Count == 1 ? "it releases" : "they release")} the semaphore as a lock",
                Name = "locks-not-checked",
                Value = l.Calls,
                Unit = CounterUnit.Count,
            })),
        ];

        static string Files(IEnumerable<LockCheck> unread) => RuleSupport.List([.. unread.Select(static c => c.Module is { } module ? CodeTarget.FileName(module) : "the program").Distinct()]);
    }

    /// <summary>Threads in <c>Thread.Sleep</c> whose code neither the dump nor this machine has, as a sentence for a message and as evidence.</summary>
    private static string[] SleepsNotChecked(RuleContext context, List<SleepCheck> sleeps, out string sentence)
    {
        List<SleepCheck> notChecked = [.. sleeps.Where(static s => s.ForGood is null)];
        sentence = notChecked.Count == 0
            ? string.Empty
            : $" {SleepEvidence.Threads(notChecked, "is", "are")} in Thread.Sleep, and neither the dump nor this machine has the code of {RuleSupport.List([.. notChecked.Select(static s => SleepEvidence.FileName(s.Caller)).Distinct()])}, which made {(notChecked.Count == 1 ? "it" : "them")} sleep, "
                + $"so whether {(notChecked.Count == 1 ? "it sleeps" : "they sleep")} for good was not checked.";
        return
        [
            .. notChecked
                .GroupBy(static s => (Method: ClrMapping.MethodName(s.Caller), File: SleepEvidence.FileName(s.Caller)))
                .Select(g => context.AddEvidence(new CounterEvidence
                {
                    Title = $"{SleepEvidence.Threads(g, "sleeps", "sleep")} in Thread.Sleep, but neither the dump nor this machine has the code of {g.Key.Method} in {g.Key.File}, "
                        + $"so whether {(g.Count() == 1 ? "it sleeps" : "they sleep")} for good was not checked, and {(g.Count() == 1 ? "its stack counts" : "their stacks count")} as code that can still complete a TaskCompletionSource or release a lock",
                    Name = "sleeps-not-checked",
                    Value = g.Count(),
                    Unit = CounterUnit.Count,
                })),
        ];
    }

    /// <summary>
    /// The sources of a <c>ValueTask</c> that nothing but calls that wait reaches, but whose types do not say whether they
    /// have completed, so whether their calls wait forever is not known: as a sentence for a message and as evidence.
    /// </summary>
    private static string[] SourcesNotChecked(RuleContext context, List<PendingWait> undecided, out string sentence)
    {
        int calls = undecided.SelectMany(static w => w.Chain.Calls).DistinctBy(static c => c.Address).Count();
        sentence = undecided.Count == 0
            ? string.Empty
            : $" {(calls == 1 ? "1 call awaits a ValueTask" : $"{Count(calls)} calls await a ValueTask")} whose source only calls that wait reach, but whose type does not say whether it has completed, "
                + $"so {(calls == 1 ? "it is" : "they are")} not reported.";
        return
        [
            .. undecided.GroupBy(static w => w.Task.Type?.DisplayName ?? HeapGraph.UnknownType).Select(g => context.AddEvidence(new CounterEvidence
            {
                Title = $"{(g.Count() == 1 ? "1 ValueTask" : $"{Count(g.Count())} ValueTasks")} of a source of type {g.Key}, which only calls that wait reach, "
                    + $"{(g.Count() == 1 ? "is" : "are")} not reported: its type does not say whether it has completed",
                Name = "value-task-sources-not-checked",
                Value = g.Count(),
                Unit = CounterUnit.Count,
            })),
        ];
    }

    /// <summary>The waits the rule did not follow, as a sentence for a message and as evidence.</summary>
    private string[] NotFollowed(RuleContext context, int unnamed, int pastLimit, out string sentences)
    {
        List<string> ids = [];
        StringBuilder text = new();
        if (unnamed > 0)
        {
            string tasks = unnamed == 1 ? "1 task that only runtime-async calls await was" : $"{Count(unnamed)} tasks that only runtime-async calls await were";
            text.Append($" {tasks} not followed.");
            ids.Add(context.AddEvidence(new CounterEvidence
            {
                Title = $"{tasks} not followed: neither the dump nor this machine has what names the methods of these calls, so a hang of them is not reported",
                Name = "runtime-async-waits-not-followed",
                Value = unnamed,
                Unit = CounterUnit.Count,
            }));
        }

        if (pastLimit > 0)
        {
            string tasks = pastLimit == 1 ? "1 task was" : $"{Count(pastLimit)} tasks were";
            string why = $"the rule follows at most {Count(_maxWaitingObjects)} objects that wait for tasks";
            text.Append($" {tasks} not followed: {why}.");
            ids.Add(context.AddEvidence(new CounterEvidence
            {
                Title = $"{tasks} not followed, so a hang of their calls is not reported: {why}",
                Name = "waits-past-the-limit",
                Value = pastLimit,
                Unit = CounterUnit.Count,
            }));
        }

        sentences = text.ToString();
        return [.. ids];
    }

    /// <summary>
    /// What a waiting task waits for, when only one party can end the wait: a promise made by a
    /// <c>TaskCompletionSource</c> (a plain <c>Task</c> or <c>Task&lt;T&gt;</c>), a <c>SemaphoreSlim</c> wait, or a task
    /// with code to run that was never started. Null for a completed task, a state machine, and a task that waits for
    /// other tasks, such as the promise of <c>Task.WhenAll</c>, or for a timer, such as <c>Task.Delay</c>'s.
    /// </summary>
    private static WaitKind? LeafKind(ClrObject task)
    {
        if (task.Type?.DisplayName is not { } name || ClrTasks.State(task) is not { } state || (state & ClrTasks.Completed) != 0)
        {
            return null;
        }

        if ((state & ClrTasks.Promise) != 0)
        {
            return name == ClrTasks.TaskType || name.StartsWith($"{ClrTasks.TaskType}<", StringComparison.Ordinal) ? WaitKind.CompletionSource
                : name == SemaphoreWaiters.WaitType ? WaitKind.Semaphore
                : null;
        }

        // A continuation is not started either, but waits for its antecedent.
        return (state & (ClrTasks.Started | ClrTasks.WaitingForActivation)) == 0 && task.TryReadObjectField("m_action", out ClrObject action) && action.IsValid
            ? WaitKind.NeverStarted
            : null;
    }

    /// <summary>
    /// The objects that cannot go on until <paramref name="task"/>, a task or the source of a <c>ValueTask</c>, completes,
    /// from its continuations up, without the task, and the calls of the program's async methods that await it, directly
    /// or through .NET's own calls: on each path up, the first. A call that awaits a <c>ValueTask</c> whose source is an
    /// async method of its own, such as an async iterator, waits for what that method waits for. The walk stops at a task
    /// that can complete without the one it waits for, such as the promise of <c>Task.WhenAny</c>. Every object that waits
    /// counts: one left out could reach the task without waiting. A list of continuations holds them but does not wait
    /// itself: a task whose lists hold none, as when <c>Task.WhenAny</c> takes its continuation back, has nothing that
    /// waits. Null when the objects that wait, and a place for each slot of the lists read, would go past
    /// <paramref name="budget"/>; when something waits, they take that from it, else nothing. Past the budget, it is
    /// spent: the walk of a later task stops at its first object that waits, or list with slots to read.
    /// </summary>
    internal static WaitChain? Chain(ClrObject task, RuntimeAsyncCalls runtimeAsync, ValueTaskWaits valueTasks, ref int budget, CancellationToken cancellationToken) =>
        Chain([task], runtimeAsync, valueTasks, ref budget, cancellationToken);

    /// <summary>What waits for any of <paramref name="tasks"/>, as <see cref="Chain(ClrObject, RuntimeAsyncCalls, ValueTaskWaits, ref int, CancellationToken)"/> finds it for one, without the tasks themselves.</summary>
    internal static WaitChain? Chain(
        IReadOnlyList<ClrObject> tasks, RuntimeAsyncCalls runtimeAsync, ValueTaskWaits valueTasks, ref int budget, CancellationToken cancellationToken)
    {
        HashSet<ulong> objects = [.. tasks.Select(static t => t.Address)];
        int awaited = objects.Count;
        List<Call> calls = [];
        bool unnamed = false;
        int containers = 0;
        long slots = 0;
        Queue<(ClrObject Object, bool Named)> pending = new(tasks.Select(static t => (t, false)));
        long steps = 0;
        while (pending.TryDequeue(out (ClrObject Object, bool Named) current))
        {
            // A list is read whole or not at all.
            if (current.Object.IsArray && current.Object.AsArray().Length is > 0 and var length)
            {
                slots += length;
                if (Taken() > budget)
                {
                    return PastTheBudget(ref budget);
                }
            }

            foreach (ClrObject waiter in valueTasks.Waiting(current.Object))
            {
                if (++steps % CancellationInterval == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (waiter.Type is not { DisplayName: { } name } type || !objects.Add(waiter.Address))
                {
                    continue;
                }

                bool named = current.Named;
                if (name is ContinuationList or ObjectArray)
                {
                    containers++;
                }
                else
                {
                    if (ClrTasks.AsyncMethod(name) is { } method)
                    {
                        ulong stateMachine = ValueTaskWaits.StateMachineObject(waiter);
                        if (stateMachine != 0)
                        {
                            objects.Add(stateMachine);
                        }

                        if (!named && ClrTasks.IsProgramMethod(method))
                        {
                            calls.Add(new Call(method, waiter.Address, stateMachine));
                            named = true;
                        }
                    }
                    else if (ClrTasks.IsRuntimeAsyncTask(type))
                    {
                        named = AddMethods(runtimeAsync.Of(waiter), named);
                    }

                    if (Taken() > budget)
                    {
                        return PastTheBudget(ref budget);
                    }
                }

                pending.Enqueue((waiter, named));
            }
        }

        if (objects.Count - awaited == containers)
        {
            return new WaitChain([], [], Unnamed: false);
        }

        budget -= (int)Taken();
        objects.ExceptWith(tasks.Select(static t => t.Address));
        return new WaitChain(objects, calls, unnamed);

        long Taken() => objects.Count - awaited - containers + slots;

        static WaitChain? PastTheBudget(ref int budget)
        {
            budget = 0;
            return null;
        }

        // Every method of a runtime-async call waits, each kept by an object of its own; the first async one of the program's is the call.
        bool AddMethods(RuntimeAsyncCall? call, bool named)
        {
            AddObjects(call, objects);
            foreach (SuspendedMethod method in named ? [] : call?.Methods ?? [])
            {
                if (method.Name is null)
                {
                    unnamed = true;
                }
                else if (ProgramCall(call!, method) is { } found)
                {
                    calls.Add(found);
                    return true;
                }
            }

            unnamed |= call is null && !named;
            return named;
        }
    }

    /// <summary>
    /// The calls of the program's async methods that go on, and return, before <paramref name="task"/> completes: the call
    /// whose task it is, and for one that runtime async runs, every method suspended in it, each with what it awaits when
    /// that is another of them. Adds the objects that hold them, and those of .NET's calls, to <paramref name="objects"/>.
    /// </summary>
    internal static List<(Call Call, ClrObject? Awaited)> CallsOf(ClrObject task, RuntimeAsyncCalls runtimeAsync, HashSet<ulong> objects)
    {
        List<(Call, ClrObject?)> calls = [];
        if (runtimeAsync.Of(task) is { } call)
        {
            AddObjects(call, objects);
            ClrObject? inner = null;
            foreach (SuspendedMethod method in call.Methods)
            {
                if (ProgramCall(call, method) is { } found)
                {
                    calls.Add((inner is null ? found : found with { Awaiting = 0 }, inner));
                }

                inner = method.Continuation;
            }
        }
        else if (task.Type?.DisplayName is { } name && ClrTasks.AsyncMethod(name) is { } method)
        {
            ulong stateMachine = ValueTaskWaits.StateMachineObject(task);
            if (stateMachine != 0)
            {
                objects.Add(stateMachine);
            }

            if (ClrTasks.IsProgramMethod(method))
            {
                calls.Add((new Call(method, task.Address, stateMachine), null));
            }
        }

        return calls;
    }

    /// <summary>A method suspended in a call that runtime async runs, as a call of the program's; null for one of .NET's.</summary>
    internal static Call? ProgramCall(RuntimeAsyncCall call, SuspendedMethod method) =>
        method is { Name: { } name, IsAsync: true } && ClrTasks.IsProgramMethod(name) ? new Call(name, method.Continuation.Address, call.Leaf?.Address ?? 0, method.Method) : null;

    private static void AddObjects(RuntimeAsyncCall? call, HashSet<ulong> objects)
    {
        if (call?.Leaf is { } leaf)
        {
            objects.Add(leaf.Address);
        }

        objects.UnionWith(call?.Methods.Select(static m => m.Continuation.Address) ?? []);
    }

    /// <summary>
    /// Which waits can end: those whose task, or source of a <c>ValueTask</c>, code that can still run reaches. That code
    /// starts at the roots, the targets of weak and dependent handles (whoever holds a weak reference or a
    /// <c>ConditionalWeakTable</c> can read them), and dead objects that wait for their finalizers, and goes on through
    /// every reference except those of the calls that wait. Once a wait's task is reached, its calls can resume, so their
    /// references are followed too, which can reach the tasks of other waits. A task that is never reached, nothing but
    /// hung calls can reach; a source that may have completed is undecided then, and its calls may run, so what they reach
    /// can still end. The objects <paramref name="inCircles"/>, which wait for calls that await each other in a circle,
    /// never go on. Also records the root the marking first reached each waiting call, and each task, from. With
    /// <paramref name="skipRoot"/>, the roots it picks are left out, and the runtime's storage for static fields does not
    /// lead to the fields, which are roots of their own.
    /// </summary>
    private static Marking WaitsThatCanEnd(
        ClrRuntime runtime, HeapGraph heap, List<PendingWait> waits, HashSet<ulong> inCircles, Func<HeapRoot, bool>? skipRoot, CancellationToken cancellationToken)
    {
        Dictionary<ulong, PendingWait> open = [];
        HashSet<ulong> waiters = [.. inCircles];
        foreach (PendingWait wait in waits)
        {
            open.Add(wait.Task.Address, wait);
            waiters.UnionWith(wait.Chain.Objects);
        }

        // One bit per live object, by its number in the heap graph's marking, and the dead objects reached, from weak and
        // dependent handles and from objects that wait for their finalizers, by address, in bits allocated for the
        // segments they are in.
        ObjectMarks live = heap.Marks;
        live.BuildIndex();
        BitArray reached = new(live.ReachedCount);
        ObjectMarks? dead = null;

        Dictionary<ulong, HeapRoot> reachedFrom = [];
        Dictionary<ulong, HeapRoot> tasksReachedFrom = [];
        HashSet<ulong> parked = [];
        Stack<HeapGraph.ReferenceCursor> pending = [];
        long steps = 0;
        HeapRoot? from = null;

        foreach (HeapRoot root in heap.RootReferences)
        {
            if (skipRoot?.Invoke(root) == true)
            {
                continue;
            }

            from = root;
            Visit(root.Object);
            Drain();
            if (open.Count == 0)
            {
                return Done([]);
            }
        }

        from = null;
        foreach (ClrHandle handle in runtime.EnumerateHandles().Where(static h => !HandleTable.IsRoot(h)))
        {
            Step();
            Visit(handle.Object.Address);
            Visit(handle.Dependent.Address);
        }

        // An object whose finalizer was suppressed, as Dispose does, stays registered until the next collection, but no
        // code of it runs again.
        foreach (ClrObject finalizable in runtime.Heap.EnumerateFinalizableObjects())
        {
            Step();
            if (!heap.IsLive(finalizable.Address) && finalizable.Type?.IsFinalizeSuppressed(finalizable.Address) == false)
            {
                Visit(finalizable.Address);
            }
        }

        Drain();
        List<PendingWait> undecided = [.. open.Values.Where(static w => !w.IsPending)];
        foreach (PendingWait wait in undecided)
        {
            open.Remove(wait.Task.Address);
            Release(wait);
        }

        Drain();
        return Done(undecided);

        Marking Done(List<PendingWait> undecided) => new([.. open.Values], undecided, reachedFrom, tasksReachedFrom);

        void Step()
        {
            if (++steps % CancellationInterval == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        void Drain()
        {
            while (open.Count > 0 && pending.TryPop(out HeapGraph.ReferenceCursor cursor))
            {
                Step();

                // A chunk at a time, so a large array does not flood the stack: the rest waits under the chunk's objects.
                ReadOnlySpan<ulong> references = heap.NextReferences(ref cursor, withoutStaticFields: skipRoot is not null);
                if (!cursor.IsDone)
                {
                    pending.Push(cursor);
                }

                foreach (ulong reference in references)
                {
                    Visit(reference);
                }
            }
        }

        void Visit(ulong address)
        {
            if (address == 0 || !Mark(address))
            {
                return;
            }

            // A call that waits runs no code until its wait ends.
            if (waiters.Contains(address))
            {
                parked.Add(address);
                if (from is not null)
                {
                    reachedFrom.TryAdd(address, from);
                }

                return;
            }

            pending.Push(HeapGraph.ReferenceCursor.Before(address));
            if (open.Remove(address, out PendingWait? wait))
            {
                if (from is not null)
                {
                    tasksReachedFrom.TryAdd(address, from);
                }

                Release(wait);
            }
        }

        // The calls of a wait can go on, so what they reference is reached too.
        void Release(PendingWait wait)
        {
            foreach (ulong waiter in wait.Chain.Objects)
            {
                if (!inCircles.Contains(waiter) && waiters.Remove(waiter) && parked.Remove(waiter))
                {
                    pending.Push(HeapGraph.ReferenceCursor.Before(waiter));
                }
            }
        }

        // Whether the object is reached for the first time. The index also numbers an address that only shares a live
        // object's slot, so the object must start there. A reference read from a dead object is followed only to an
        // object that is still there.
        bool Mark(ulong address)
        {
            if (heap.IsLive(address) && live.IndexOf(address) is >= 0 and var index)
            {
                if (reached[index])
                {
                    return false;
                }

                reached[index] = true;
                return true;
            }

            dead ??= new ObjectMarks(runtime.Heap.Segments.Select(static s => s.ObjectRange), runtime.DataTarget.DataReader.PointerSize);
            return runtime.Heap.GetObject(address).IsValid && dead.AddReference(address) == Reach.First;
        }
    }

    private static Finding Report(
        RuleContext context,
        HeapGraph heap,
        Marking marking,
        string method,
        WaitKind kind,
        List<(Call Call, PendingWait Wait)> calls,
        string[] caveatIds,
        Confidence confidence,
        CancellationToken cancellationToken)
    {
        bool one = calls.Count == 1;
        (string what, CompositeFormat format) = kind switch
        {
            WaitKind.CompletionSource => ("the task of a TaskCompletionSource that nothing but hung calls can reach", one ? CompletionSourceCall : CompletionSourceCalls),
            WaitKind.Semaphore => ("a SemaphoreSlim that nothing but hung calls can reach", one ? SemaphoreCall : SemaphoreCalls),
            WaitKind.NeverStarted => ("a task that was never started, which nothing but hung calls can reach", one ? NeverStartedCall : NeverStartedCalls),
            WaitKind.ValueTaskSource => ("a ValueTask whose source nothing but hung calls can reach", one ? ValueTaskSourceCall : ValueTaskSourceCalls),
            _ => throw new UnreachableException(),
        };
        string count = one ? "1 call" : $"{Count(calls.Count)} calls";
        string countId = context.AddEvidence(Calls(context, method, Awaited(calls), $"{count} of {method} that {(one ? "waits" : "wait")} forever for {what}"));
        string? pathId = PathToWait(heap, marking, calls, $"How a root reaches a hung call of {method} and the task it waits for", cancellationToken) is { } path
            ? context.AddEvidence(path)
            : null;

        return context.CreateFinding(
            FindingRole.Cause,
            Severity.High,
            confidence,
            arguments:
            [
                new MessageArgument { Text = count, EvidenceId = countId },
                new MessageArgument { Text = method, EvidenceId = pathId ?? countId },
            ],
            subjects: [Subject.Method(method)],
            evidenceIds: [countId, .. new[] { pathId }.OfType<string>(), .. caveatIds],
            messageFormat: format,
            doubt: DoubtGivenStackGaps(null, heap.UnscannedStacks));
    }

    /// <summary>
    /// The calls of <paramref name="method"/> that wait for completion sources that only static fields of the program can
    /// reach: with low confidence, since code that reads such a field can still complete the source. The evidence is the
    /// chain from the static field the marking reached one of the tasks from to that task.
    /// </summary>
    private static Finding ReportStaticSource(
        RuleContext context,
        HeapGraph heap,
        Marking marking,
        string method,
        List<(Call Call, PendingWait Wait)> calls,
        string[] caveatIds,
        CancellationToken cancellationToken)
    {
        bool one = calls.Count == 1;
        string count = one ? "1 call" : $"{Count(calls.Count)} calls";
        string countId = context.AddEvidence(Calls(
            context, method, Awaited(calls), $"{count} of {method} that {(one ? "awaits" : "await")} the task of a TaskCompletionSource that only static fields of the program can reach"));

        // The marking reached the task from a static field of the program, unless a call that such a field let resume led
        // to it from another root.
        (HeapRoot Root, ulong Task)? source = calls
            .Select(static c => c.Wait.Task.Address)
            .Distinct()
            .Select(task => marking.TasksReachedFrom.TryGetValue(task, out HeapRoot? root) ? (Root: root, Task: task) : ((HeapRoot Root, ulong Task)?)null)
            .FirstOrDefault(static s => s is { Root: { Kind: RootKind.StaticField } root } && ClrTasks.IsProgramMethod(root.Name));
        string? pathId = null;
        string? fieldName = null;
        if (source is { Root: var field, Task: var task })
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (heap.FindPath(field.Object, task) is { } path)
            {
                pathId = context.AddEvidence(heap.DescribePath(field, path, $"How the static field {field.Name} reaches the task that calls of {method} await"));
                fieldName = field.Name;
            }
        }

        CompositeFormat format = (fieldName is null, one) switch
        {
            (false, false) => StaticSourceCalls,
            (false, true) => StaticSourceCall,
            (true, false) => UnnamedStaticSourceCalls,
            (true, true) => UnnamedStaticSourceCall,
        };
        string doubt = fieldName is null
            ? "Code that reads a static field of the program can still complete the TaskCompletionSource, as for a gate that opens when startup ends; the dump cannot show whether any will."
            : $"Code that reads {fieldName} can still complete the TaskCompletionSource, as for a gate that opens when startup ends; the dump cannot show whether any will.";

        return context.CreateFinding(
            FindingRole.Cause,
            Severity.High,
            Confidence.Low,
            arguments:
            [
                new MessageArgument { Text = count, EvidenceId = countId },
                new MessageArgument { Text = method, EvidenceId = countId },
                .. fieldName is null ? (MessageArgument[])[] : [new MessageArgument { Text = fieldName, EvidenceId = pathId }],
            ],
            subjects: [Subject.Method(method), .. fieldName is null ? (Subject[])[] : [Subject.Field(fieldName)]],
            evidenceIds: [countId, .. pathId is null ? (string[])[] : [pathId], .. caveatIds],
            messageFormat: format,
            doubt: DoubtGivenStackGaps(doubt, heap.UnscannedStacks));
    }

    private static (Call Call, ClrObject Awaited)[] Awaited(IEnumerable<(Call Call, PendingWait Wait)> calls) => [.. calls.Select(static c => (c.Call, c.Wait.Task))];

    /// <summary>The calls of <paramref name="method"/> by address, each with the task it awaits and the await it waits at, as evidence.</summary>
    internal static AsyncCallsEvidence Calls(RuleContext context, string method, IReadOnlyList<(Call Call, ClrObject Awaited)> calls, string title)
    {
        HeapGraph heap = context.Heap;
        using SourceLines? sources = context.Session is { } session ? new SourceLines(session) : null;
        AwaitPoints? awaits = context.Session is { } open && sources is not null ? new AwaitPoints(open, sources) : null;
        return new()
        {
            Title = title,
            Method = method,
            Count = calls.Count,
            Calls =
            [
                .. calls
                    .OrderBy(static c => c.Call.Address)
                    .Take(AsyncCallsEvidence.MaxCalls)
                    .Select(c => new AsyncCall
                    {
                        Call = new ObjectRef { Address = Hex.Address(c.Call.Address), Type = heap.TypeOf(c.Call.Address) },
                        Awaits = new ObjectRef { Address = Hex.Address(c.Awaited.Address), Type = c.Awaited.Type?.DisplayName ?? HeapGraph.UnknownType },
                        WaitsAt = c.Call.RuntimeAsyncMethod is null
                            ? awaits?.Of(context.Runtime.Heap.GetObject(c.Call.Address))
                            : awaits?.Of(context.RuntimeAsync.Method(context.Runtime.Heap.GetObject(c.Call.Address))),
                    }),
            ],
        };
    }

    /// <summary>
    /// The calls of a method that wait for locks of one field that no call or thread that can still run holds: with
    /// medium confidence, since code that reaches a lock only through a static field can still release it. The evidence
    /// is the calls, the chain from the root the marking reached a wait of the lock from, through the lock, to that wait,
    /// the threads that wait for the lock in <c>SemaphoreSlim.Wait</c>, and the code read outside the dump that shows
    /// that the method releases the lock.
    /// </summary>
    private static Finding ReportUnheldLock(RuleContext context, HeapGraph heap, Marking marking, LockGroup group, string[] caveatIds, CancellationToken cancellationToken)
    {
        bool one = group.Calls.Count == 1;
        string count = one ? "1 call" : $"{Count(group.Calls.Count)} calls";
        string countId = context.AddEvidence(Calls(
            context,
            group.Method,
            [.. group.Calls.Select(static c => (c.Call, c.Wait.Task))],
            $"{count} of {group.Method} that {(one ? "awaits" : "await")} the lock {group.Field}, a SemaphoreSlim that no call or thread that can still run holds"));

        List<UnheldLock> locks = [.. group.Calls.Select(static c => c.Lock).Distinct()];
        HeapRoot? root = null;
        string? pathId = null;
        foreach (UnheldLock held in locks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            HashSet<ulong> lockWaits = [.. held.Candidate.Waits.Select(static w => w.Task.Address)];
            if (lockWaits.Select(marking.TasksReachedFrom.GetValueOrDefault).FirstOrDefault(static r => r is not null) is { } from &&
                heap.FindPath(from.Object, lockWaits) is { } path)
            {
                root = from;
                pathId = context.AddEvidence(heap.DescribePath(from, path, $"How a root reaches the lock {group.Field} and a wait for it"));
                break;
            }
        }

        int[] threads = [.. locks.SelectMany(static l => l.Threads).Distinct().Order()];
        string? threadsId = threads.Length == 0
            ? null
            : context.AddEvidence(new CounterEvidence
            {
                Title = $"{(threads.Length == 1 ? "Thread" : "Threads")} {RuleSupport.Threads(threads)} "
                    + $"{(threads.Length == 1 ? "waits" : "wait")} for {group.Field} in SemaphoreSlim.Wait, so {(threads.Length == 1 ? "it does" : "they do")} not hold it",
                Name = "threads-waiting-for-the-lock",
                Value = threads.Length,
                Unit = CounterUnit.Count,
            });
        string[] outsideIds =
        [
            .. locks.SelectMany(static l => l.Checks)
                .Where(c => c is { FileSource: not null, Module: not null } && c.Method == group.Method)
                .DistinctBy(static c => c.Method)
                .Select(c => context.AddEvidence(new CounterEvidence
                {
                    Title = $"The code of {c.Method}, which shows that it releases {group.Field} as a lock, was read from the same build of {SleepEvidence.FileName(c.Module!)} "
                        + $"{SleepEvidence.Where(c.FileSource!.Value)}: the dump lacks it",
                    Name = "lock-code-read-outside-the-dump",
                    Value = group.Calls.Count,
                    Unit = CounterUnit.Count,
                })),
        ];

        string staticField = root is { Kind: RootKind.StaticField } && ClrTasks.IsProgramMethod(root.Name) ? $", such as {root.Name}," : "";
        string doubt = $"Code that reaches the lock only through a static field{staticField} can still release it, and so can code that releases a lock it did not take, "
            + "as a resume after a pause does; the dump cannot show such code.";
        return context.CreateFinding(
            FindingRole.Cause,
            Severity.High,
            GivenStackGaps(Confidence.Medium, heap.UnscannedStacks),
            arguments:
            [
                new MessageArgument { Text = count, EvidenceId = countId },
                new MessageArgument { Text = group.Method, EvidenceId = countId },
                new MessageArgument { Text = group.Field, EvidenceId = pathId ?? countId },
            ],
            subjects: [Subject.Method(group.Method), Subject.Field(group.Field)],
            evidenceIds: [countId, .. new[] { pathId, threadsId }.OfType<string>(), .. outsideIds, .. caveatIds],
            messageFormat: one ? UnheldLockCall : UnheldLockCalls,
            doubt: DoubtGivenStackGaps(doubt, heap.UnscannedStacks));
    }

    /// <summary>
    /// A chain of references from a root through one of <paramref name="calls"/> to the task it waits for. It starts at
    /// the root the marking reached the call from, or the object that holds what it awaits, or else one of the objects that
    /// wait with it, and searches once from each such root for the nearest of the calls it reached. Null when the walk from
    /// the roots reached none of them, or when no search reaches a call, or from the call the task it waits for.
    /// </summary>
    private static ObjectPathEvidence? PathToWait(
        HeapGraph heap, Marking marking, List<(Call Call, PendingWait Wait)> calls, string title, CancellationToken cancellationToken)
    {
        // The calls, and the objects that hold what they await, that each root reached, with the task each waits for. Calls
        // that share a wait share the objects that wait with them, so those are searched once per wait.
        Dictionary<HeapRoot, Dictionary<ulong, ulong>> byRoot = [];
        Dictionary<ulong, HeapRoot[]> fromChain = [];
        foreach ((Call call, PendingWait wait) in calls)
        {
            cancellationToken.ThrowIfCancellationRequested();
            HeapRoot? reached = marking.ReachedFrom.GetValueOrDefault(call.Address) ?? marking.ReachedFrom.GetValueOrDefault(call.Awaiting);
            HeapRoot[]? roots = reached is null ? null : [reached];
            if (roots is null && !fromChain.TryGetValue(wait.Task.Address, out roots))
            {
                fromChain[wait.Task.Address] = roots =
                    [.. wait.Chain.Objects.Select(o => marking.ReachedFrom.GetValueOrDefault(o)).OfType<HeapRoot>().Distinct().Take(MaxPathRoots)];
            }

            foreach (HeapRoot root in roots)
            {
                if (!byRoot.TryGetValue(root, out Dictionary<ulong, ulong>? targets))
                {
                    if (byRoot.Count == MaxPathRoots)
                    {
                        continue;
                    }

                    byRoot[root] = targets = [];
                }

                targets.TryAdd(call.Address, wait.Task.Address);
                if (call.Awaiting != 0)
                {
                    targets.TryAdd(call.Awaiting, wait.Task.Address);
                }
            }
        }

        (HeapRoot Root, IReadOnlyList<ulong> Path)? throughTask = null;
        foreach ((HeapRoot root, Dictionary<ulong, ulong> targets) in byRoot)
        {
            if (heap.FindPath(root.Object, targets.Keys.ToHashSet()) is not { } toCall)
            {
                continue;
            }

            // A call that only its task's continuation references is reached through the task, so the path holds both; one
            // from another root that goes through the call to the task says more.
            ulong task = targets[toCall[^1]];
            if (toCall.Contains(task))
            {
                throughTask ??= (root, toCall);
            }
            else if (heap.FindPath(toCall[^1], task) is { } toTask)
            {
                return heap.DescribePath(root, [.. toCall, .. toTask.Skip(1)], title);
            }
        }

        return throughTask is var (from, path) ? heap.DescribePath(from, path, title) : null;
    }

    /// <summary>Who references each object of the heap, found when a check first asks: it reads every reference of the heap.</summary>
    private sealed class References(RuleContext context, CancellationToken cancellationToken) : IDisposable
    {
        private HeapHolders? _holders;

        public HeapHolders Holders => _holders ??= new HeapHolders(context.Heap, context.Dominators, cancellationToken);

        public void Dispose() => _holders?.Dispose();
    }

    /// <summary>
    /// A call of an async method: its box, or for a method that runtime async runs, its continuation, and the method. Also
    /// the object of its own that holds what the call awaits, else 0: a state machine that is a class, or the first
    /// continuation of the runtime-async call.
    /// </summary>
    internal readonly record struct Call(string Method, ulong Address, ulong Awaiting, ClrMethod? RuntimeAsyncMethod = null);

    /// <summary>
    /// What waits for a task: the objects that cannot go on until it completes, the calls of the program's async methods
    /// among them, and whether a call waits whose methods the dump does not name.
    /// </summary>
    internal sealed record WaitChain(HashSet<ulong> Objects, List<Call> Calls, bool Unnamed);

    /// <summary>
    /// A task that only one party can complete, or the source of a <c>ValueTask</c>, what kind it is, what waits for it,
    /// and whether it is known to be pending: a source whose type does not say may have completed.
    /// </summary>
    private sealed record PendingWait(ClrObject Task, WaitKind Kind, bool IsPending, WaitChain Chain);

    /// <summary>
    /// The waits whose task nothing but hung calls can reach, those whose source nothing else reaches either but may have
    /// completed, the root the marking first reached each waiting object from, and the root it reached each other wait's
    /// task from.
    /// </summary>
    private sealed record Marking(List<PendingWait> Hung, List<PendingWait> Undecided, Dictionary<ulong, HeapRoot> ReachedFrom, Dictionary<ulong, HeapRoot> TasksReachedFrom);

    /// <summary>The calls of one method that wait for one kind of task.</summary>
    private sealed record WaitGroup(string Method, WaitKind Kind, List<(Call Call, PendingWait Wait)> Calls);

    /// <summary>The waits that are over unless code does what a dump cannot show: found, or not checked for lack of code.</summary>
    private sealed record MayStillEnd(
        List<UnheldLock> Unheld, List<UncheckedLock> UncheckedLocks, List<UnreadChannel> Unread, List<UnreadChannel> LookedUp, List<WaitGroup> StaticGroups, List<HeldConnections> Connections)
    {
        public bool Any => Unheld.Count + UncheckedLocks.Count + Unread.Count + StaticGroups.Count + Connections.Count > 0;
    }

    /// <summary>
    /// A <c>SemaphoreSlim</c> that callers have taken whole: the field of an object that holds it, the waits in its list,
    /// and the waits of calls of the program among them.
    /// </summary>
    private sealed record LockCandidate(ClrObject Lock, ClrInstanceField OwnerField, HashSet<ulong> Nodes, List<PendingWait> Waits)
    {
        /// <summary>The field that holds the lock, as a field subject names it.</summary>
        public string Field { get; } = $"{OwnerField.ContainingType.DisplayName}.{HeapGraph.FieldName(OwnerField)}";
    }

    /// <summary>A lock that no call or thread that can still run holds, the threads that wait for it in <c>SemaphoreSlim.Wait</c>, and what the code of its waiters shows.</summary>
    private sealed record UnheldLock(LockCandidate Candidate, List<int> Threads, List<LockCheck> Checks);

    /// <summary>A lock that no call or thread that can still run holds, whose waiters' code could not be read.</summary>
    private sealed record UncheckedLock(LockCandidate Candidate, List<LockCheck> Unread)
    {
        public int Calls { get; } = Candidate.Waits.SelectMany(static w => w.Chain.Calls).DistinctBy(static c => c.Address).Count();
    }

    /// <summary>
    /// Whether the code of a method whose calls wait for a lock releases it through the field that holds it; null when
    /// neither the dump nor this machine has the code. Also where the code was read outside the dump, if it was.
    /// </summary>
    private sealed record LockCheck(string Method, ClrModule? Module, bool? Releases, ModuleFileSource? FileSource);

    /// <summary>The calls of one method that wait for unheld locks of one field.</summary>
    private sealed record LockGroup(string Method, string Field, List<(Call Call, PendingWait Wait, UnheldLock Lock)> Calls);

    /// <summary>How a thread's stack touches a lock: it reaches it through the code of a frame, refers to the lock itself, or to one of its waits.</summary>
    [Flags]
    private enum StackTouch
    {
        Reaches = 1,
        Lock = 2,
        Wait = 4,
    }
}
