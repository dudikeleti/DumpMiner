// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>DM0007: work waits in the thread pool's queues while its threads are blocked.</summary>
internal sealed class ThreadPoolStarvationRule : IRule
{
    // The size of the pool's log of its thread-count changes, in .NET 10 and 11.
    private const int HillClimbingLogSize = 200;

    private static readonly CompositeFormat SomeRunCode = CompositeFormat.Parse("The thread pool is starved: {0} and {1}, none is idle, and its queues hold {2}.");

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0007",
        Title = "Thread-pool starvation",
        Problem = "thread-pool-starvation",
        Cost = RuleCost.Stacks,
        HeapAccess = HeapAccess.Objects,
        Description =
            "Reports a thread pool with no idle thread while work items wait in its queues and some of its threads are "
            + "blocked: waiting for a lock, a signal, a task or another thread, sleeping, or in a synchronous read, write "
            + "or connect such as Socket.Receive or FileStream.Read. A thread that sleeps or waits for I/O does not tell "
            + "the pool that it blocks, as a task wait does, and above its minimum number of threads the pool adds one "
            + "only every half second while work starves, slower when the processors are busy. So queued work, which may "
            + "include the continuations that would unblock the waiting threads, waits seconds or minutes. Confidence is "
            + "high when at least half of the pool's threads are blocked. When fewer are and the others run code, it is "
            + "medium if the pool's log shows that it added threads because work starved, and low if not, as in any pool "
            + "busy at full load; it is low too when the pool runs fewer threads than its minimum, which it starts without "
            + "delay. Findings of other "
            + "rules that block pool threads, such as sync over async, are linked as causes. The queues are read on .NET "
            + "10 and later; on a runtime that keeps them in other fields, such as .NET Framework, they are not read, so "
            + "starvation is not ruled out there.",
        MessageFormat = CompositeFormat.Parse("The thread pool is starved: {0}, none is idle, and its queues hold {1}."),
        OtherMessageFormats = [SomeRunCode],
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
        if (context.IsNetFramework || WorkQueues.Read(context.Runtime, cancellationToken) is not var (_, queued, lacksItems))
        {
            return context.Damage() ?? RuleContext.RuntimeNotSupported("The thread pool's queues are not in the fields this check reads, as with .NET Framework, so thread-pool starvation is not ruled out.");
        }

        var (blocked, running) = Occupation(pool);
        int idle = pool.Count - blocked.Count - running.Count;
        string? reason = (queued, blocked.Count, idle) switch
        {
            (0, _, _) when !lacksItems => "No work item waits in the thread pool's queues.",
            (_, 0, _) => "No thread-pool thread is blocked, asleep or in synchronous I/O.",
            (_, _, > 0) => $"{RuleSupport.Count(idle, "thread-pool thread is", "thread-pool threads are")} idle.",
            _ => null,
        };
        if (reason is not null)
        {
            return new RuledOut(string.Create(
                CultureInfo.InvariantCulture,
                $"{reason} Queued work items: {(lacksItems ? "at least " : null)}{queued}; thread-pool threads: {pool.Count}, blocked: {blocked.Count}, running: {running.Count}, idle: {idle}."))
            {
                RestsOnObjects = true,
            };
        }

        if (queued == 0)
        {
            return new Inconclusive(OutcomeReason.DumpDamaged, "The dump is damaged: some of the thread pool's queues cannot be read, so work items can wait in them.");
        }

        PoolState? state = PoolState.Read(context.Runtime);
        string queuedId = context.AddEvidence(new CounterEvidence { Title = "Work items in the thread pool's queues", Name = "queued-work-items", Value = queued, Unit = CounterUnit.Count });
        string poolId = context.AddEvidence(new CounterEvidence { Title = "Thread-pool threads", Name = "thread-pool-threads", Value = pool.Count, Unit = CounterUnit.Count });
        string? runningId = running.Count == 0
            ? null
            : context.AddEvidence(new CounterEvidence { Title = "Thread-pool threads that run code", Name = "running-thread-pool-threads", Value = running.Count, Unit = CounterUnit.Count });
        List<string> stateIds = state?.AddEvidence(context) ?? [];
        List<string> stackIds = context.AddStacksOf(blocked.Concat(running).Select(a => a.Thread));
        List<string> callers = [.. blocked.Select(static a => a.CallerName()).OfType<string>().Distinct(StringComparer.Ordinal)];

