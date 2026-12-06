// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>DM0006: thread-pool threads and UI threads block until a task completes instead of awaiting it.</summary>
internal sealed class SyncOverAsyncRule : IRule
{
    // Frames of the message loops that run a UI thread, in Windows Forms and WPF, on .NET and .NET Framework.
    private static readonly HashSet<string> MessageLoops = new(StringComparer.Ordinal)
    {
        "System.Windows.Forms.Application+ThreadContext.RunMessageLoopInner",
        "System.Windows.Threading.Dispatcher.PushFrameImpl",
    };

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
            + "finding per thread. When the dump holds the heap and the task's continuation is queued to the UI thread "
            + "itself, the finding says it is a deadlock and cites the references from the thread to the task. Any "
            + "other thread that blocks on a task, such as the main thread of a console app, is not reported.",
        MessageFormat = CompositeFormat.Parse("{0} blocks on a task instead of awaiting it, on {1}."),
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        List<ThreadActivity> pool = context.ThreadPoolThreads();
        var blocking = pool
            .Where(a => a.WaitsForTask && a.Caller is not null)
            .GroupBy(a => ClrMapping.MethodName(a.Caller!), StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .ToList();
        List<ThreadActivity> uiThreads = [.. context.Stacks.Activities.Where(a => !a.IsThreadPoolThread && a.WaitsForTask && a.Caller is not null && RunsMessageLoop(a))];
        if (blocking.Count == 0 && uiThreads.Count == 0)
        {
            return new RuledOut(pool.Count == 0
                ? "The process has no thread-pool threads, and no UI thread blocks on a task."
                : string.Create(CultureInfo.InvariantCulture, $"None of the {pool.Count} thread-pool threads blocks on a task, and no UI thread does."));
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

        foreach (ThreadActivity activity in uiThreads)
        {
            cancellationToken.ThrowIfCancellationRequested();
            findings.Add(OnUiThread(context, activity));
        }

        return new Detected(findings);
    }

    /// <summary>
    /// A UI thread that blocks on a task. The decision rests on the stack alone; the heap, when the dump holds it, only
    /// shows whether the task waits for a continuation queued to this thread, which makes it a deadlock.
    /// </summary>
    private static Finding OnUiThread(RuleContext context, ThreadActivity activity)
    {
        string method = ClrMapping.MethodName(activity.Caller!);
        string stackId = context.AddStackOf(activity.Thread)!;
        string thread = string.Create(CultureInfo.InvariantCulture, $"UI thread {RuleSupport.Id(activity.Thread)}");
        string? chainId = context.SynchronizationContexts.QueuedContinuation(activity) is { } chain
            ? context.AddEvidence(Describe(chain, activity.Thread))
            : null;
        return context.CreateFinding(
            FindingRole.Cause,
            chainId is null ? Severity.High : Severity.Critical,
            Confidence.High,
            arguments:
            [
                new MessageArgument { Text = method, EvidenceId = stackId },
                new MessageArgument
                {
                    Text = chainId is null ? thread : $"{thread}, which must run the continuation the task waits for: a deadlock",
                    EvidenceId = chainId ?? stackId,
                },
            ],
            subjects: [Subject.Method(method), Subject.Thread(activity.Thread.ManagedThreadId)],
            evidenceIds: chainId is null ? [stackId] : [stackId, chainId]);
    }

    private static bool RunsMessageLoop(ThreadActivity activity) =>
        activity.Frames.Skip(activity.CallerIndex + 1).Any(f => f.Method is { } m && MessageLoops.Contains(ClrMapping.MethodName(m)));

    private static ObjectPathEvidence Describe(IReadOnlyList<ChainLink> chain, ClrThread thread)
    {
        var root = new PathRoot
        {
            Kind = RootKind.Handle,
            Name = string.Create(CultureInfo.InvariantCulture, $"Thread object of thread {RuleSupport.Id(thread)}"),
        };
        List<PathStep> steps = [.. chain.Select(link => new PathStep { Address = Hex.Address(link.Object.Address), Type = link.Object.Type?.Name ?? "?", Field = link.Field })];
        return new ObjectPathEvidence
        {
            Title = string.Create(CultureInfo.InvariantCulture, $"From thread {RuleSupport.Id(thread)} through its synchronization context's queue to the task it waits for"),
            Root = root,
            Steps = steps,
            Signature = ClrMapping.PathSignature(root, steps),
        };
    }
}
