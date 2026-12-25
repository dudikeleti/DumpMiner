// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Code;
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

    /// <summary>
    /// How many processors the process must keep busy for the verdict to name threads that run alone: a little less than
    /// one, as the thread pool measures them in whole percents of all of them.
    /// </summary>
    internal const double MinBusyProcessors = 0.75;

    /// <summary>How long a thread must have lived for its share of CPU time to count: a thread that just started has a share of almost anything.</summary>
    internal static readonly TimeSpan MinLifetime = TimeSpan.FromSeconds(10);

    private const string RegexNamespace = "System.Text.RegularExpressions.";
    private const string RegexRunner = "System.Text.RegularExpressions.RegexRunner";
    private const string SocketsNamespace = "System.Net.Sockets.";

    // The runtime puts these frames on the stack while it works for managed code itself: in a helper, as to allocate an object,
    // and when a method was called often enough to be compiled again, optimized.
    private static readonly FrozenSet<string> RuntimeWorkFrames = FrozenSet.Create(StringComparer.Ordinal, "DynamicHelperFrame", "CallCountingHelperFrame");

    // The namespaces whose calls into native code only compute. The namespace of certificates is not one, as checking a
    // certificate can wait for a download.
    private static readonly FrozenSet<string> WorkingNamespaces = FrozenSet.Create(
        StringComparer.Ordinal, "System.IO.Compression", "System.Globalization", "System.Security.Cryptography");

    // The classes through which .NET has OpenSSL encrypt a connection's data, which it does in memory.
    private static readonly FrozenSet<string> WorkingLibraries = FrozenSet.Create(StringComparer.Ordinal, "Interop+OpenSsl", "Interop+Ssl");

    private static readonly CompositeFormat RegexWithoutTimeout =
        CompositeFormat.Parse("{0} run a regular expression match without a timeout in {1} and wait for nothing.");

    private static readonly CompositeFormat InLibrary =
        CompositeFormat.Parse("{0} run {1}, called by {2}, and wait for nothing.");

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
            $"Reports {MinThreads} or more threads that run the same method of the program and wait for nothing: no frame on "
            + "the stack of each waits, sleeps or takes a lock, and its innermost frame is managed code, or native code that "
            + "only works, such as .NET's compression and cryptography or a socket call that never blocks. A loop that never "
            + "ends, a spin and a regular expression that backtracks look so, and each such thread keeps a processor busy. The "
            + "threads are grouped by the innermost method of the program on their stacks, which names the finding. When that "
            + "is a library's, the finding also names the method that called the library. When the heap shows that they run a "
            + "regular expression match without a timeout, the finding says so; when they are thread-pool threads, it cites "
            + "the work waiting in the pool's queues and the CPU use the pool measured. One thread alone is reported only when "
            + "the dump records that it spent "
            + $"{MinCpuPercent}% or more of its life on a processor, as a Windows minidump with thread times does. One finding "
            + $"per method, at most {MaxFindings} findings, most threads first.",
        MessageFormat = CompositeFormat.Parse("{0} run {1} and wait for nothing."),
        OtherMessageFormats = [RegexWithoutTimeout, InLibrary, MostlyOnCpu],
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        Dictionary<string, List<ThreadActivity>> running = new(StringComparer.Ordinal);
        foreach (ThreadActivity activity in context.Stacks.Activities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (HotFrame(activity) is { } frame)
            {
                string method = NameOf(frame.Method);
                if (!running.TryGetValue(method, out List<ThreadActivity>? threads))
                {
                    running.Add(method, threads = []);
                }

                threads.Add(activity);
            }
        }

        JoinCallers(running);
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

        // Two threads whose code is not shown can be in one method, and one can be in the method of a thread that is shown.
        int unseen = context.Stacks.Activities.Count(static a => a.RunsUnseenCode);
        if (unseen + Math.Min(alone.Count, 1) >= MinThreads)
        {
            return RuleSupport.UnseenCode(context, RuleSupport.Count(unseen, "thread runs", "threads run"), "whether threads run one method of the program and wait for nothing");
        }

        if (alone.Count == 0)
        {
            return new RuledOut(unseen == 0
                ? "No thread runs code of the program and waits for nothing."
                : "No thread is seen to run code of the program and wait for nothing. One thread runs code that the runtime's walk of its stack does not show, and one thread alone is no finding.");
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
        List<string> evidenceIds = context.AddStacksOf(alone.Take(3).Select(static t => t.Thread.Thread));
        string? notable = null;
        if (ProcessorsBusy(context) is { Busy: >= MinBusyProcessors } use)
        {
            evidenceIds.Add(AddPoolCpuUse(context));
            notable = string.Create(CultureInfo.InvariantCulture, $"{which}, and the process kept about {use.Busy:0.0} of {use.Count} processors busy when the thread pool last measured it.");
        }

        return new RuledOut($"{which}. One dump cannot tell work that ends from a loop that does not, so a finding needs {MinThreads} threads in one method, or {or}.")
        {
            Notable = notable,
            EvidenceIds = evidenceIds,
            Subjects = [.. alone.Take(3).Select(static t => Subject.Method(t.Method)).Distinct()],
        };
    }

    /// <summary>
    /// Moves each thread that is alone in its method to the threads that run a method which called it: threads in one loop
    /// can be caught in the loop itself and in what it calls.
    /// </summary>
    private static void JoinCallers(Dictionary<string, List<ThreadActivity>> running)
    {
        foreach (string method in running.Where(static g => g.Value.Count == 1).Select(static g => g.Key).Order(StringComparer.Ordinal).ToArray())
        {
            if (running[method] is [var alone] && ProgramMethods(alone).Select(NameOf).FirstOrDefault(m => m != method && running.ContainsKey(m)) is { } caller)
            {
                running[caller].Add(alone);
                running.Remove(method);
            }
        }
    }

    private static string NameOf(ClrMethod method) => SourceName.Of(method.Type.DisplayName ?? "?", method.Name ?? "?");

    private static bool IsProgram(ClrMethod method) => RuleSupport.IsProgramFrame(ClrMapping.MethodName(method), ClrMapping.FileName(method.Type.Module.Name));

    /// <summary>The methods of the program on a thread's stack, innermost first.</summary>
    private static IEnumerable<ClrMethod> ProgramMethods(ThreadActivity activity) => activity.Frames.Select(static f => f.Method).OfType<ClrMethod>().Where(IsProgram);

    /// <summary>
    /// The innermost method on the stacks of all threads that is outside the module of <paramref name="method"/>, which all of
    /// them run: who called a library. Null when the method is in the module of the entry point that a thread's stack
    /// starts in, which is the program itself, when no stack shows one, and when the threads share no such method.
    /// </summary>
    private static string? CallerOfLibrary(RuleContext context, string method, List<ThreadActivity> threads)
    {
        ClrModule? library = ProgramMethods(threads[0]).FirstOrDefault(m => NameOf(m) == method)?.Type.Module;
        ClrModule? program = context.Stacks.Activities.Select(static a => ProgramMethods(a).LastOrDefault())
            .FirstOrDefault(static m => m?.Name is { } name && ThreadTable.IsEntryPointName(name))?.Type.Module;
        if (library is null || program is null || library.Address == program.Address)
        {
            return null;
        }

        HashSet<string>[] others = [.. threads.Skip(1).Select(static t => ProgramMethods(t).Select(NameOf).ToHashSet(StringComparer.Ordinal))];
        return ProgramMethods(threads[0]).Where(m => m.Type.Module.Address != library.Address).Select(NameOf).FirstOrDefault(m => others.All(o => o.Contains(m)));
    }

    /// <summary>
    /// Whether a thread runs and waits for nothing. No frame makes a call that the classifier knows to block, as the spin
    /// before a wait does, and the innermost frame is managed code, a method or code the runtime made at run time such as a
    /// compiled regular expression. A frame of the runtime there marks a call into native code, which may wait, unless
    /// <see cref="OnlyWorks"/> knows the call. The stub that makes the call has no name in a minidump that .NET 10 writes on
    /// Windows.
    /// </summary>
    internal static bool WaitsForNothing(ThreadActivity activity)
    {
        if (activity is not { Blocking: Blocking.None, WaitsForTask: false, Frames: [{ } innermost, ..] frames })
        {
            return false;
        }

        return innermost.Kind == ClrStackFrameKind.ManagedMethod
            || innermost.FrameName is { } frame && RuntimeWorkFrames.Contains(frame)
            || OnlyWorks(frames.SkipWhile(static f => f.Kind != ClrStackFrameKind.ManagedMethod || f.Method is null).Select(static f => f.Method).TakeWhile(static m => m is not null && !IsProgram(m))
                .Select(static m => (m!.Type.DisplayName ?? "?", m.Name ?? "?")));
    }

    /// <summary>
    /// Whether .NET's own methods at the top of a stack, innermost first, make a call into native code that works and never
    /// waits: compression, cryptography and text functions, the allocation of an object, and a socket's operation of an
    /// async method, for which the operating system answers at once, if only that there is nothing yet.
    /// </summary>
    internal static bool OnlyWorks(IEnumerable<(string Type, string Method)> called)
    {
        bool inCaller = false;
        foreach ((string type, string method) in called)
        {
            if (type.StartsWith(SocketsNamespace, StringComparison.Ordinal) && SourceName.Of(type, method).EndsWith("Async", StringComparison.Ordinal))
            {
                return true;
            }

            // The method that makes the call comes after the classes that declare native functions, which optimized code
            // leaves out.
            if (!inCaller && (WorkingLibraries.Contains(type) || WorkingNamespaces.Contains(NamespaceOf(type))
                || type == "System.RuntimeTypeHandle" && method.Contains("InternalAlloc", StringComparison.Ordinal)))
            {
                return true;
            }

            inCaller |= !type.StartsWith("Interop", StringComparison.Ordinal);
        }

        return false;
    }

    private static string NamespaceOf(string type)
    {
        int end = type.AsSpan().IndexOfAny("+<[");
        int dot = type.AsSpan(0, end < 0 ? type.Length : end).LastIndexOf('.');
        return dot < 0 ? "" : type[..dot];
    }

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
            if (activity.Frames[i].Method is { } method && IsProgram(method))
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

        string? caller = longestInput is null ? CallerOfLibrary(context, method, threads) : null;
        List<MessageArgument> arguments =
        [
            new() { Text = $"{Count(threads.Count)} threads", EvidenceId = countId },
            new() { Text = method, EvidenceId = stackIds[0] },
        ];
        if (caller is not null)
        {
            arguments.Add(new() { Text = caller, EvidenceId = stackIds[0] });
        }

        // Threads at ordinary work that ends look the same in one dump, so only CPU time that fills the threads' lives
        // raises the confidence. A match without a timeout can backtrack for good, but a long one that ends looks the
        // same, and the heap that shows it is not in every dump, so it changes the message, not the confidence.
        return context.CreateFinding(
            FindingRole.Cause,
            Severity.Medium,
            cpuShare >= MinCpuPercent ? Confidence.Medium : Confidence.Low,
            arguments,
            subjects: caller is null ? [Subject.Method(method)] : [Subject.Method(method), Subject.Method(caller)],
            evidenceIds: evidenceIds,
            messageFormat: longestInput is not null ? RegexWithoutTimeout : caller is not null ? InLibrary : null,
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

        if (context.Runtime.ThreadPool is { CpuUtilization: > 0 })
        {
            yield return AddPoolCpuUse(context);
        }
    }

    private static string AddPoolCpuUse(RuleContext context) => context.AddEvidence(new CounterEvidence
    {
        Title = context.Dump.OS == DumpOS.Windows
            ? "The machine's CPU use, as the thread pool measured it last"
            : "The process's CPU use, as the thread pool measured it last, of the processors it may use",
        Name = "thread-pool-cpu-utilization",
        Value = context.Runtime.ThreadPool!.CpuUtilization,
        Unit = CounterUnit.Percent,
    });

    /// <summary>
    /// How many processors the process kept busy when the thread pool last measured it, and how many it may use; null on
    /// Windows, where the pool measures the whole machine, and when the pool has not measured.
    /// </summary>
    private static (double Busy, int Count)? ProcessorsBusy(RuleContext context) =>
        context.Dump.OS != DumpOS.Windows && context.Runtime.ThreadPool is { CpuUtilization: > 0 and var percent }
            && context.Runtime.BaseClassLibrary.GetTypeByName("System.Environment")?.GetStaticFieldByName("<ProcessorCount>k__BackingField") is { } field
            && context.Runtime.AppDomains.FirstOrDefault() is { } domain && field.Read<int>(domain) is > 0 and var count
            ? (percent * count / 100.0, count)
            : null;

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
