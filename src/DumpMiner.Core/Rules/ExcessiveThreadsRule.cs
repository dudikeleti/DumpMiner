// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>DM0008: many threads that the program started outside the thread pool share one stack.</summary>
/// <param name="minThreads">How many threads with one stack make a finding.</param>
internal sealed class ExcessiveThreadsRule(int minThreads = ExcessiveThreadsRule.MinThreads) : IRule
{
    // A fixed pool of one or two dedicated workers per core stays below this on a machine of up to 24 cores; a thread for
    // each connection or item of work grows past it with the load.
    internal const int MinThreads = 50;

    private readonly int _minThreads = minThreads >= 2 ? minThreads : throw new ArgumentOutOfRangeException(nameof(minThreads));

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
            + "threads first.",
        MessageFormat = CompositeFormat.Parse("{0} outside the thread pool run {1} with the same stack."),
    };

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
        if (many.Count == 0)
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
            };
        }

        return new Detected([.. many.Select(g => Report(context, g.Group, g.Threads, g.Method))]);
    }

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
            doubt: "One dump shows one moment, and 50 threads is a rule of thumb: a fixed pool of workers sized for a large machine looks the same.");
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
            if (frames[i] is not { Kind: FrameKind.Managed, Name: { } name } frame || !IsProgramFrame(name, frame.Module))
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

    // A method the dump cannot name, its type or its own name being "?", may be anyone's, and stacks that differ only
    // in such methods look the same.
    private static bool IsProgramFrame(string method, string? module) =>
        ClrTasks.IsProgramMethod(method) && !method.StartsWith("?.", StringComparison.Ordinal) && !method.EndsWith(".?", StringComparison.Ordinal) &&
        (module is null || !IsDotNetModule(module));

    // .NET's own modules also hold methods outside its namespaces, such as System.Net.Sockets' Interop+Sys.
    private static bool IsDotNetModule(string module) =>
        module.StartsWith("System.", StringComparison.OrdinalIgnoreCase) || module.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) ||
        module.Equals("mscorlib.dll", StringComparison.OrdinalIgnoreCase) || module.Equals("netstandard.dll", StringComparison.OrdinalIgnoreCase);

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
