// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Memory;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>DM0011: threads that run code of the program and wait for nothing, as a loop that never ends does.</summary>
internal sealed class HighCpuRule : IRule
{
    /// <summary>How many threads that run one method make a finding when the dump does not show their CPU time.</summary>
    internal const int MinThreads = 2;

    /// <summary>The share of its life, in percent, that one thread must have spent on a processor to be reported alone.</summary>
    internal const int MinCpuPercent = 90;

    /// <summary>How long a thread must have lived for its share of CPU time to count: a thread that just started has a share of almost anything.</summary>
    internal static readonly TimeSpan MinLifetime = TimeSpan.FromSeconds(10);

    private const string RegexNamespace = "System.Text.RegularExpressions.";
    private const string RegexRunner = "System.Text.RegularExpressions.RegexRunner";

    private static readonly CompositeFormat RegexWithoutTimeout =
        CompositeFormat.Parse("{0} run a regular expression match without a timeout in {1} and wait for nothing.");

    private static readonly CompositeFormat MostlyOnCpu =
        CompositeFormat.Parse("{0} runs {1} and waits for nothing, and has spent {2} of its life on a processor.");

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0011",
        Title = "High CPU",
        Problem = "high-cpu",
        Cost = RuleCost.Stacks,
        HeapAccess = HeapAccess.None,
        Description =
            $"Reports {MinThreads} or more threads that run the same method of the program and wait for nothing: the innermost "
            + "frame of each is managed code, not a call into native code or the runtime, and no frame on its stack waits, "
            + "sleeps or takes a lock. A loop that never ends, a spin and a regular expression that backtracks look so, and "
            + "each such thread keeps a processor busy. The threads are grouped by the innermost method of the program on "
            + "their stacks, which names the finding. When the heap shows that they run a regular expression match without a "
            + "timeout, the finding says so; when they are thread-pool threads, it cites the work waiting in the pool's queues "
            + "and the CPU use the pool measured. One thread alone is reported only when the dump records that it spent "
            + $"{MinCpuPercent}% or more of its life on a processor, as a Windows minidump with thread times does. One finding "
            + $"per method, at most {MaxFindings} findings, most threads first.",
        MessageFormat = CompositeFormat.Parse("{0} run {1} and wait for nothing."),
        OtherMessageFormats = [RegexWithoutTimeout, MostlyOnCpu],
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        Dictionary<string, List<ThreadActivity>> running = new(StringComparer.Ordinal);
        foreach (ThreadActivity activity in context.Stacks.Activities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (HotFrame(activity) is { } frame)
            {
                string method = ClrMapping.MethodName(frame.Method);
                if (!running.TryGetValue(method, out List<ThreadActivity>? threads))
                {
                    running.Add(method, threads = []);
                }

                threads.Add(activity);
            }
        }

        IReadOnlyDictionary<uint, ThreadCpuTime> times = context.MemoryMap?.ThreadTimes ?? ReadOnlyDictionary<uint, ThreadCpuTime>.Empty;
        List<Finding> findings = [];
        foreach (var (method, threads) in running.Where(static g => g.Value.Count >= MinThreads).OrderByDescending(static g => g.Value.Count).ThenBy(static g => g.Key, StringComparer.Ordinal).Take(MaxFindings))
        {
            cancellationToken.ThrowIfCancellationRequested();
            findings.Add(ReportGroup(context, method, threads, times));
        }

        List<(string Method, ThreadActivity Thread)> alone = [.. running
            .Where(static g => g.Value.Count < MinThreads)
            .SelectMany(static g => g.Value.Select(a => (Method: g.Key, Thread: a)))
            .OrderBy(static t => t.Thread.Thread.ManagedThreadId)];
        foreach (var (method, activity) in alone)
        {
            if (findings.Count < MaxFindings && times.TryGetValue(activity.Thread.OSThreadId, out ThreadCpuTime time) &&
                CpuPercent(time, context.Dump.CapturedAt) is int percent && percent >= MinCpuPercent)
            {
                findings.Add(ReportAlone(context, method, activity, percent));
            }
        }

