// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Code;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>DM0008: many threads outside the thread pool run one method of the program or of a library.</summary>
/// <param name="minThreads">How many threads of one method make a finding; a lower bar than the pool's holds for the pool too.</param>
/// <param name="maxFindings">The most findings; tests raise it to see every method that starts many threads.</param>
internal sealed class ExcessiveThreadsRule(int minThreads = ExcessiveThreadsRule.MinThreads, int maxFindings = HeapFindings.MaxFindings) : IRule
{
    // A fixed pool of one or two dedicated workers per core stays below this on a machine of up to 48 cores, and so does a
    // thread for each of some tens of devices or consumers, which costs little; a thread for each connection or item of
    // work grows past it with the load.
    internal const int MinThreads = 100;

    // Threads of the pool that one method blocks. The rest of the program shares the pool, which has far fewer by default.
    internal const int MinPoolThreads = 50;

    // From here a group of threads is a fact that the verdict repeats, though no finding.
    private const int NotableThreads = 50;

    // Stacks cited for the threads of one method.
    internal const int MaxStacks = 3;

    private readonly int _minThreads = minThreads >= 2 ? minThreads : throw new ArgumentOutOfRangeException(nameof(minThreads));
    private readonly int _maxFindings = maxFindings >= 1 ? maxFindings : throw new ArgumentOutOfRangeException(nameof(maxFindings));

