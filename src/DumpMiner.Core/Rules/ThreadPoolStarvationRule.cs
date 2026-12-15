// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>DM0007: work waits in the thread pool's queues while its threads are blocked.</summary>
internal sealed class ThreadPoolStarvationRule : IRule
{
    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0007",
        Title = "Thread-pool starvation",
        Problem = "thread-pool-starvation",
        Cost = RuleCost.Stacks,
        HeapAccess = HeapAccess.Objects,
        Description =
            "Reports a thread pool in which at least half of the threads are blocked and none is idle, while work "
            + "items wait in its queues. The pool adds threads slowly when it starves, so queued work, which may "
            + "include the continuations that would unblock the waiting threads, waits seconds or minutes. Findings "
            + "of other rules that block pool threads, such as sync over async, are linked as causes. The queues are "
            + "read on .NET 10 and later; on a runtime that keeps them in other fields, such as .NET Framework, they are "
            + "not read, so starvation is not ruled out there.",
        MessageFormat = CompositeFormat.Parse("The thread pool is starved: {0}, none is idle, and its queues hold {1}."),
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        List<ThreadActivity> pool = context.ThreadPoolThreads();
        if (pool.Count == 0)
        {
            return new RuledOut(RuleSupport.NoThreadPoolThreads);
        }

        // The queues are objects reached from statics: when a heap walk can miss objects, the count can be short.
        if (context.HeapShortfall(HeapAccess.Objects) is { } shortfall)
        {
            return shortfall;
        }

        // .NET Framework keeps the queues in other fields.
        if (context.IsNetFramework || ThreadPoolQueue.CountQueuedWorkItems(context.Runtime) is not { } queued)
        {
            return RuleContext.RuntimeNotSupported("The thread pool's queues are not in the fields this check reads, as with .NET Framework, so thread-pool starvation is not ruled out.");
        }

        List<ThreadActivity> blocked = [.. pool.Where(a => a.IsBlocked && a.Caller is not null)];
        int idle = pool.Count(a => a.Caller is null);
        string? reason = (queued, blocked.Count, idle) switch
        {
            (0, _, _) => "No work item waits in the thread pool's queues.",
            (_, 0, _) => "No thread-pool thread is blocked.",
            (_, _, > 0) => $"{RuleSupport.Count(idle, "thread-pool thread is", "thread-pool threads are")} idle.",
            _ when blocked.Count * 2 < pool.Count => $"Only {blocked.Count} of {pool.Count} thread-pool threads are blocked; the others are running.",
            _ => null,
        };
        if (reason is not null)
        {
            return new RuledOut(string.Create(CultureInfo.InvariantCulture, $"{reason} Queued work items: {queued}; thread-pool threads: {pool.Count}, blocked: {blocked.Count}, idle: {idle}."));
        }

        string queuedId = context.AddEvidence(new CounterEvidence { Title = "Work items in the thread pool's queues", Name = "queued-work-items", Value = queued, Unit = CounterUnit.Count });
        string poolId = context.AddEvidence(new CounterEvidence { Title = "Thread-pool threads", Name = "thread-pool-threads", Value = pool.Count, Unit = CounterUnit.Count });
        List<string> stackIds = context.AddStacksOf(blocked.Select(a => a.Thread));
        List<string> callers = [.. blocked.Select(a => ClrMapping.MethodName(a.Caller!)).Distinct(StringComparer.Ordinal)];

        Finding finding = context.CreateFinding(
            FindingRole.Mechanism,
            Severity.High,
            Confidence.High,
            arguments:
            [
                new MessageArgument
                {
                    Text = (blocked.Count, pool.Count) switch
                    {
                        (_, 1) => "its only thread is blocked",
                        var (b, p) when b == p => string.Create(CultureInfo.InvariantCulture, $"all {p} of its threads are blocked"),
                        var (b, p) => string.Create(CultureInfo.InvariantCulture, $"{b} of its {p} threads {(b == 1 ? "is" : "are")} blocked"),
                    },
                    EvidenceId = poolId,
                },
                new MessageArgument { Text = RuleSupport.Count(queued, "work item", "work items"), EvidenceId = queuedId },
            ],
            subjects: [.. callers.Select(Subject.Method)],
            evidenceIds: [queuedId, poolId, .. stackIds]);

        return new Detected([finding]) { Links = [.. Causes(context, blocked, callers).LinkTo(finding)] };
    }

    /// <summary>Earlier findings that hold pool threads: deadlocks among them, and the methods that block them on tasks or locks.</summary>
    private static IEnumerable<Finding> Causes(RuleContext context, List<ThreadActivity> blocked, List<string> callers)
    {
        HashSet<Subject> threads = [.. blocked.Select(a => Subject.Thread(a.Thread.ManagedThreadId))];
        HashSet<Subject> methods = [.. callers.Select(Subject.Method)];
        return context.PriorFindings.Where(f => f.Problem switch
        {
            // A finding about a UI thread names that thread, which is not a pool thread.
            "sync-over-async" => f.Subjects.Any(methods.Contains) && f.Subjects.All(s => s.Kind != SubjectKind.Thread || threads.Contains(s)),
            "deadlock" or "lock-contention" => f.Subjects.Any(threads.Contains) || f.Subjects.Any(methods.Contains),
            _ => false,
        });
    }
}
