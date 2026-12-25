// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Code;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>DM0008: many threads that the program started outside the thread pool share one stack.</summary>
/// <param name="minThreads">How many threads with one stack make a finding; a lower bar than the pool's holds for the pool too.</param>
internal sealed class ExcessiveThreadsRule(int minThreads = ExcessiveThreadsRule.MinThreads) : IRule
{
    // A fixed pool of one or two dedicated workers per core stays below this on a machine of up to 48 cores, and so does a
    // thread for each of some tens of devices or consumers, which costs little; a thread for each connection or item of
    // work grows past it with the load.
    internal const int MinThreads = 100;

    // Threads of the pool that one method blocks. The rest of the program shares the pool, which has far fewer by default.
    internal const int MinPoolThreads = 50;

    // From here a group of threads is a fact that the verdict repeats, though no finding.
    private const int NotableThreads = 50;

    // Stacks cited for threads of the pool that one method blocks.
    private const int MaxStacks = 3;

    private readonly int _minThreads = minThreads >= 2 ? minThreads : throw new ArgumentOutOfRangeException(nameof(minThreads));

    private readonly int _minPoolThreads = Math.Min(minThreads, MinPoolThreads);

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0008",
        Title = "Excessive threads",
        Problem = "excessive-threads",
        Cost = RuleCost.Stacks,
        HeapAccess = HeapAccess.None,
        Description =
            $"Reports {minThreads} or more threads that the program started outside the thread pool and whose stacks are "
            + "the same, as when a server dedicates a thread to each client, request or item of work. Each thread "
            + "reserves a stack of its own and the operating system schedules it, so their number follows the load "
            + "instead of the machine, and most of them wait. Thread-pool threads, and threads with no method of the "
            + $"program on their stack, are not counted. One finding per stack, at most {MaxFindings} findings, most "
            + $"threads first. Also reports {Math.Min(minThreads, MinPoolThreads)} or more threads of the thread pool that one method of the program "
            + "blocks at the same time, asleep, waiting for a signal or in synchronous I/O, when no other finding is about "
            + "that method: a parallel loop without a limit over calls that block, with the pool's minimum raised, starts a "
            + "thread for each call.",
        MessageFormat = CompositeFormat.Parse("{0} outside the thread pool run {1} with the same stack."),
        OtherMessageFormats = [PoolThreads],
    };

    private static readonly CompositeFormat PoolThreads = CompositeFormat.Parse("{0} of the thread pool are blocked in {1} at the same time.");

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        // The threads of each stack, the thread pool's and the runtime's own left out.
        Dictionary<ThreadGroupEvidence, int> threads = new(ReferenceEqualityComparer.Instance);
        foreach (ThreadActivity activity in context.Stacks.Activities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (activity.IsThreadPoolThread || activity.Thread.IsFinalizer || activity.Thread.IsGc ||
                context.Stacks.GroupOf(activity.Thread) is not { } group)
            {
                continue;
            }

            threads[group] = threads.GetValueOrDefault(group) + 1;
        }

        List<(ThreadGroupEvidence Group, int Threads, string Method)> started = [.. threads
            .Select(static g => (Group: g.Key, Threads: g.Value, Method: StartedIn(g.Key.Frames)))
            .Where(static g => g.Method is not null)
            .Select(static g => (g.Group, g.Threads, Method: g.Method!))
            .OrderByDescending(static g => g.Threads)
            .ThenBy(static g => g.Method, StringComparer.Ordinal)];
        var many = started.Where(g => g.Threads >= _minThreads).Take(MaxFindings).ToList();
        List<Finding> pool = [.. BlockedPoolThreads(context).Take(MaxFindings - many.Count).Select(g => ReportPool(context, g.Key, [.. g]))];
        if (many.Count == 0 && pool.Count == 0)
        {
            if (started.Count == 0)
            {
                return new RuledOut("No thread outside the thread pool runs a method of the program.");
            }

            var largest = started[0];
            if (largest.Threads == 1)
            {
                return new RuledOut("No two threads outside the thread pool that run methods of the program share a stack.");
            }

            return new RuledOut(string.Create(
                CultureInfo.InvariantCulture,
                $"At most {Count(largest.Threads)} threads outside the thread pool that run methods of the program share a stack, in {largest.Method}; a finding needs {_minThreads}."))
            {
                EvidenceIds = [context.AddEvidence(largest.Group)],
                Subjects = [Subject.Method(largest.Method)],
                Notable = largest.Threads >= NotableThreads ? $"{Count(largest.Threads)} threads outside the thread pool run {largest.Method} with the same stack." : null,
            };
        }

        return new Detected([.. pool, .. many.Select(g => Report(context, g.Group, g.Threads, g.Method))]);
    }

    /// <summary>
    /// The pool threads that a call holds other than for a lock or a task, by the method of the program that made the call,
    /// where there are enough; most threads first. A method that a finding is about already, such as one that starves the
    /// pool, is left out.
    /// </summary>
    private IEnumerable<IGrouping<string, ThreadActivity>> BlockedPoolThreads(RuleContext context)
    {
        HashSet<Subject> reported = [.. context.PriorFindings.SelectMany(static f => f.Subjects)];
        return context.ThreadPoolThreads()
            .Where(static a => a is { IsWaiting: true, WaitsForTask: false } && a.Blocking != Blocking.Lock)
            .Select(static a => (Thread: a, Method: ProgramMethods(a).FirstOrDefault()))
            .Where(static t => t.Method is not null)
            .GroupBy(static t => ClrMapping.MethodName(t.Method!), static t => t.Thread, StringComparer.Ordinal)
            .Where(g => g.Count() >= _minPoolThreads && !reported.Contains(Subject.Method(g.Key)))
            .OrderByDescending(static g => g.Count())
            .ThenBy(static g => g.Key, StringComparer.Ordinal);
    }

    private static Finding ReportPool(RuleContext context, string method, List<ThreadActivity> threads)
    {
        // The threads of a parallel loop differ in how the loop started them, not in what they do, so a few stacks show it.
        List<string> stackIds = [.. threads
            .Select(a => context.Stacks.GroupOf(a.Thread)).OfType<ThreadGroupEvidence>()
            .GroupBy(static g => g).OrderByDescending(static g => g.Count()).Take(MaxStacks)
            .Select(g => context.AddEvidence(g.Key))];
        string countId = context.AddEvidence(new CounterEvidence
        {
            Title = $"Threads of the thread pool that are blocked in {method}",
            Name = "blocked-thread-pool-threads",
            Value = threads.Count,
            Unit = CounterUnit.Count,
        });
        List<string> evidenceIds = [countId];
        if (ThreadPoolStarvationRule.PoolState.Read(context.Runtime) is { } state)
        {
            evidenceIds.Add(context.AddEvidence(new CounterEvidence
            {
                Title = "The thread pool's minimum number of worker threads, which it starts without delay",
                Name = "thread-pool-minimum-threads",
                Value = state.MinThreads,
                Unit = CounterUnit.Count,
            }));
        }

        evidenceIds.AddRange(stackIds);

        // The work that the threads run is written in the outermost method of the program: the one with the parallel loop.
        ClrMethod outermost = ProgramMethods(threads[0]).Last();
        string starter = SourceName.Of(outermost.Type.DisplayName ?? "?", outermost.Name ?? "?");
        return context.CreateFinding(
            FindingRole.Cause,
            Severity.Medium,
            Confidence.Medium,
            arguments:
            [
                new MessageArgument { Text = $"{Count(threads.Count)} threads", EvidenceId = countId },
                new MessageArgument { Text = method, EvidenceId = stackIds[0] },
            ],
            subjects: [.. new[] { method, starter }.Distinct(StringComparer.Ordinal).Select(Subject.Method)],
            evidenceIds: evidenceIds,
            messageFormat: PoolThreads,
            doubt: $"One dump shows one moment, and {MinPoolThreads} threads is a rule of thumb: a program that needs this many blocking calls at once looks the same.");
    }

    /// <summary>The methods of the program on the thread's stack, innermost first.</summary>
    private static IEnumerable<ClrMethod> ProgramMethods(ThreadActivity thread) =>
        thread.Frames.Select(static f => f.Method).OfType<ClrMethod>()
            .Where(static m => RuleSupport.IsProgramFrame(ClrMapping.MethodName(m), ClrMapping.FileName(m.Type.Module.Name)));

    private static Finding Report(RuleContext context, ThreadGroupEvidence group, int threads, string method)
    {
        string stackId = context.AddEvidence(group);
        string countId = context.AddEvidence(new CounterEvidence
        {
            Title = $"Threads outside the thread pool that run {method} with the same stack",
            Name = "threads-with-one-stack",
            Value = threads,
            Unit = CounterUnit.Count,
        });

        return context.CreateFinding(
            FindingRole.Cause,
            Severity.Medium,
            Confidence.Medium,
            arguments:
            [
                new MessageArgument { Text = $"{Count(threads)} threads", EvidenceId = countId },
                new MessageArgument { Text = method, EvidenceId = stackId },
            ],
            subjects: [Subject.Method(method)],
            evidenceIds: [countId, stackId],
            doubt: $"One dump shows one moment, and {MinThreads} threads is a rule of thumb: a fixed pool of workers sized for a large machine looks the same.");
    }

    /// <summary>
    /// The method of the program that the threads were started in: the outermost frame of the program that the compiler
    /// did not generate, so a lambda that starts a thread names the method it calls; else the outermost local function,
    /// as top-level statements make; else the outermost generated method. Null when no frame is the program's.
    /// </summary>
    internal static string? StartedIn(IReadOnlyList<Frame> frames)
    {
        string? generated = null;
        bool localFunction = false;
        for (int i = frames.Count - 1; i >= 0; i--)
        {
            if (frames[i] is not { Kind: FrameKind.Managed, Name: { } name } frame || !RuleSupport.IsProgramFrame(name, frame.Module))
            {
                continue;
            }

            if (!IsGenerated(name))
            {
                return name;
            }

            // A local function's name is <Outer>g__Name, a lambda's <Outer>b__N.
            if (generated is null || (!localFunction && name.Contains(">g__", StringComparison.Ordinal)))
            {
                generated = name;
                localFunction = name.Contains(">g__", StringComparison.Ordinal);
            }
        }

        return generated;
    }

    /// <summary>
    /// Whether the compiler made a type or the method of <paramref name="method"/>: its name starts with '&lt;', as in
    /// Program+&lt;&gt;c.&lt;Main&gt;b__0_0. The type arguments of a generic type are skipped, as in
    /// Pump&lt;Server+&lt;RunAsync&gt;d__4&gt;.Drain, which the program wrote.
    /// </summary>
    internal static bool IsGenerated(string method)
    {
        int typeArguments = 0;
        for (int i = 0; i < method.Length; i++)
        {
            switch (method[i])
            {
                case '<' when typeArguments == 0 && (i == 0 || method[i - 1] is '.' or '+'):
                    return true;
                case '<':
                    typeArguments++;
                    break;
                case '>' when typeArguments > 0:
                    typeArguments--;
                    break;
            }
        }

        return false;
    }
}