        var (confidence, doubt) = Assess(blocked.Count, pool.Count, state);
        var blockedArgument = new MessageArgument
        {
            Text = (blocked.Count, pool.Count) switch
            {
                (_, 1) => "its only thread is blocked",
                var (b, p) when b == p => string.Create(CultureInfo.InvariantCulture, $"all {p} of its threads are blocked"),
                var (b, p) => string.Create(CultureInfo.InvariantCulture, $"{b} of its {p} threads {(b == 1 ? "is" : "are")} blocked"),
            },
            EvidenceId = poolId,
        };
        var queuedArgument = new MessageArgument { Text = $"{(lacksItems ? "at least " : null)}{RuleSupport.Count(queued, "work item", "work items")}", EvidenceId = queuedId };
        Finding finding = context.CreateFinding(
            FindingRole.Mechanism,
            Severity.High,
            confidence,
            arguments: runningId is null
                ? [blockedArgument, queuedArgument]
                : [blockedArgument, new MessageArgument { Text = RuleSupport.Count(running.Count, "runs code", "run code"), EvidenceId = runningId }, queuedArgument],
            subjects: [.. callers.Select(Subject.Method)],
            evidenceIds: [queuedId, poolId, .. runningId is null ? [] : (string[])[runningId], .. stateIds, .. stackIds],
            messageFormat: runningId is null ? null : SomeRunCode,
            doubt: doubt);