        if (findings.Count > 0)
        {
            return new Detected(findings);
        }

        if (alone.Count == 0)
        {
            return new RuledOut("No thread runs code of the program and waits for nothing.");
        }

        List<string> shown = [.. alone.Take(3).Select(static t => string.Create(CultureInfo.InvariantCulture, $"thread {t.Thread.Thread.ManagedThreadId} in {t.Method}"))];
        if (alone.Count > shown.Count)
        {
            shown.Add(string.Create(CultureInfo.InvariantCulture, $"{alone.Count - shown.Count} more"));
        }

        string which = alone.Count == 1
            ? $"Only {shown[0]} runs code of the program and waits for nothing"
            : string.Create(CultureInfo.InvariantCulture, $"{alone.Count} threads run code of the program and wait for nothing, each in a method of its own: {RuleSupport.List(shown)}");
        string or = times.Count == 0 ? "the CPU time of a thread that runs alone, which the dump does not record"
            : context.Dump.CapturedAt is null || alone.Any(t => times.GetValueOrDefault(t.Thread.Thread.OSThreadId).Started is null)
                ? "when a thread that runs alone started, which the dump does not record"
                : string.Create(CultureInfo.InvariantCulture, $"a thread alone that spent {MinCpuPercent}% or more of at least {MinLifetime.TotalSeconds} seconds of life on a processor, which none did");
        return new RuledOut($"{which}. One dump cannot tell work that ends from a loop that does not, so a finding needs {MinThreads} threads in one method, or {or}.")
        {
            EvidenceIds = context.AddStacksOf(alone.Take(3).Select(static t => t.Thread.Thread)),
            Subjects = [.. alone.Take(3).Select(static t => Subject.Method(t.Method)).Distinct()],
        };
    }

    /// <summary>
    /// Whether a thread runs and waits for nothing: its innermost frame is managed code, a method or code the runtime made
    /// at run time such as a compiled regular expression, not a frame of the runtime, which marks a call into native code
    /// that may wait; and no frame makes a call that the classifier knows to block, as the spin before a wait does.
    /// </summary>
    internal static bool WaitsForNothing(ThreadActivity activity) =>
        activity is { Blocking: Blocking.None, WaitsForTask: false, Frames: [{ Kind: ClrStackFrameKind.ManagedMethod }, ..] };

    /// <summary>
    /// The innermost frame of the program on a thread that <see cref="WaitsForNothing"/>, with its index among the thread's
    /// innermost frames; null for any other thread, and for one whose innermost frames hold no method of the program.
    /// </summary>
    internal static (ClrMethod Method, int Index)? HotFrame(ThreadActivity activity)
    {
        if (!WaitsForNothing(activity))
        {
            return null;
        }

        for (int i = 0; i < activity.Frames.Count; i++)
        {
            if (activity.Frames[i].Method is { } method && RuleSupport.IsProgramFrame(ClrMapping.MethodName(method), ClrMapping.FileName(method.Type.Module.Name)))
            {
                return (method, i);
            }
        }

        return null;
    }

    /// <summary>
    /// The share of its life, in percent, that a thread spent on a processor, at most 100: null when the dump does not
    /// record when it started or when the dump was written, or when the thread lived less than <see cref="MinLifetime"/>.
    /// </summary>
    internal static int? CpuPercent(ThreadCpuTime time, DateTimeOffset? capturedAt) =>
        time.Started is { } started && capturedAt is { } captured && captured - started is var lifetime && lifetime >= MinLifetime
            ? (int)Math.Min(100, Math.Floor(time.Used / lifetime * 100))
            : null;

    private static Finding ReportGroup(RuleContext context, string method, List<ThreadActivity> threads, IReadOnlyDictionary<uint, ThreadCpuTime> times)
    {
        List<string> stackIds = context.AddStacksOf(threads.Select(static a => a.Thread));
        int? longestInput = RegexInput(context, threads);
        string countId = context.AddEvidence(new CounterEvidence
        {
            Title = longestInput is null
                ? $"Threads that run {method} and wait for nothing"
                : $"Threads that run a regular expression match without a timeout in {method}",
            Name = longestInput is null ? "running-threads" : "regex-matches-without-timeout",
            Value = threads.Count,
            Unit = CounterUnit.Count,
        });

        List<string> evidenceIds = [countId, .. stackIds];
        if (longestInput is { } input)
        {
            evidenceIds.Add(context.AddEvidence(new CounterEvidence
            {
                Title = $"Characters in the longest input of the regular expression matches in {method}",
                Name = "regex-input-length",
                Value = input,
                Unit = CounterUnit.Count,
            }));
        }

        int? cpuShare = CpuTimeEvidence(context, method, threads, times, evidenceIds);
        evidenceIds.AddRange(ThreadPoolEvidence(context, threads));

        // Threads at ordinary work that ends look the same in one dump, so only CPU time that fills the threads' lives
        // raises the confidence. A match without a timeout can backtrack for good, but a long one that ends looks the
        // same, and the heap that shows it is not in every dump, so it changes the message, not the confidence.
        return context.CreateFinding(
            FindingRole.Cause,
            Severity.Medium,
            cpuShare >= MinCpuPercent ? Confidence.Medium : Confidence.Low,
            arguments:
            [
                new MessageArgument { Text = $"{Count(threads.Count)} threads", EvidenceId = countId },
                new MessageArgument { Text = method, EvidenceId = stackIds[0] },
            ],
            subjects: [Subject.Method(method)],
            evidenceIds: evidenceIds,
            messageFormat: longestInput is null ? null : RegexWithoutTimeout,
            doubt: longestInput is null
                ? "One dump shows one moment, and threads busy with work that ends look the same; dumps taken seconds apart that show these threads in this method again show that the work does not end."
                : "One dump shows one moment, and long matches that end look the same; dumps taken seconds apart that show these threads in the same matches again show that the matches backtrack without end.");
    }

    private static Finding ReportAlone(RuleContext context, string method, ThreadActivity activity, int percent)
    {
        string stackId = context.AddStackOf(activity.Thread)!;
        string thread = RuleSupport.Id(activity.Thread);
        string shareId = context.AddEvidence(new CounterEvidence
        {
            Title = $"Share of its life that thread {thread} spent on a processor, as the dump file records it",
            Name = "cpu-share",
            Value = percent,
            Unit = CounterUnit.Percent,
        });

        // The share proves that the thread runs without a pause, not that its work never ends, as a long batch's does not.
        return context.CreateFinding(
            FindingRole.Cause,
            Severity.Medium,
            Confidence.Medium,
            arguments:
            [
                new MessageArgument { Text = $"Thread {thread}", EvidenceId = stackId },
                new MessageArgument { Text = method, EvidenceId = stackId },
                new MessageArgument { Text = string.Create(CultureInfo.InvariantCulture, $"{percent}%"), EvidenceId = shareId },
            ],
            subjects: [Subject.Method(method)],
            evidenceIds: [shareId, stackId],
            messageFormat: MostlyOnCpu);
    }

    /// <summary>
    /// Adds the CPU time the threads used, and the share of their lives that it is, when the dump file records it for each
    /// of them; returns that share, in percent, when the dump records when each started and each lived at least
    /// <see cref="MinLifetime"/>.
    /// </summary>
    private static int? CpuTimeEvidence(RuleContext context, string method, List<ThreadActivity> threads, IReadOnlyDictionary<uint, ThreadCpuTime> times, List<string> evidenceIds)
    {
        List<ThreadCpuTime> recorded = [.. threads.Select(a => times.GetValueOrDefault(a.Thread.OSThreadId)).Where(static t => t != default)];
        if (recorded.Count < threads.Count)
        {
            return null;
        }

        TimeSpan used = recorded.Aggregate(TimeSpan.Zero, static (sum, t) => sum + t.Used);
        evidenceIds.Add(context.AddEvidence(new CounterEvidence
        {
            Title = $"CPU time that the threads that run {method} used, as the dump file records it",
            Name = "cpu-time",
            Value = Math.Floor(used.TotalMilliseconds),
            Unit = CounterUnit.Milliseconds,
        }));

        if (context.Dump.CapturedAt is not { } captured || recorded.Any(static t => t.Started is null))
        {
            return null;
        }

        TimeSpan lived = recorded.Aggregate(TimeSpan.Zero, (sum, t) => sum + (captured - t.Started!.Value));
        if (lived <= TimeSpan.Zero)
        {
            return null;
        }

        int share = (int)Math.Min(100, Math.Floor(used / lived * 100));
        evidenceIds.Add(context.AddEvidence(new CounterEvidence
        {
            Title = $"Share of their lives that the threads that run {method} spent on a processor, as the dump file records it",
            Name = "cpu-share",
            Value = share,
            Unit = CounterUnit.Percent,
        }));
        return recorded.All(t => captured - t.Started!.Value >= MinLifetime) ? share : null;
    }

    /// <summary>
    /// For thread-pool threads, the work items that wait in the pool's queues and the CPU use the pool measured last. The
    /// pool measures it every half second while it has work, so while its threads run: on Linux and macOS the process's
    /// share of the processors it may use, on Windows the whole machine's. Both are read from objects, so not from a dump
    /// that lacks them.
    /// </summary>
    private static IEnumerable<string> ThreadPoolEvidence(RuleContext context, List<ThreadActivity> threads)
    {
        if (!threads.Any(static a => a.IsThreadPoolThread) || context.HeapState.Shortfall(HeapAccess.Objects) is not null)
        {
            yield break;
        }

        if (ThreadPoolQueue.CountQueuedWorkItems(context.Runtime) is long queued and > 0)
        {
            yield return context.AddEvidence(new CounterEvidence
            {
                Title = "Work items that wait in the thread pool's queues",
                Name = "queued-work-items",
                Value = queued,
                Unit = CounterUnit.Count,
            });
        }

        if (context.Runtime.ThreadPool is { CpuUtilization: > 0 and var utilization })
        {
            yield return context.AddEvidence(new CounterEvidence
            {
                Title = context.Dump.OS == DumpOS.Windows
                    ? "The machine's CPU use, as the thread pool measured it last"
                    : "The process's CPU use, as the thread pool measured it last, of the processors it may use",
                Name = "thread-pool-cpu-utilization",
                Value = utilization,
                Unit = CounterUnit.Percent,
            });
        }
    }

    /// <summary>
    /// The length of the longest input of the regular expression matches the threads run, read from the runner each
    /// thread's frames reference; null unless every thread runs a match, between its innermost frame and the program's,
    /// whose runner the heap holds, and no match has a timeout.
    /// </summary>
    private static int? RegexInput(RuleContext context, List<ThreadActivity> threads)
    {
        if (context.HeapState.Shortfall(HeapAccess.Objects) is not null)
        {
            return null;
        }

        int longest = 0;
        foreach (ThreadActivity activity in threads)
        {
            int programFrame = HotFrame(activity)!.Value.Index;
            if (!activity.Frames.Take(programFrame).Any(static f => f.Method?.Type.DisplayName?.StartsWith(RegexNamespace, StringComparison.Ordinal) == true))
            {
                return null;
            }

            ClrObject runner = activity.Thread.EnumerateStackRoots().Select(static r => r.Object)
                .FirstOrDefault(static o => o is { IsValid: true, Type: { } type } && ClrMapping.DerivesFrom(type, RegexRunner));
            if (!runner.IsValid || !runner.TryReadField("_checkTimeout", out bool timesOut) || timesOut ||
                !runner.TryReadField("runtextbeg", out int start) || !runner.TryReadField("runtextend", out int end) || end < start)
            {
                return null;
            }

            longest = Math.Max(longest, end - start);
        }

        return longest;
    }
}
