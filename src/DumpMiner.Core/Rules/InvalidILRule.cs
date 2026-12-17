// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>
/// DM0014: a method's IL is broken where the runtime meets it: the runtime threw because it could not compile the IL, or
/// a thread runs IL a profiler gave a method that puts values of the wrong type where the code uses them.
/// </summary>
internal sealed class InvalidILRule : IRule
{
    private const int MaxFindings = 10;

    // What the runtime throws when it cannot compile a method or resolve what its IL names. TypeLoadException's
    // EntryPointNotFoundException and DllNotFoundException are about native libraries, not IL, so they are not here.
    private static readonly HashSet<string> CompileFailures = new(StringComparer.Ordinal)
    {
        "System.InvalidProgramException",
        "System.BadImageFormatException",
        "System.TypeLoadException",
        "System.MissingMethodException",
        "System.MissingFieldException",
        "System.MissingMemberException",
        "System.MethodAccessException",
        "System.FieldAccessException",
        "System.TypeAccessException",
        "System.MemberAccessException",
        "System.Security.VerificationException",
    };

    private static readonly CompositeFormat Unexplained = CompositeFormat.Parse("{0} threw {1} where the runtime compiles it from {2}, and the check of that IL found no problem the runtime throws it for.");
    private static readonly CompositeFormat Running = CompositeFormat.Parse("Thread {0} runs {1}, and {2} is not type-safe: {3}");

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0014",
        Title = "Invalid IL",
        Problem = "invalid-il",
        Cost = RuleCost.Heap,
        HeapAccess = HeapAccess.Objects,
        Description =
            "Reports methods whose IL is broken where the runtime meets it, as IL that a profiler or an IL rewriter "
            + "writes can be. It reads the IL the runtime compiles each method from, a body a profiler gave it included, "
            + "and checks it as the method view does: the header, the local signature, every token, how the exception "
            + "clauses nest, and the evaluation stack and its types at every instruction. It reports an exception the "
            + "runtime throws when it cannot compile a method, such as InvalidProgramException, BadImageFormatException, "
            + "TypeLoadException or MissingMethodException, whose innermost frame is the method, when the check finds a "
            + "problem the runtime throws it for: high confidence. When the method runs IL a profiler gave it and the "
            + "check finds no such problem, the finding has medium confidence. It also reports a thread that runs a "
            + "method whose IL a profiler gave it and that puts values of the wrong type where the code uses them, "
            + "which the JIT compiler compiles as written: such code reads memory as what it is not. Exceptions held by "
            + $"threads are read from every dump; those on the heap only where the dump holds it. At most {MaxFindings} findings.",
        MessageFormat = CompositeFormat.Parse("{0} threw {1} because of a problem in {2}: {3}"),
        OtherMessageFormats = [Unexplained, Running],
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.Session is not { } session)
        {
            return RuleContext.RuntimeNotSupported("The rule needs the dump open to read methods' IL.");
        }

        var checks = new Dictionary<ulong, Checked>();
        List<Finding> findings = [];
        List<CausalLink> links = [];
        List<string> examined = [];
        foreach (Thrown thrown in Exceptions(context, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (findings.Count == MaxFindings)
            {
                break;
            }

            Checked check = CheckOf(session, thrown.Method, checks);
            ILProblem[] reasons = [.. check.Problems.Where(p => Explains(p, thrown.Type))];
            if (reasons.Length == 0 && check.Origin is not (MethodILOrigin.Profiler or MethodILOrigin.Rejit))
            {
                examined.Add($"{thrown.Type} in {check.Evidence.Method.Signature ?? check.Evidence.Method.Name}");
                continue;
            }

            Finding finding = Report(context, thrown, check, reasons);
            findings.Add(finding);
            links.AddRange(context.PriorFindings
                .Where(f => f.Problem is "unhandled-exception" or "exception-in-flight" && thrown.Thread is { } thread
                    && f.Subjects.Contains(Subject.Thread(thread.ManagedThreadId)) && f.Subjects.Contains(Subject.Type(thrown.Type)))
                .Select(f => new CausalLink { From = finding.Id, To = f.Id, Relation = CausalRelation.Causes }));
        }

        foreach ((ThreadActivity activity, ClrMethod method, Checked check) in RunningUnsafe(context, session, checks, cancellationToken))
        {
            if (findings.Count == MaxFindings)
            {
                break;
            }

            findings.Add(ReportRunning(context, activity, method, check));
        }

        if (findings.Count > 0)
        {
            return new Detected(findings) { Links = links };
        }

        return new RuledOut(examined.Count == 0
            ? "No thread holds, and the heap has no, exception the runtime throws when it cannot compile a method, and no thread runs IL a profiler gave a method that is not type-safe."
            : $"The check of the IL found no problem that explains {string.Join("; ", examined.Distinct(StringComparer.Ordinal).Take(3))}{(examined.Count > 3 ? "; ..." : string.Empty)}, and those methods run their module's IL, so code may have thrown them itself.");
    }

    /// <summary>
    /// The exceptions the runtime throws when it cannot compile a method, with the method in their innermost frame: those
    /// threads hold, then, where the dump holds the heap, those on it; one for each method and type.
    /// </summary>
    private static IEnumerable<Thrown> Exceptions(RuleContext context, CancellationToken cancellationToken)
    {
        var seen = new HashSet<(ulong, string)>();
        foreach (ThreadActivity activity in context.Stacks.Activities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (activity.Thread.CurrentException is { } exception && Of(exception, activity.Thread) is { } thrown && seen.Add((thrown.MethodDesc, thrown.Type)))
            {
                yield return thrown;
            }
        }

        if (context.HeapShortfall(HeapAccess.Objects) is not null)
        {
            yield break;
        }

        foreach (ClrObject obj in context.Instances.Of(InstanceKind.Exception))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (obj.Type?.Name is { } name && CompileFailures.Contains(name) && obj.AsException() is { } exception
                && Of(exception, thread: null) is { } thrown && seen.Add((thrown.MethodDesc, thrown.Type)))
            {
                yield return thrown;
            }
        }
    }

    private static Thrown? Of(ClrException exception, ClrThread? thread) =>
        exception.Type?.Name is { } type && CompileFailures.Contains(type)
            && exception.StackTrace.FirstOrDefault(static f => f.Method is not null)?.Method is { MethodDesc: not 0 } method
            ? new Thrown(exception, type, method, thread)
            : null;

    // Whether the runtime throws an exception of type for the problem.
    private static bool Explains(ILProblem problem, string type) =>
        problem.Exception == type
        || (problem.Effect == ILProblemEffect.Unresolved && problem.Exception is null && type is "System.MissingMethodException" or "System.MissingFieldException" or "System.MissingMemberException");

    private static Finding Report(RuleContext context, Thrown thrown, Checked check, ILProblem[] reasons)
    {
        string exceptionId = context.AddEvidence(new ExceptionEvidence
        {
            Title = thrown.Thread is { } thread
                ? string.Create(CultureInfo.InvariantCulture, $"{thrown.Type} on thread {thread.ManagedThreadId}")
                : $"{thrown.Type} at {Hex.Address(thrown.Exception.Address)}",
            Thread = thrown.Thread is { } on ? new ThreadRef { ManagedThreadId = on.ManagedThreadId, OSThreadId = on.OSThreadId } : null,
            Exception = ClrMapping.Exception(thrown.Exception),
        });
        string checkId = context.AddEvidence(check.Evidence);
        MethodRef named = check.Evidence.Method;
        string name = named.Signature ?? named.Name;
        List<Subject> subjects = [Subject.Method(named.Name), Subject.Type(thrown.Type)];
        if (thrown.Thread is { } holder)
        {
            subjects.Insert(0, Subject.Thread(holder.ManagedThreadId));
        }

        if (reasons.Length == 0)
        {
            return context.CreateFinding(
                FindingRole.Cause,
                Severity.High,
                Confidence.Medium,
                [
                    new MessageArgument { Text = name, EvidenceId = checkId },
                    new MessageArgument { Text = thrown.Type, EvidenceId = exceptionId },
                    new MessageArgument { Text = Whose(check), EvidenceId = checkId },
                ],
                subjects,
                [exceptionId, checkId],
                messageFormat: Unexplained,
                doubt: "The check found no problem the runtime throws this exception for; the JIT compiler rejects some IL that the check does not look for, and code can throw the exception itself.");
        }

        return context.CreateFinding(
            FindingRole.Cause,
            Severity.High,
            Confidence.High,
            [
                new MessageArgument { Text = name, EvidenceId = checkId },
                new MessageArgument { Text = thrown.Type, EvidenceId = exceptionId },
                new MessageArgument { Text = Whose(check), EvidenceId = checkId },
                new MessageArgument { Text = Describe(reasons[0], reasons.Length - 1), EvidenceId = checkId },
            ],
            subjects,
            [exceptionId, checkId]);
    }

    private static Finding ReportRunning(RuleContext context, ThreadActivity activity, ClrMethod method, Checked check)
    {
        string? stackId = context.AddStackOf(activity.Thread);
        string checkId = context.AddEvidence(check.Evidence);
        ILProblem first = check.Problems.First(static p => p.Effect == ILProblemEffect.TypeUnsafe);
        int more = check.Problems.Count(static p => p.Effect == ILProblemEffect.TypeUnsafe) - 1;
        MethodRef named = ClrMapping.Method(method);
        return context.CreateFinding(
            FindingRole.Cause,
            Severity.High,
            Confidence.High,
            [
                new MessageArgument { Text = RuleSupport.Id(activity.Thread), EvidenceId = stackId },
                new MessageArgument { Text = named.Signature ?? named.Name, EvidenceId = checkId },
                new MessageArgument { Text = Whose(check), EvidenceId = checkId },
                new MessageArgument { Text = Describe(first, more), EvidenceId = checkId },
            ],
            [Subject.Thread(activity.Thread.ManagedThreadId), Subject.Method(named.Name)],
            stackId is null ? [checkId] : [stackId, checkId],
            messageFormat: Running);
    }

    /// <summary>
    /// The threads that run a method whose IL a profiler gave it and that the check finds not type-safe, each method once,
    /// for the innermost thread that runs it. Only methods with such IL are checked, so ordinary stacks cost one question
    /// to the runtime's data access library for each method.
    /// </summary>
    private static IEnumerable<(ThreadActivity Activity, ClrMethod Method, Checked Check)> RunningUnsafe(RuleContext context, DumpSession session, Dictionary<ulong, Checked> checks, CancellationToken cancellationToken)
    {
        if (session.Dac is not { } dac)
        {
            yield break;
        }

        var asked = new Dictionary<ulong, bool>();
        foreach (ThreadActivity activity in context.Stacks.Activities)
        {
            foreach (ClrStackFrame frame in activity.Frames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (frame.Method is not { MethodDesc: not 0 } method || asked.ContainsKey(method.MethodDesc))
                {
                    continue;
                }

                bool rewritten = dac.RuntimeIL(method.MethodDesc, out _) is { HeaderAddress: not 0 };
                asked[method.MethodDesc] = rewritten;
                if (rewritten && CheckOf(session, method, checks) is { } check && check.Problems.Any(static p => p.Effect == ILProblemEffect.TypeUnsafe))
                {
                    yield return (activity, method, check);
                }
            }
        }
    }

    private static Checked CheckOf(DumpSession session, ClrMethod method, Dictionary<ulong, Checked> checks)
    {
        if (checks.TryGetValue(method.MethodDesc, out Checked? found))
        {
            return found;
        }

        (MethodIL? il, _, byte[]? body) = MethodBodyReader.ReadWithBody(session, method);
        (ILCheck? check, string? note) = ILVerification.Check(session, method, il, body);
        IReadOnlyList<ILProblem> problems = check?.Problems ?? [];
        ILProblem[] listed = [.. problems.Where(static p => p.Effect != ILProblemEffect.Unverifiable)];
        MethodRef named = ClrMapping.Method(method);
        var evidence = new ILCheckEvidence
        {
            Title = listed.Length == 0
                ? $"The IL of {named.Name}: no problem the runtime meets"
                : string.Create(CultureInfo.InvariantCulture, $"The IL of {named.Name}: {listed.Length:N0} problem{(listed.Length == 1 ? string.Empty : "s")} the runtime meets"),
            Method = named,
            Origin = il?.Origin,
            RejitId = il?.RejitId,
            Problems = listed,
            Unverifiable = problems.Count - listed.Length,
            Limits = check?.Limits ?? note,
        };
        return checks[method.MethodDesc] = new Checked(il?.Origin, listed, evidence);
    }

    private static string Whose(Checked check) => check.Origin switch
    {
        MethodILOrigin.Profiler => "the IL a profiler gave it",
        MethodILOrigin.Rejit => "the IL ReJIT gave it",
        _ => "its module's IL",
    };

    // A problem as the end of a sentence: where it is, what it is, and how many more there are.
    private static string Describe(ILProblem problem, int more)
    {
        string message = problem.Message.TrimEnd('.');
        message = message.Length > 0 ? char.ToLowerInvariant(message[0]) + message[1..] : message;
        string where = problem.Offset is { } offset ? $"at {ILDecoder.Label(offset)}, {message}" : message;
        return more > 0 ? string.Create(CultureInfo.InvariantCulture, $"{where}, and {more:N0} more.") : where + ".";
    }

    private sealed record Thrown(ClrException Exception, string Type, ClrMethod Method, ClrThread? Thread)
    {
        public ulong MethodDesc => Method.MethodDesc;
    }

    private sealed record Checked(MethodILOrigin? Origin, IReadOnlyList<ILProblem> Problems, ILCheckEvidence Evidence);
}