    private readonly int _minPoolThreads = Math.Min(minThreads, MinPoolThreads);

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0008",
        Title = "Excessive threads",
        Problem = "excessive-threads",
        Cost = RuleCost.Stacks,
        HeapAccess = HeapAccess.None,
        Description =
            $"Reports {minThreads} or more threads outside the thread pool that run one method, as when a server "
            + "dedicates a thread to each client, request or item of work. Each thread reserves a stack of its own and "
            + "the operating system schedules it, so their number follows the load instead of the machine, and most of "
            + "them wait. The method is the outermost one of the program on the stack; where a library runs the threads "
            + "with no method of the program on them, as Rx does for observers on the task pool, the outermost one of "
            + $"the library. Thread-pool threads are not counted. One finding per method, at most {maxFindings} findings, "
            + $"most threads first. Also reports {Math.Min(minThreads, MinPoolThreads)} or more threads of the thread pool that one method of the program "
            + "blocks at the same time, asleep, waiting for a signal or in synchronous I/O, when no other finding is about "
            + "that method: a parallel loop without a limit over calls that block, with the pool's minimum raised, starts a "
            + $"thread for each call. When the dump holds the heap, {ThreadsOfDroppedObjects.MinThreads} threads of a library are enough if each works "
            + "for an object of the library that has to be disposed and that nothing but the thread references any more.",
        MessageFormat = CompositeFormat.Parse("{0} outside the thread pool run {1} with the same stack."),
        OtherMessageFormats = [OneMethod, PoolThreads, ThreadsOfDroppedObjects.Message],
    };

    private static readonly CompositeFormat OneMethod = CompositeFormat.Parse("{0} outside the thread pool run {1}.");

    private static readonly CompositeFormat PoolThreads = CompositeFormat.Parse("{0} of the thread pool are blocked in {1} at the same time.");

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        // The threads of each method, by their stacks, the thread pool's and the runtime's own left out.
        Dictionary<string, List<(ThreadActivity Thread, ThreadGroupEvidence Group)>> stacks = new(StringComparer.Ordinal);
        foreach (ThreadActivity activity in context.Stacks.Activities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (activity.IsThreadPoolThread || activity.Thread.IsFinalizer || activity.Thread.IsGc ||
                context.Stacks.GroupOf(activity.Thread) is not { } group || (StartedIn(group.Frames) ?? StartedInLibrary(group.Frames)) is not { } method)
            {
                continue;
            }

            if (!stacks.TryGetValue(method, out var threads))
            {
                stacks.Add(method, threads = []);
            }

            threads.Add((activity, group));
        }

        List<Started> started = [.. stacks
            .Select(static s => new Started(s.Key, s.Value.Count, [.. s.Value
                .CountBy<(ThreadActivity, ThreadGroupEvidence Group), ThreadGroupEvidence>(static t => t.Group, ReferenceEqualityComparer.Instance)
                .OrderByDescending(static g => g.Value)
                .Select(static g => g.Key)]))
            .OrderByDescending(static s => s.Threads)
            .ThenBy(static s => s.Method, StringComparer.Ordinal)];
        var many = started.Where(s => s.Threads >= _minThreads).Take(_maxFindings).ToList();
        List<Finding> pool = [.. BlockedPoolThreads(context).Take(_maxFindings - many.Count).Select(g => ReportPool(context, g.Key, [.. g]))];
        OutcomeReason? heapShortfall = context.HeapState.Shortfall(HeapAccess.Objects);
        IEnumerable<(Started Started, ClrModule Library)> ofLibraries = started
            .Where(s => s.Threads >= ThreadsOfDroppedObjects.MinThreads && s.Threads < _minThreads)
            .Select(s => (s, Library: ThreadsOfDroppedObjects.LibraryOf(context, s.Method, stacks[s.Method][0].Thread)))
            .Where(static s => s.Library is not null)!;
        List<Finding> dropped = heapShortfall is not null ? [] : [.. ofLibraries
            .Select(s => ThreadsOfDroppedObjects.Find(context, s.Library, s.Started.Method, [.. stacks[s.Started.Method].Select(static t => t.Thread)], s.Started.Stacks, cancellationToken))
            .OfType<Finding>()
            .Take(_maxFindings - many.Count - pool.Count)];
        if (many.Count == 0 && pool.Count == 0 && dropped.Count == 0)
        {
            // A damaged dump can hold fewer of the threads than there were.
            if (started is [var most, ..] && most.Threads >= _minThreads / 2 && most.Threads + context.Stacks.LostThreads + context.Stacks.LostStacks >= _minThreads && context.Damage() is { } damage)
            {
                return new Detected([Report(context, most, damage)]);
            }

            if (heapShortfall is { } code && ofLibraries.Select(static s => s.Started).FirstOrDefault() is { } notChecked)
            {
                return new Inconclusive(
                    code,
                    $"{Count(notChecked.Threads)} threads outside the thread pool run {notChecked.Method}, a method of a library. "
                        + $"Whether anything but the threads still references what they work for was not checked, because {context.HeapState.Explain(code)}.");
            }

            if (started.Count == 0)
            {
                return new RuledOut("No thread outside the thread pool runs a method of the program or of a library.");
            }

            Started largest = started[0];
            if (largest.Threads == 1)
            {
                return new RuledOut("No two threads outside the thread pool run the same method of the program or of a library.");
            }

            return new RuledOut(string.Create(
                CultureInfo.InvariantCulture,
                $"At most {Count(largest.Threads)} threads outside the thread pool run the same method, {largest.Method}; a finding needs {_minThreads}."))
            {
                EvidenceIds = [.. largest.Stacks.Take(MaxStacks).Select(context.AddEvidence)],
                Subjects = [Subject.Method(largest.Method)],
                Notable = largest.Threads >= NotableThreads
                    ? string.Format(CultureInfo.InvariantCulture, largest.Stacks.Count == 1 ? Descriptor.MessageFormat : OneMethod, $"{Count(largest.Threads)} threads", largest.Method)
                    : null,
                RestsOnObjects = ofLibraries.Any(),
            };
        }

        return new Detected([.. pool, .. many.Select(s => Report(context, s)), .. dropped]);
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
        string starter = SourceName.Of(outermost);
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

    /// <param name="context">The dump.</param>
    /// <param name="started">The threads.</param>
    /// <param name="damage">What a damaged dump lost, when these threads are enough only with those that it lost.</param>
    private static Finding Report(RuleContext context, Started started, Inconclusive? damage = null)
    {
        (string method, int threads, IReadOnlyList<ThreadGroupEvidence> stacks) = started;
        bool oneStack = stacks.Count == 1;
        List<string> stackIds = [.. stacks.Take(MaxStacks).Select(context.AddEvidence)];
        string countId = context.AddEvidence(new CounterEvidence
        {
            Title = $"Threads outside the thread pool that run {method}{(oneStack ? " with the same stack" : "")}",
            Name = oneStack ? "threads-with-one-stack" : "threads-with-one-method",
            Value = threads,
            Unit = CounterUnit.Count,
        });

        return context.CreateFinding(
            FindingRole.Cause,
            Severity.Medium,
            damage is null ? Confidence.Medium : Confidence.Low,
            arguments:
            [
                new MessageArgument { Text = $"{Count(threads)} threads", EvidenceId = countId },
                new MessageArgument { Text = method, EvidenceId = stackIds[0] },
            ],
            subjects: [Subject.Method(method)],
            evidenceIds: [countId, .. stackIds],
            messageFormat: oneStack ? null : OneMethod,
            doubt: (damage is null ? "" : $"{damage.Reason} The finding counts them as threads that run this method too. ")
                + $"One dump shows one moment, and {MinThreads} threads is a rule of thumb: a fixed pool of workers sized for a large machine looks the same."
                + (ClrMapping.IsToken(method)
                    ? $" Neither the dump nor this machine has the code of {method[..method.LastIndexOf('!')]}, so nothing tells whether the method is only a lambda or a local function that calls different ones on these threads."
                    : ""));
    }

    /// <summary>
    /// The method of the program that the threads were started in: the outermost frame of the program that the compiler
    /// did not generate, so a lambda that starts a thread names the method it calls; else the outermost local function,
    /// as top-level statements make; else the outermost generated method. Null when no frame is the program's.
    /// </summary>
    internal static string? StartedIn(IReadOnlyList<Frame> frames) => Outermost(frames, static f => RuleSupport.IsProgramFrame(f.Name!, f.Module));

    /// <summary>
    /// The method of a library that the threads were started in, chosen as <see cref="StartedIn"/> does, where no method of
    /// the program is on the stack; every named method outside .NET's core library counts. Null when there is none.
    /// </summary>
    internal static string? StartedInLibrary(IReadOnlyList<Frame> frames) => Outermost(
        frames,
        static f => f.Module is { } module && !module.Equals("System.Private.CoreLib.dll", StringComparison.OrdinalIgnoreCase) && !module.Equals("mscorlib.dll", StringComparison.OrdinalIgnoreCase) &&
            !f.Name!.StartsWith("?.", StringComparison.Ordinal) && !f.Name.EndsWith(".?", StringComparison.Ordinal));

    private static string? Outermost(IReadOnlyList<Frame> frames, Func<Frame, bool> counts)
    {
        string? generated = null;
        bool localFunction = false;
        for (int i = frames.Count - 1; i >= 0; i--)
        {
            if (frames[i] is not { Kind: FrameKind.Managed, Name: { } name } frame || !counts(frame))
            {
                continue;
            }

            if (!frame.IsMadeByCompiler && !IsGenerated(name))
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

    /// <summary>Threads that one method was started on, and their different stacks, the one with the most threads first.</summary>
    private sealed record Started(string Method, int Threads, IReadOnlyList<ThreadGroupEvidence> Stacks);
}
