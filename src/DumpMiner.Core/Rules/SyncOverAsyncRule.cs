// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>DM0006: thread-pool threads and UI threads block until a task completes instead of awaiting it.</summary>
internal sealed class SyncOverAsyncRule : IRule
{
    // Frames of the message loops that run a UI thread, in Windows Forms and WPF, on .NET and .NET Framework.
    private static readonly FrozenSet<string> MessageLoops = FrozenSet.Create(
        StringComparer.Ordinal,
        "System.Windows.Forms.Application+ThreadContext.RunMessageLoopInner",
        "System.Windows.Threading.Dispatcher.PushFrameImpl");

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0006",
        Title = "Sync over async",
        Problem = "sync-over-async",
        Cost = RuleCost.Stacks,
        HeapAccess = HeapAccess.None,
        Description =
            "Reports thread-pool threads and UI threads that block until a task completes, with Task.Wait, Task.Result "
            + "or GetAwaiter().GetResult(), instead of awaiting it. Each pool thread is lost to the pool until its task "
            + "completes, and when the task needs a pool thread to complete, the pool starves; one finding per method "
            + "that blocks. A UI thread, one that runs a Windows Forms or WPF message loop, stops responding; one "
            + "finding per thread. When the dump holds the heap and a callback queued to that thread must run before "
            + "the task can complete, the finding cites the references from the thread to the task, and when the wait "
            + "has no timeout or cancellation token, says it is a deadlock; when the queue was read and nothing in it "
            + "leads to the task, it says the dump shows no deadlock. Two or more threads that the program started itself "
            + "and that block in a method until its own async form completes, as Dispose does on DisposeAsync, are reported "
            + "with medium confidence, when the dump holds the heap, which shows the call. Any other thread that the program "
            + "started and that blocks on a task, such as the main thread of a console app or one that runs an async loop, is "
            + "not reported.",
        MessageFormat = CompositeFormat.Parse("{0} blocks on a task instead of awaiting it, on {1}."),
        OtherMessageFormats = [Deadlock, DeadlockUnlessTimedOut, CanEndOtherwise, QueueNotChecked, NothingQueued, OwnThreads],
    };

    /// <summary>How many threads of the program's own that block in a method on its async form make a finding.</summary>
    internal const int MinOwnThreads = 2;

    private static readonly CompositeFormat OwnThreads =
        CompositeFormat.Parse("{0} blocks until {1} completes instead of awaiting it, on {2} that the program started.");

    private static readonly CompositeFormat Deadlock =
        CompositeFormat.Parse("{0} blocks on a task instead of awaiting it, on {1}, which must run a callback queued to it before the task can complete: a deadlock.");

    private static readonly CompositeFormat DeadlockUnlessTimedOut =
        CompositeFormat.Parse("{0} blocks on a task instead of awaiting it, on {1}, which must run a callback queued to it before the task can complete: a deadlock, unless the wait times out or is canceled.");

    private static readonly CompositeFormat CanEndOtherwise =
        CompositeFormat.Parse("{0} blocks on a task instead of awaiting it, on {1}; the task it waits for can also complete through another task, a timeout or a cancellation.");

    // Answers "is it a deadlock?" for the reader, within what one moment shows: a continuation that the task posts to
    // the thread later, after an operation it awaits completes, is not in the queue yet.
    private static readonly CompositeFormat NothingQueued =
        CompositeFormat.Parse("{0} blocks on a task instead of awaiting it, on {1}. The dump shows no deadlock: nothing queued to the thread leads to the task.");

    private static readonly CompositeFormat QueueNotChecked =
        CompositeFormat.Parse("{0} blocks on a task instead of awaiting it, on {1}; whether the task waits for a callback queued to this thread was not checked, because {2}.");

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        List<ThreadActivity> pool = context.ThreadPoolThreads();
        var blocking = pool
            .Where(a => a.WaitsForTask && a.Caller is not null)
            .GroupBy(a => a.CallerName()!, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .ToList();
        List<(ThreadActivity Activity, ClrMethod Caller)> uiThreads = [];
        foreach (ThreadActivity activity in context.Stacks.Activities)
        {
            if (activity is { IsThreadPoolThread: false, WaitsForTask: true, Caller: { } caller } && RunsMessageLoop(activity))
            {
                uiThreads.Add((activity, caller));
            }
        }

        List<IGrouping<string, ThreadActivity>> own = OwnThreadsOnTasks(context);
        OutcomeReason? heapShortfall = context.HeapState.Shortfall(HeapAccess.Objects);
        if (blocking.Count == 0 && uiThreads.Count == 0 && own.Count > 0 && heapShortfall is { } code)
        {
            return new Inconclusive(
                code,
                $"{RuleSupport.Count(own[0].Count(), "thread", "threads")} that the program started block on a task in {own[0].Key}. "
                    + $"Whether they wait for the async form of that method was not checked, because {context.HeapState.Explain(code)}.");
        }

        List<(List<ThreadActivity> Threads, string Method, string AsyncForm)> wrapped = heapShortfall is not null ? [] : [.. own
            .Select(g => (Threads: g.ToList(), Method: g.Key, AsyncForm: AsyncFormOf(context, [.. g])))
            .Where(static t => t.AsyncForm is not null)
            .Select(static t => (t.Threads, t.Method, t.AsyncForm!))];
        if (blocking.Count == 0 && uiThreads.Count == 0 && wrapped.Count == 0)
        {
            if (own.Select(static g => (Threads: g.Count(), Method: g.Key, File: MetadataNames.MissingFileOf(g.First().Caller!))).FirstOrDefault(static g => g.File is not null) is (var threads, var method, { } file))
            {
                return new Inconclusive(
                    OutcomeReason.ImageNotFound,
                    $"{RuleSupport.Count(threads, "thread", "threads")} that the program started block on a task in {method}, but neither the dump nor this machine has the code of {file}, "
                        + "whose names would show whether they wait for the async form of that method.");
            }

            return new RuledOut(pool.Count == 0
                ? "The process has no thread-pool threads, and no thread that runs a Windows Forms or WPF message loop blocks on a task."
                : string.Create(CultureInfo.InvariantCulture, $"None of the {pool.Count} thread-pool threads blocks on a task, and no thread that runs a Windows Forms or WPF message loop does."));
        }

        List<Finding> findings = [];
        foreach (var group in blocking)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<string> stackIds = context.AddStacksOf(group.Select(a => a.Thread));
            int count = group.Count();
            findings.Add(context.CreateFinding(
                FindingRole.Cause,
                count > 1 ? Severity.High : Severity.Medium,
                Confidence.High,
                arguments:
                [
                    new MessageArgument { Text = group.Key, EvidenceId = stackIds[0] },
                    new MessageArgument
                    {
                        Text = (count, pool.Count) switch
                        {
                            (_, 1) => "the only thread-pool thread",
                            var (c, p) when c == p => string.Create(CultureInfo.InvariantCulture, $"all {p} thread-pool threads"),
                            var (c, p) => string.Create(CultureInfo.InvariantCulture, $"{c} of {p} thread-pool threads"),
                        },
                        EvidenceId = stackIds[0],
                    },
                ],
                subjects: [Subject.Method(group.Key)],
                evidenceIds: stackIds));
        }

        foreach (var (activity, caller) in uiThreads)
        {
            cancellationToken.ThrowIfCancellationRequested();
            findings.Add(OnUiThread(context, activity, caller));
        }

        foreach ((List<ThreadActivity> threads, string method, string asyncForm) in wrapped)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<string> stackIds = context.AddStacksOf(threads.Select(static a => a.Thread));
            findings.Add(context.CreateFinding(
                FindingRole.Cause,
                Severity.Medium,
                Confidence.Medium,
                arguments:
                [
                    new MessageArgument { Text = method, EvidenceId = stackIds[0] },
                    new MessageArgument { Text = asyncForm, EvidenceId = stackIds[0] },
                    new MessageArgument { Text = RuleSupport.Count(threads.Count, "thread", "threads"), EvidenceId = stackIds[0] },
                ],
                subjects: [Subject.Method(method), Subject.Method(asyncForm)],
                evidenceIds: stackIds,
                messageFormat: OwnThreads,
                doubt: "Threads of the program's own hold up only what they do themselves, not the thread pool, so they matter only when that work is what is slow or stuck."));
        }

        return new Detected(findings);
    }

    /// <summary>
    /// The threads outside the pool, UI threads aside, that block on a task, by the method that blocks, where at least
    /// <see cref="MinOwnThreads"/> do and none is in a deadlock that a finding shows; most threads first.
    /// </summary>
    private static List<IGrouping<string, ThreadActivity>> OwnThreadsOnTasks(RuleContext context) =>
        [.. context.Stacks.Activities
            .Where(static a => a is { IsThreadPoolThread: false, WaitsForTask: true, Caller: not null } && !RunsMessageLoop(a))
            .GroupBy(static a => a.CallerName()!, StringComparer.Ordinal)
            .Where(g => g.Count() >= MinOwnThreads && !g.Any(a => InDeadlock(context, a.Thread)))
            .OrderByDescending(static g => g.Count())
            .ThenBy(static g => g.Key, StringComparer.Ordinal)];

    /// <summary>
    /// The async form of the method that blocks the threads, such as <c>DisposeAsync</c> for <c>Dispose</c>, when each of
    /// them waits for a call of it and for nothing else; null otherwise. Such a method looks synchronous to its callers.
    /// One that a thread of its own runs and that blocks on another async method, such as the loop of a consumer, is as
    /// often a design in which that thread is meant to wait.
    /// </summary>
    private static string? AsyncFormOf(RuleContext context, List<ThreadActivity> threads)
    {
        string prefix = $"{RuntimeAsyncCalls.NameOf(threads[0].Caller!)}Async";
        string? form = null;
        foreach (ThreadActivity thread in threads)
        {
            if (context.SynchronizationContexts.WaitedTasks(thread) is not { Count: > 0 } tasks)
            {
                return null;
            }

            foreach (ulong task in tasks)
            {
                if (AsyncMethodOf(context, context.Runtime.Heap.GetObject(task)) is not { } method || !method.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return null;
                }

                form ??= method;
            }
        }

        return form;
    }

    /// <summary>The async method whose call completes the task; null for a task of another kind.</summary>
    private static string? AsyncMethodOf(RuleContext context, ClrObject task) =>
        ClrTasks.AsyncMethod(task.Type?.DisplayName ?? "") ?? context.RuntimeAsync.Of(task)?.Methods.LastOrDefault(static m => m.IsAsync).Name;

    /// <summary>
    /// A UI thread that blocks on a task. The finding rests on the stack alone. When the dump holds the heap, the queue
    /// of the thread's synchronization context shows whether the task needs a callback queued there, which only this
    /// thread can run: a deadlock, unless the wait can time out or be canceled.
    /// </summary>
    private static Finding OnUiThread(RuleContext context, ThreadActivity activity, ClrMethod caller)
    {
        string method = ClrMapping.MethodName(caller);
        string? stackId = context.AddStackOf(activity.Thread);
        string thread = string.Create(CultureInfo.InvariantCulture, $"UI thread {RuleSupport.Id(activity.Thread)}");
        OutcomeReason? shortfall = context.HeapState.Shortfall(HeapAccess.Objects);
        QueuedContinuation? search = shortfall is null ? context.SynchronizationContexts.Find(activity) : null;
        string? chainId = search is { Outcome: ContinuationSearch.Found, Chain: { } chain } ? context.AddEvidence(Describe(chain, activity.Thread)) : null;
        bool deadlock = chainId is not null && activity.WaitsUntilTaskCompletes;
        (NotCheckedReason Code, string Text)? notChecked = (shortfall, search?.Outcome) switch
        {
            ({ } heap, _) => (NotCheckedReason.HeapNotInDump, context.HeapState.Explain(heap)),
            (_, ContinuationSearch.ContextNotFound) => (NotCheckedReason.SynchronizationContextNotFound, "its synchronization context was not found"),
            (_, ContinuationSearch.NoContext) => (NotCheckedReason.NoSynchronizationContext, "it has no synchronization context whose queue could be read"),
            (_, ContinuationSearch.TaskNotFound) => (NotCheckedReason.WaiterNotOnStack, "its stack does not show the waiter that the wait registers on the task"),
            (_, ContinuationSearch.UnknownQueue) =>
                (NotCheckedReason.UnsupportedSynchronizationContext, $"DumpMiner does not read the queue of {search?.ContextType ?? "its synchronization context"}"),
            (_, ContinuationSearch.Truncated) =>
                (NotCheckedReason.SearchLimit, "the queue of its synchronization context, or what the queued callbacks lead to, is larger than DumpMiner reads"),
            (_, ContinuationSearch.Found or ContinuationSearch.NotQueued or ContinuationSearch.CanEndOtherwise) => null,
            _ => throw new UnreachableException(),
        };
        CompositeFormat? message = notChecked is not null ? QueueNotChecked
            : search?.Outcome == ContinuationSearch.CanEndOtherwise ? CanEndOtherwise
            : search?.Outcome == ContinuationSearch.NotQueued ? InDeadlock(context, activity.Thread) ? null : NothingQueued
            : chainId is null ? null
            : deadlock ? Deadlock
            : DeadlockUnlessTimedOut;
        MessageArgument[] arguments =
        [
            new MessageArgument { Text = method, EvidenceId = stackId },
            new MessageArgument { Text = thread, EvidenceId = chainId ?? stackId },
            .. notChecked is { Text: var reason } ? [new MessageArgument { Text = reason }] : Array.Empty<MessageArgument>(),
        ];
        return context.CreateFinding(
            FindingRole.Cause,
            deadlock ? Severity.Critical : Severity.High,
            Confidence.High,
            arguments,
            subjects:
            [
                Subject.Method(method),
                Subject.Thread(activity.Thread.ManagedThreadId),
                .. search is { Outcome: ContinuationSearch.UnknownQueue, ContextType: { } contextType } ? [Subject.Type(contextType)] : Array.Empty<Subject>(),
            ],
            evidenceIds: [.. new[] { stackId, chainId }.OfType<string>()],
            notChecked: notChecked is { Code: var code } ? [new NotCheckedProblem { Problem = "deadlock", ReasonCode = code }] : [],
            messageFormat: message);
    }

    /// <summary>Whether DM0003 reports the thread: it waits for a task that another thread runs, which waits for it.</summary>
    private static bool InDeadlock(RuleContext context, ClrThread thread) =>
        context.Waits.Circles.Any(c => c.Any(w => w.Waiter.Address == thread.Address));

    private static bool RunsMessageLoop(ThreadActivity activity) =>
        activity.Frames.Skip(activity.CallerIndex + 1).Any(f =>
            f.Method is { Name: "RunMessageLoopInner" or "PushFrameImpl" } m && MessageLoops.Contains(ClrMapping.MethodName(m)));

    private static ObjectPathEvidence Describe(IReadOnlyList<ChainLink> chain, ClrThread thread)
    {
        // The signature leaves out the thread and the callback's place in a WPF queue, so that the same defect has the
        // same signature in another dump.
        var root = new PathRoot { Kind = RootKind.Handle, Name = "strong handle to System.Threading.Thread" };
        List<PathStep> steps = [.. chain.Select(link => new PathStep { Address = Hex.Address(link.Object.Address), Type = link.Object.Type?.DisplayName ?? "?", Field = link.Field })];
        return new ObjectPathEvidence
        {
            Title = string.Create(CultureInfo.InvariantCulture, $"From thread {RuleSupport.Id(thread)} through a callback queued to its synchronization context to the task it waits for"),
            Root = root,
            Steps = steps,
            Signature = OwnerSignature.Compute(root, steps.Where(s => s.Field != "_sequentialNext")),
        };
    }
}