        return new Detected([finding]) { Links = [.. Causes(context, blocked, callers).LinkTo(finding)] };
    }

    /// <summary>
    /// The pool's threads that a call holds, sleeping and synchronous I/O included, and the ones that run code; the others
    /// are idle. A thread in I/O without a frame of the program above it is held too, as when .NET runs a synchronous read
    /// on the pool for an asynchronous call; any other thread with only .NET's frames is idle.
    /// </summary>
    internal static (List<ThreadActivity> Blocked, List<ThreadActivity> Running) Occupation(List<ThreadActivity> pool) =>
    (
        [.. pool.Where(static a => a.IsWaiting && (a.CallerIndex >= 0 || a.Blocking == Blocking.Io))],
        [.. pool.Where(static a => a.CallerIndex >= 0 && !a.IsWaiting)]
    );

    /// <summary>
    /// The confidence of a finding, and why it is not high. When fewer than half of the pool's threads are blocked, the
    /// others run code that the queued work may wait for as much, as it does in any pool busy at full load: medium when the
    /// pool's log shows that it added threads because work starved, low otherwise. Low too when the pool runs fewer worker
    /// threads than its minimum, which it starts without delay.
    /// </summary>
    internal static (Confidence Confidence, string? Doubt) Assess(int blocked, int threads, PoolState? state)
    {
        string? fewBlocked = blocked * 2 >= threads ? null
            : state is { StarvationAdjustments: > 0 }
                ? "Fewer than half of the pool's threads are blocked, and the others run code: the queued work may wait for that code as much as for the blocked threads."
                : "Fewer than half of the pool's threads are blocked, and the others run code: the queued work may wait for that code as much as for the blocked threads, as in any pool busy at full load, and the pool's log shows no thread it added because work starved.";
        string? belowMinimum = state is { } s && s.ActiveWorkers < s.MinThreads
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"The pool runs {RuleSupport.Count(s.ActiveWorkers, "worker thread", "worker threads")}, fewer than its minimum of {s.MinThreads}, which it starts without delay, so work may wait in its queue only for a moment.")
            : null;
        Confidence confidence = (fewBlocked, belowMinimum) switch
        {
            (null, null) => Confidence.High,
            (not null, null) when state is { StarvationAdjustments: > 0 } => Confidence.Medium,
            _ => Confidence.Low,
        };
        return (confidence, fewBlocked is null ? belowMinimum : belowMinimum is null ? fewBlocked : $"{fewBlocked} {belowMinimum}");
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

    /// <summary>
    /// What the runtime's portable thread pool records about itself: its limits, the worker threads that run work items,
    /// the processor use it last measured, and how often its log says it raised its thread count because work starved or
    /// because threads blocked on tasks.
    /// </summary>
    internal sealed record PoolState(int MinThreads, int MaxThreads, int ActiveWorkers, int CpuUtilization, int StarvationAdjustments, int BlockingAdjustments)
    {
        /// <summary>The state of the portable thread pool; null when the runtime uses another pool, such as the Windows thread pool.</summary>
        public static PoolState? Read(ClrRuntime runtime)
        {
            if (runtime.KnownThreadPool is not { UsingPortableThreadPool: true } pool)
            {
                return null;
            }

            var (starvation, blocking) = CountAdjustments(pool.KnownHillClimbingLog, pool.MinThreads);
            return new(pool.MinThreads, pool.MaxThreads, pool.ActiveWorkerThreads, pool.CpuUtilization, starvation, blocking);
        }

        /// <summary>
        /// How many entries of the pool's log, oldest first, added a thread because work starved, and how many raised the
        /// thread count because threads blocked on tasks. The pool lowers the count with the same transition when they stop
        /// blocking, so an entry counts only when its count is above the one before it: the previous entry's, or for the
        /// first entry the minimum, which the pool runs until it logs a change. A full log has dropped older entries, so
        /// its first entry is not counted.
        /// </summary>
        internal static (int Starvation, int Blocking) CountAdjustments(IReadOnlyList<HillClimbingLogEntry> log, int minThreads)
        {
            int starvation = 0;
            int blocking = 0;
            int previous = log.Count < HillClimbingLogSize ? minThreads : int.MaxValue;
            foreach (HillClimbingLogEntry entry in log)
            {
                starvation += entry.StateOrTransition == HillClimbingTransition.Starvation ? 1 : 0;
                blocking += entry.StateOrTransition == HillClimbingTransition.CooperativeBlocking && entry.NewThreadCount > previous ? 1 : 0;
                previous = entry.NewThreadCount;
            }

            return (starvation, blocking);
        }

        public List<string> AddEvidence(RuleContext context)
        {
            List<string> ids =
            [
                Counter(context, "The thread pool's minimum number of worker threads, which it starts without delay", "thread-pool-minimum-threads", MinThreads),
                Counter(context, "The thread pool's maximum number of worker threads", "thread-pool-maximum-threads", MaxThreads),
                context.AddEvidence(new CounterEvidence { Title = "Processor use when the thread pool last measured it", Name = "thread-pool-cpu-utilization", Value = CpuUtilization, Unit = CounterUnit.Percent }),
            ];
            if (StarvationAdjustments > 0)
            {
                ids.Add(Counter(
                    context,
                    $"Times the thread pool added a thread because queued work starved, among the last {HillClimbingLogSize} changes it logged",
                    "thread-pool-starvation-adjustments",
                    StarvationAdjustments));
            }

            if (BlockingAdjustments > 0)
            {
                ids.Add(Counter(
                    context,
                    $"Times the thread pool raised its thread count because threads blocked on tasks, among the last {HillClimbingLogSize} changes it logged",
                    "thread-pool-blocking-adjustments",
                    BlockingAdjustments));
            }

            return ids;
        }

        private static string Counter(RuleContext context, string title, string name, int value) =>
            context.AddEvidence(new CounterEvidence { Title = title, Name = name, Value = value, Unit = CounterUnit.Count });
    }
}
