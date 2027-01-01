// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>
/// DM0014: a method's IL is broken where the runtime meets it: the runtime threw because it could not compile the IL, a
/// method threw while it runs IL a profiler gave it that is not type-safe, a thread runs such IL, or a profiler gave a
/// method IL that fails or is not type-safe though nothing has met it yet.
/// </summary>
internal sealed class InvalidILRule : IRule
{
    private const int MaxFindings = 30;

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

    // What code that is not type-safe throws when it uses a value as what it is not.
    private static readonly HashSet<string> UnsafeSymptoms = new(StringComparer.Ordinal)
    {
        "System.NullReferenceException",
        "System.AccessViolationException",
        "System.InvalidCastException",
    };

    private static readonly CompositeFormat Unexplained = CompositeFormat.Parse("{0} threw {1} where the runtime compiles it from {2}, and the check of that IL found no problem the runtime throws it for.");
    private static readonly CompositeFormat Unchecked = CompositeFormat.Parse("{0} threw {1} where the runtime compiles it from {2}, which could not be checked.");
    private static readonly CompositeFormat Running = CompositeFormat.Parse("Thread {0} runs {1}, and {2} is not type-safe: {3}");
    private static readonly CompositeFormat ThrewUnsafe = CompositeFormat.Parse("{0} threw {1} while it runs {2}, which is not type-safe: {3}");
    private static readonly CompositeFormat Fails = CompositeFormat.Parse("{0} has {1}, which fails when the method is called: {2}");
    private static readonly CompositeFormat Unsafe = CompositeFormat.Parse("{0} has {1}, which is not type-safe and runs as written: {2}");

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
            + "which the JIT compiler compiles as written: such code reads memory as what it is not, and a "
            + "NullReferenceException, AccessViolationException or InvalidCastException such a method threw. Last, it "
            + "checks every method a profiler gave IL, those found by ReJIT and, on .NET 11 and later, those given a body "
            + "with SetILFunctionBody, and reports IL that fails or is not type-safe though nothing has met it yet. "
            + "Exceptions held by threads are read from every dump; those on the heap only where the dump holds it. "
            + $"At most {MaxFindings} findings.",
        MessageFormat = CompositeFormat.Parse("{0} threw {1} because of a problem in {2}: {3}"),
        OtherMessageFormats = [Unexplained, Unchecked, Running, ThrewUnsafe, Fails, Unsafe],
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.Session is not { } session)
        {
            return RuleContext.RuntimeNotSupported("The rule needs the dump open to read methods' IL.");
        }

        var checks = new Dictionary<ulong, Checked>();
        var rewritten = new RewrittenMethods(session.Dac);
        var reported = new HashSet<ulong>();
        List<Finding> findings = [];
        List<CausalLink> links = [];
        List<string> examined = [];
        List<ClrMethod> notChecked = [];
        foreach (Thrown thrown in Exceptions(context, rewritten, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (findings.Count == MaxFindings)
            {
                break;
            }

            Checked check = CheckOf(session, thrown.Method, checks);
            bool symptom = UnsafeSymptoms.Contains(thrown.Type);
            ILProblem[] reasons = [.. check.Problems.Where(p => symptom ? p.Effect == ILProblemEffect.TypeUnsafe : Explains(p, thrown.Type))];
            if (reasons.Length == 0 && (symptom || check.Origin is not (MethodILOrigin.Profiler or MethodILOrigin.Rejit)))
            {
                if (check.IsMissing)
                {
                    notChecked.Add(thrown.Method);
                }
                else if (!symptom)
                {
                    examined.Add($"{thrown.Type} in {check.Evidence.Method.Signature ?? check.Evidence.Method.Name}");
                }

                continue;
            }

            reported.Add(thrown.MethodDesc);
            Finding finding = Report(context, thrown, check, reasons, symptom);
            findings.Add(finding);
            links.AddRange(context.PriorFindings
                .Where(f => f.Problem is "unhandled-exception" or "exception-in-flight" && thrown.Thread is { } thread
                    && f.Subjects.Contains(Subject.Thread(thread.ManagedThreadId)) && f.Subjects.Contains(Subject.Type(thrown.Type)))
                .Select(f => new CausalLink { From = finding.Id, To = f.Id, Relation = CausalRelation.Causes }));
        }

        foreach ((ThreadActivity activity, ClrMethod method, Checked check) in RunningUnsafe(context, session, rewritten, checks, cancellationToken))
        {
            if (findings.Count == MaxFindings)
            {
                break;
            }

            reported.Add(method.MethodDesc);
            findings.Add(ReportRunning(context, activity, method, check));
        }

        HashSet<ClrModule> damaged = [.. session.Runtime?.EnumerateModules().Where(static m => !m.IsDynamic && FieldRecords.LacksMethods(m)) ?? []];
        foreach (ClrMethod method in Rewritten(session, damaged, cancellationToken))
        {
            if (findings.Count == MaxFindings)
            {
                break;
            }

            if (!reported.Add(method.MethodDesc))
            {
                continue;
            }

            Checked check = CheckOf(session, method, checks);
            if (check.IsMissing)
            {
                notChecked.Add(method);
            }
            else if (check.Problems.Any(static p => p.Effect is ILProblemEffect.Rejected or ILProblemEffect.Unresolved or ILProblemEffect.Throws or ILProblemEffect.TypeUnsafe))
            {
                findings.Add(ReportLatent(context, check));
            }
        }

        if (findings.Count > 0)
        {
            return new Detected(findings) { Links = links };
        }

        if (notChecked.Count > 0)
        {
            string[] files = [.. notChecked.Select(MetadataNames.MissingFileOf).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];
            return new Inconclusive(
                OutcomeReason.ImageNotFound,
                $"{RuleSupport.Count(notChecked.Count, "method", "methods")} with IL that a profiler gave, or that threw an exception the runtime throws for IL it cannot compile, could not be checked: "
                    + $"neither the dump nor this machine has the code of {RuleSupport.List(files)}, which the check needs.");
        }

        if (damaged.Count > 0)
        {
            return new Inconclusive(
                OutcomeReason.DumpDamaged,
                $"The dump is damaged: it lost methods of {RuleSupport.List([.. damaged.Select(static m => Path.GetFileName(m.Name) ?? "a module without a name").Distinct()])}, so whether a profiler gave any of them IL cannot be told.");
        }

        return new RuledOut(examined.Count == 0
            ? "No thread holds an InvalidProgramException or another exception the runtime throws for IL it cannot compile, and none is on the heap. No thread runs IL that a profiler gave and that is not type-safe. Of the bodies a profiler gave methods that the dump lists, none fails or is not type-safe."
            : $"The check of the IL found no problem that explains {string.Join("; ", examined.Distinct(StringComparer.Ordinal).Take(3))}{(examined.Count > 3 ? "; ..." : string.Empty)}, and those methods run their module's IL, so code may have thrown them itself.");
    }

    /// <summary>
    /// The exceptions the runtime throws when it cannot compile a method, and those code that is not type-safe throws whose
    /// innermost method runs IL a profiler gave it, with the method in their innermost frame: those threads hold, then,
    /// where the dump holds the heap, those on it; one for each method and type.
    /// </summary>
    private static IEnumerable<Thrown> Exceptions(RuleContext context, RewrittenMethods rewritten, CancellationToken cancellationToken)
    {
        var seen = new HashSet<(ulong, string)>();
        foreach (ThreadActivity activity in context.Stacks.Activities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (activity.Thread.LastThrown is { } exception && Of(exception, activity.Thread, rewritten) is { } thrown && seen.Add((thrown.MethodDesc, thrown.Type)))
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
            if (obj.Type?.DisplayName is { } name && (CompileFailures.Contains(name) || UnsafeSymptoms.Contains(name)) && obj.AsException() is { } exception
                && Of(exception, thread: null, rewritten) is { } thrown && seen.Add((thrown.MethodDesc, thrown.Type)))
            {
                yield return thrown;
            }
        }
    }

    private static Thrown? Of(ClrException exception, ClrThread? thread, RewrittenMethods rewritten) =>
        exception.Type?.DisplayName is { } type && (CompileFailures.Contains(type) || UnsafeSymptoms.Contains(type))
            && ExceptionStack.Frames(exception).FirstOrDefault(static f => f.Method is not null)?.Method is { MethodDesc: not 0 } method
            && (CompileFailures.Contains(type) || rewritten.Has(method))
            ? new Thrown(exception, type, method, thread)
            : null;

    // Whether the runtime throws an exception of type for the problem.
    private static bool Explains(ILProblem problem, string type) =>
        problem.Exception == type
        || (problem.Effect == ILProblemEffect.Unresolved && problem.Exception is null && type is "System.MissingMethodException" or "System.MissingFieldException" or "System.MissingMemberException");

    private static Finding Report(RuleContext context, Thrown thrown, Checked check, ILProblem[] reasons, bool symptom)
    {
        string exceptionId = context.AddEvidence(new ExceptionEvidence
        {
            Title = thrown.Thread is { } thread
                ? string.Create(CultureInfo.InvariantCulture, $"{thrown.Type} on thread {thread.ManagedThreadId}")
                : $"{thrown.Type} at {Hex.Address(thrown.Exception.Address)}",
            Thread = thrown.Thread is { } on ? new ThreadRef { ManagedThreadId = on.ManagedThreadId, OSThreadId = on.OSThreadId } : null,
            Exception = context.Describe(thrown.Exception),
        });
        string checkId = context.AddEvidence(check.Evidence);
        string name = check.Evidence.Method.Name;
        List<Subject> subjects = [Subject.Method(name), Subject.Type(thrown.Type), .. reasons.Length > 0 ? Quoted(context, reasons[0]) : []];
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
                [.. subjects.Distinct()],
                [exceptionId, checkId],
                messageFormat: check.IsMissing ? Unchecked : Unexplained,
                doubt: check.IsMissing
                    ? $"Neither the dump nor this machine has the code of {MetadataNames.MissingFileOf(thrown.Method)}, which the check of the IL needs, and code can throw the exception itself."
                    : "The check found no problem the runtime throws this exception for; the JIT compiler rejects some IL that the check does not look for, and code can throw the exception itself.");
        }

        if (symptom)
        {
            return context.CreateFinding(
                FindingRole.Cause,
                Severity.High,
                Confidence.Medium,
                [
                    new MessageArgument { Text = name, EvidenceId = checkId },
                    new MessageArgument { Text = thrown.Type, EvidenceId = exceptionId },
                    new MessageArgument { Text = Whose(check), EvidenceId = checkId },
                    new MessageArgument { Text = Describe(reasons[0], reasons.Length - 1), EvidenceId = checkId },
                ],
                [.. subjects.Distinct()],
                [exceptionId, checkId],
                messageFormat: ThrewUnsafe,
                doubt: "The IL uses a value as a type it is not, which the runtime runs as written; whether the exception came from that place or from other code in the method is not proven.");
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
            [.. subjects.Distinct()],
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
                new MessageArgument { Text = named.Name, EvidenceId = checkId },
                new MessageArgument { Text = Whose(check), EvidenceId = checkId },
                new MessageArgument { Text = Describe(first, more), EvidenceId = checkId },
            ],
            [.. new[] { Subject.Thread(activity.Thread.ManagedThreadId), Subject.Method(named.Name) }.Concat(Quoted(context, first)).Distinct()],
            stackId is null ? [checkId] : [stackId, checkId],
            messageFormat: Running);
    }

    private static Finding ReportLatent(RuleContext context, Checked check)
    {
        string checkId = context.AddEvidence(check.Evidence);
        ILProblem[] failing = [.. check.Problems.Where(static p => p.Effect is ILProblemEffect.Rejected or ILProblemEffect.Unresolved or ILProblemEffect.Throws)];
        ILProblem[] shown = failing.Length > 0 ? failing : [.. check.Problems.Where(static p => p.Effect == ILProblemEffect.TypeUnsafe)];
        MethodRef named = check.Evidence.Method;
        return context.CreateFinding(
            FindingRole.Separate,
            Severity.Medium,
            Confidence.High,
            [
                new MessageArgument { Text = named.Name, EvidenceId = checkId },
                new MessageArgument { Text = Whose(check), EvidenceId = checkId },
                new MessageArgument { Text = Describe(shown[0], shown.Length - 1), EvidenceId = checkId },
            ],
            [.. new[] { Subject.Method(named.Name) }.Concat(Quoted(context, shown[0])).Distinct()],
            [checkId],
            messageFormat: failing.Length > 0 ? Fails : Unsafe);
    }

    /// <summary>
    /// The methods a profiler gave IL that the dump lists: those of every module that run a ReJIT version, then those given
    /// a body with <c>SetILFunctionBody</c> where the runtime describes the module's table of such bodies (.NET 11 and
    /// later). A body of a method the runtime has not loaded has no method descriptor and is left out. A module emitted
    /// while the program ran has none: a profiler can neither ReJIT nor rewrite it, and the runtime keeps the module's own
    /// IL where it keeps a profiler's. The runtime's library is not asked about a module whose methods the dump lost.
    /// </summary>
    private static IEnumerable<ClrMethod> Rewritten(DumpSession session, HashSet<ClrModule> damaged, CancellationToken cancellationToken)
    {
        if (session.Dac is not { } dac || session.Runtime is not { } runtime)
        {
            yield break;
        }

        foreach (ClrModule module in runtime.EnumerateModules().Where(static m => !m.IsDynamic))
        {
            cancellationToken.ThrowIfCancellationRequested();
            IEnumerable<ulong> rejit = damaged.Contains(module) ? [] : dac.RejitMethods(module.Address, out _) ?? [];
            IEnumerable<ulong> bodies = (session.ProfilerBodies(module, out _) ?? []).Select(b => dac.MethodDescOf(module.Address, b.Token, methodTable: 0));
            foreach (ulong methodDesc in rejit.Concat(bodies).Where(static md => md != 0).Distinct())
            {
                if (runtime.GetMethodByHandle(methodDesc) is { } method)
                {
                    yield return method;
                }
            }
        }
    }

    /// <summary>
    /// The threads that run a method whose IL a profiler gave it and that the check finds not type-safe, each method once,
    /// for the innermost thread that runs it. Only methods with such IL are checked, so ordinary stacks cost one question
    /// to the runtime's data access library for each method.
    /// </summary>
    private static IEnumerable<(ThreadActivity Activity, ClrMethod Method, Checked Check)> RunningUnsafe(
        RuleContext context, DumpSession session, RewrittenMethods rewritten, Dictionary<ulong, Checked> checks, CancellationToken cancellationToken)
    {
        var seen = new HashSet<ulong>();
        foreach (ThreadActivity activity in context.Stacks.Activities)
        {
            foreach (ClrStackFrame frame in activity.Frames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (frame.Method is { MethodDesc: not 0 } method && seen.Add(method.MethodDesc) && rewritten.Has(method)
                    && CheckOf(session, method, checks) is { } check && check.Problems.Any(static p => p.Effect == ILProblemEffect.TypeUnsafe))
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
            Title = check is null ? $"The IL of {named.Name}, which could not be checked"
                : listed.Length == 0 ? $"The IL of {named.Name}: no problem the runtime meets"
                : string.Create(CultureInfo.InvariantCulture, $"The IL of {named.Name}: {listed.Length:N0} problem{(listed.Length == 1 ? string.Empty : "s")} the runtime meets"),
            Method = named,
            Origin = il?.Origin,
            RejitId = il?.RejitId,
            Problems = listed,
            Unverifiable = problems.Count - listed.Length,
            Limits = check?.Limits ?? note,
        };
        return checks[method.MethodDesc] = new Checked(il?.Origin, listed, evidence, IsMissing: check is null && MetadataNames.MissingFileOf(method) is not null);
    }

    // The subjects of the names a problem quotes, so that a message that describes it names only what its subjects name.
    private static IEnumerable<Subject> Quoted(RuleContext context, ILProblem problem) =>
        ILVerification.QuotedNames(problem).Select(n => n.Kind switch
        {
            SubjectKind.Method => Subject.Method(n.Name),
            SubjectKind.Field => Subject.Field(n.Name),
            SubjectKind.Module => Subject.Module(ModuleFile(context.Session, n.Name)),
            _ => Subject.Type(n.Name),
        });

    // The file name of the module of an assembly, as a module subject names it; the assembly's name where the process
    // loaded no module of it.
    private static string ModuleFile(DumpSession? session, string assembly) =>
        session?.Runtime?.EnumerateModules().FirstOrDefault(m => string.Equals(session.VerifierModules.NameOf(m), assembly, StringComparison.OrdinalIgnoreCase))?.Name is { Length: > 0 } path
            ? Path.GetFileName(path)
            : assembly;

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

    /// <param name="Origin">Whose IL it is.</param>
    /// <param name="Problems">What the check found, but for what is only unverifiable.</param>
    /// <param name="Evidence">The check as evidence.</param>
    /// <param name="IsMissing">Whether the IL was not checked, since neither the dump nor this machine has the file with its metadata.</param>
    private sealed record Checked(MethodILOrigin? Origin, IReadOnlyList<ILProblem> Problems, ILCheckEvidence Evidence, bool IsMissing);

    // Whether a method runs IL a profiler gave it, asked of the runtime's data access library once for each method. The
    // runtime keeps the IL of a module emitted while the program ran where it keeps a profiler's bodies; that IL is the
    // module's own.
    private sealed class RewrittenMethods(DacProcess? dac)
    {
        private readonly Dictionary<ulong, bool> _asked = [];

        public bool Has(ClrMethod method)
        {
            if (!_asked.TryGetValue(method.MethodDesc, out bool rewritten))
            {
                _asked[method.MethodDesc] = rewritten = dac?.RuntimeIL(method.MethodDesc, out _) switch
                {
                    { Origin: DacILOrigin.Profiler } when method.Type.Module.IsDynamic => false,
                    { HeaderAddress: not 0 } => true,
                    _ => false,
                };
            }

            return rewritten;
        }
    }
}
