// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>DM0001: a thread was throwing a managed exception when the dump was taken.</summary>
internal sealed class ExceptionInFlightRule : IRule
{
    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0001",
        Title = "Exception in flight",
        Problem = "exception-in-flight",
        Cost = RuleCost.Stacks,
        HeapAccess = HeapAccess.None,
        Description =
            "Reports managed exceptions that a thread was throwing when the dump was taken, one finding for each "
            + "exception type and method that threw it, which names every thread throwing it there. In a crash dump "
            + "this is usually the exception that ended the process. In a dump taken while the process was running, "
            + "the exception may still have been caught, so the finding has medium confidence. A thread that runs the catch "
            + "block that caught its exception is a fact worth knowing instead.",
        MessageFormat = CompositeFormat.Parse("Thread {0} was throwing {1} in {2} when the dump was taken."),
        OtherMessageFormats = [SeveralThreads, Caught, SeveralCaught],
    };

    private static readonly CompositeFormat SeveralThreads = CompositeFormat.Parse("Threads {0} were throwing {1} in {2} when the dump was taken.");

    private static readonly CompositeFormat Caught = CompositeFormat.Parse("Thread {0} was running the catch block in {3} that caught {1}, thrown in {2}, when the dump was taken.");

    private static readonly CompositeFormat SeveralCaught = CompositeFormat.Parse("Threads {0} were running the catch block in {3} that caught {1}, thrown in {2}, when the dump was taken.");

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        // Threads that throw the same type in the same method, as workers that all hit one error do, are one problem, and
        // so are those that caught it in the same method; a thread whose exception does not show the method that threw it
        // is one by itself.
        OrderedDictionary<(string Type, string? Thrower, string? Catcher, ulong Alone), List<(ClrThread Thread, ExceptionEvidence Exception)>> throwing = [];
        int checkedThreads = 0;
        List<ClrThread> endedByFatalError = [];
        using SourceLines? sources = context.Session is { } session ? new SourceLines(session) : null;
        foreach (ClrThread thread in context.Runtime.Threads)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!thread.IsAlive)
            {
                continue;
            }

            checkedThreads++;
            if (context.ExceptionOf(thread) is not { } exception)
            {
                continue;
            }

            // The runtime's own exception for a stack overflow, a fail-fast or a native crash was never thrown: DM0013 reports the error.
            if (context.EndedByFatalError(thread))
            {
                endedByFatalError.Add(thread);
                continue;
            }

            string? thrower = RuleSupport.ThrowingFrame(exception.Exception)?.Name;
            CaughtBy? caughtBy = sources is null ? null : CatchOf(context, thread, exception, sources);
            var key = (exception.Exception.Type, thrower, caughtBy?.Method, thrower is null ? thread.Address : 0);
            if (!throwing.TryGetValue(key, out var threads))
            {
                throwing.Add(key, threads = []);
            }

            threads.Add((thread, exception with { CaughtBy = caughtBy }));
        }

        return throwing.Count > 0
            ? new Detected([.. throwing.Select(g => g is { Key.Thrower: { } thrower, Value.Count: > 1 }
                ? ReportThreads(context, Subject.Method(thrower), g.Key.Catcher is { } catcher ? Subject.Method(catcher) : null, g.Value)
                : ReportThread(context, g.Value[0].Thread, g.Value[0].Exception, g.Key.Catcher is { } alone ? Subject.Method(alone) : null))])
            : endedByFatalError.Count > 0 ? new RuledOut(string.Create(CultureInfo.InvariantCulture, $"None of the {checkedThreads} live managed threads was throwing an exception that code threw: {RuntimesOwn(endedByFatalError)} the runtime's own, made for the fatal error that ended the process."))
            : new RuledOut(string.Create(CultureInfo.InvariantCulture, $"None of the {checkedThreads} live managed threads was throwing an exception."));
    }

    private static Finding ReportThread(RuleContext context, ClrThread thread, ExceptionEvidence exception, Subject? caughtIn)
    {
        ExceptionDetail detail = exception.Exception;
        string exceptionId = context.AddEvidence(exception);
        string? stackId = context.AddStackOf(thread);
        Subject? thrower = RuleSupport.ThrowingFrame(detail) is { } frame ? Subject.Method(frame.Name) : null;

        if (caughtIn is not null)
        {
            return context.CreateFinding(
                FindingRole.Info,
                Severity.Info,
                Confidence.High,
                arguments:
                [
                    new MessageArgument { Text = RuleSupport.Id(thread), EvidenceId = stackId ?? exceptionId },
                    new MessageArgument { Text = detail.Type, EvidenceId = exceptionId },
                    new MessageArgument { Text = thrower?.Id ?? "unknown code", EvidenceId = exceptionId },
                    new MessageArgument { Text = caughtIn.Id, EvidenceId = exceptionId },
                ],
                subjects: thrower is null
                    ? [Subject.Thread(thread.ManagedThreadId), Subject.Type(detail.Type), caughtIn]
                    : [Subject.Thread(thread.ManagedThreadId), Subject.Type(detail.Type), thrower, caughtIn],
                evidenceIds: stackId is null ? [exceptionId] : [exceptionId, stackId],
                messageFormat: Caught);
        }

        return context.CreateFinding(
            FindingRole.Cause,
            Severity.High,
            Confidence.Medium,
            arguments:
            [
                new MessageArgument { Text = RuleSupport.Id(thread), EvidenceId = stackId ?? exceptionId },
                new MessageArgument { Text = detail.Type, EvidenceId = exceptionId },
                new MessageArgument { Text = thrower?.Id ?? "unknown code", EvidenceId = exceptionId },
            ],
            subjects: thrower is null
                ? [Subject.Thread(thread.ManagedThreadId), Subject.Type(detail.Type)]
                : [Subject.Thread(thread.ManagedThreadId), Subject.Type(detail.Type), thrower],
            evidenceIds: stackId is null ? [exceptionId] : [exceptionId, stackId],
            doubt: "One dump cannot show whether the exception was about to be caught.");
    }

    /// <summary>
    /// The catch clause whose handler the thread runs for the exception it throws, which the dump then shows caught: a
    /// frame of a method the exception passed through stands in the handler of a catch clause for the exception's type
    /// or a base type of it. Null when the exception is marked unhandled, when no frame stands in such a handler, and
    /// when the frames' IL offsets or the methods' clauses cannot be read, as for code whose IL-to-native map the dump
    /// lacks.
    /// </summary>
    private static CaughtBy? CatchOf(RuleContext context, ClrThread thread, ExceptionEvidence evidence, SourceLines sources)
    {
        if (context.Session is not { } session
            || context.Dispatched?.GetValueOrDefault(thread.Address) is { Unhandled: true }
            || thread.CurrentException is not { Type: { } type } exception
            || Hex.Address(exception.Address) != evidence.Exception.Address)
        {
            return null;
        }

        // Where the exception passed through each method, by the IL offset of its stack trace's frame: a return
        // address, so the call that threw or that the exception passed through is the instruction before it.
        Dictionary<ulong, int?> passedThrough = [];
        foreach (ClrStackFrame traced in exception.StackTrace)
        {
            if (traced.Method is { MethodDesc: not 0 } through && !passedThrough.ContainsKey(through.MethodDesc))
            {
                passedThrough.Add(through.MethodDesc, traced.InstructionPointer == 0 ? null : StackReport.IlOffset(through, traced.InstructionPointer - 1, session.Dac).Offset);
            }
        }

        HashSet<string> catches = [];
        for (ClrType? at = type; at is not null; at = at.BaseType)
        {
            if (at.Name is { } name)
            {
                catches.Add(name);
            }
        }

        bool innermost = true;
        foreach (ClrStackFrame frame in thread.EnumerateStackTrace())
        {
            ulong ip = innermost ? frame.InstructionPointer : frame.InstructionPointer - 1;
            innermost = false;
            if (frame is not { Kind: ClrStackFrameKind.ManagedMethod, Method: { } method }
                || !passedThrough.TryGetValue(method.MethodDesc, out int? thrownAt) || thrownAt is not { } through
                || StackReport.IlOffset(method, ip, session.Dac).Offset is not { } offset
                || MethodBodyReader.Read(session, method).IL is not { } il)
            {
                continue;
            }

            // The exception passed through the clause's try block and the frame runs its handler: an exception thrown
            // inside that handler, which no clause has caught yet, passed through the handler, not the try block.
            if (il.ExceptionClauses.FirstOrDefault(c => c.Kind == ExceptionClauseKind.Catch
                && through >= c.TryOffset && through < c.TryOffset + c.TryLength
                && offset >= c.HandlerOffset && offset < c.HandlerOffset + c.HandlerLength
                && c.CatchType is { } caught && catches.Contains(Unscoped(caught))) is { CatchType: { } catchType } clause)
            {
                (SourceLocation? source, SourceNote? note) = sources.Find(method, offset);
                return new CaughtBy
                {
                    Method = ClrMapping.MethodName(method),
                    CatchType = Unscoped(catchType),
                    PassedAt = through,
                    TryOffset = clause.TryOffset,
                    TryLength = clause.TryLength,
                    HandlerOffset = clause.HandlerOffset,
                    HandlerLength = clause.HandlerLength,
                    RunsAt = offset,
                    Source = source,
                    SourceNote = note,
                };
            }
        }

        return null;

        // A type of another assembly, as "[System.Runtime]System.FormatException", by its full name.
        static string Unscoped(string type) => type[(type.StartsWith('[') ? type.IndexOf(']', StringComparison.Ordinal) + 1 : 0)..];
    }

    /// <summary>
    /// One finding for threads that throw the same type in the same method: its sentence names every thread, and it
    /// cites each thread's exception and stack.
    /// </summary>
    private static Finding ReportThreads(RuleContext context, Subject thrower, Subject? caughtIn, List<(ClrThread Thread, ExceptionEvidence Exception)> throwing)
    {
        throwing.Sort(static (a, b) => a.Thread.ManagedThreadId.CompareTo(b.Thread.ManagedThreadId));
        ExceptionDetail detail = throwing[0].Exception.Exception;
        string threadsId = context.AddEvidence(new CounterEvidence
        {
            Title = caughtIn is null
                ? $"{RuleSupport.Count(throwing.Count, "thread", "threads")} throwing {detail.Type} in {thrower.Id}"
                : $"{RuleSupport.Count(throwing.Count, "thread", "threads")} in the catch block in {caughtIn.Id} that caught {detail.Type}",
            Name = "threads-throwing",
            Value = throwing.Count,
            Unit = CounterUnit.Count,
        });
        List<string> exceptionIds = [.. throwing.Select(t => context.AddEvidence(t.Exception))];
        List<string> stackIds = context.AddStacksOf(throwing.Select(t => t.Thread));
        List<MessageArgument> arguments =
        [
            new MessageArgument { Text = RuleSupport.List([.. throwing.Select(t => RuleSupport.Id(t.Thread))]), EvidenceId = threadsId },
            new MessageArgument { Text = detail.Type, EvidenceId = exceptionIds[0] },
            new MessageArgument { Text = thrower.Id, EvidenceId = exceptionIds[0] },
        ];
        List<Subject> subjects = [.. throwing.Select(t => Subject.Thread(t.Thread.ManagedThreadId)), Subject.Type(detail.Type), thrower];

        return caughtIn is null
            ? context.CreateFinding(
                FindingRole.Cause,
                Severity.High,
                Confidence.Medium,
                arguments: arguments,
                subjects: subjects,
                evidenceIds: [threadsId, .. exceptionIds, .. stackIds],
                messageFormat: SeveralThreads,
                doubt: "One dump cannot show whether the exceptions were about to be caught.")
            : context.CreateFinding(
                FindingRole.Info,
                Severity.Info,
                Confidence.High,
                arguments: [.. arguments, new MessageArgument { Text = caughtIn.Id, EvidenceId = exceptionIds[0] }],
                subjects: [.. subjects, caughtIn],
                evidenceIds: [threadsId, .. exceptionIds, .. stackIds],
                messageFormat: SeveralCaught);
    }

    private static string RuntimesOwn(List<ClrThread> threads) => threads is [var only]
        ? $"the exception that thread {RuleSupport.Id(only)} holds is"
        : $"the exceptions that threads {RuleSupport.List([.. threads.Select(RuleSupport.Id)])} hold are";
}
