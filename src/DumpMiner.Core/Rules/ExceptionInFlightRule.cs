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
            + "exception type and method that threw it, for all the threads throwing it there. In a crash dump "
            + "this is usually the exception that ended the process. In a dump taken while the process was running, "
            + "the exception may still have been caught, so the finding has medium confidence. A thread that runs the catch "
            + "block that caught its exception, or a finally block before that catch block, is a fact worth knowing instead.",
        MessageFormat = OneThread,
        OtherMessageFormats =
        [
            SeveralThreads, Caught, SeveralCaught, InFinally, SeveralInFinally,
            .. RuleSupport.EachWithReason(OneThread, SeveralThreads, Caught, SeveralCaught, InFinally, SeveralInFinally),
        ],
    };

    private static readonly CompositeFormat OneThread = CompositeFormat.Parse("Thread {0} was throwing {1} in {2} when the dump was taken.");

    private static readonly CompositeFormat SeveralThreads = CompositeFormat.Parse("Threads {0} were throwing {1} in {2} when the dump was taken.");

    private static readonly CompositeFormat Caught = CompositeFormat.Parse("Thread {0} was running the catch block in {3} that caught {1}, thrown in {2}, when the dump was taken.");

    private static readonly CompositeFormat SeveralCaught = CompositeFormat.Parse("Threads {0} were running the catch block in {3} that caught {1}, thrown in {2}, when the dump was taken.");

    private static readonly CompositeFormat InFinally = CompositeFormat.Parse("Thread {0} was running the finally block in {3} before the catch block in {4} that takes {1}, thrown in {2}, when the dump was taken.");

    private static readonly CompositeFormat SeveralInFinally = CompositeFormat.Parse("Threads {0} were running the finally block in {3} before the catch block in {4} that takes {1}, thrown in {2}, when the dump was taken.");

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        // Threads that throw the same type in the same method, as workers that all hit one error do, are one problem, and
        // so are those that handle it in the same methods; a thread whose exception does not show the method that threw it
        // is one by itself.
        OrderedDictionary<(string Type, string? Thrower, string? Catcher, string? Finally, ulong Alone), List<(ClrThread Thread, ExceptionEvidence Exception)>> throwing = [];
        int checkedThreads = 0;
        List<ClrThread> endedByFatalError = [];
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
            var key = (exception.Exception.Type, thrower, exception.CaughtBy?.Method ?? exception.RunsFinally?.CatchMethod, exception.RunsFinally?.Method, thrower is null ? thread.Address : 0);
            if (!throwing.TryGetValue(key, out var threads))
            {
                throwing.Add(key, threads = []);
            }

            threads.Add((thread, exception));
        }

        return throwing.Count > 0
            ? new Detected([.. throwing.Select(g => g is { Key.Thrower: { } thrower, Value.Count: > 1 }
                ? ReportThreads(context, Subject.Method(thrower), g.Value)
                : ReportThread(context, g.Value[0].Thread, g.Value[0].Exception))])
            : endedByFatalError.Count > 0 ? new RuledOut(string.Create(CultureInfo.InvariantCulture, $"None of the {checkedThreads} live managed threads was throwing an exception that code threw: {RuntimesOwn(endedByFatalError)} the runtime's own, made for the fatal error that ended the process."))
            : new RuledOut(string.Create(CultureInfo.InvariantCulture, $"None of the {checkedThreads} live managed threads was throwing an exception."));
    }

    /// <summary>
    /// The methods that handle an exception, as the dump shows it: the one whose catch block runs, or the one whose finally
    /// block runs and the one whose catch block runs next. None when the exception may not be caught.
    /// </summary>
    private static Subject[] HandledIn(ExceptionEvidence exception) => exception switch
    {
        { CaughtBy: { } caught } => [Subject.Method(caught.Method)],
        { RunsFinally: { } run } => [Subject.Method(run.Method), Subject.Method(run.CatchMethod)],
        _ => [],
    };

    private static Finding ReportThread(RuleContext context, ClrThread thread, ExceptionEvidence exception)
    {
        ExceptionDetail detail = exception.Exception;
        string exceptionId = context.AddEvidence(exception);
        string? stackId = context.AddStackOf(thread);
        Subject? thrower = RuleSupport.ThrowingFrame(detail) is { } frame ? Subject.Method(frame.Name) : null;
        Subject[] handledIn = HandledIn(exception);
        var reason = Reason.Of(detail);
        CompositeFormat format = handledIn.Length switch { 0 => OneThread, 1 => Caught, _ => InFinally };
        return context.CreateFinding(
            handledIn is [] ? FindingRole.Cause : FindingRole.Info,
            handledIn is [] ? Severity.High : Severity.Info,
            handledIn is [] ? Confidence.Medium : Confidence.High,
            arguments:
            [
                new MessageArgument { Text = RuleSupport.Id(thread), EvidenceId = stackId ?? exceptionId },
                new MessageArgument { Text = detail.Type, EvidenceId = exceptionId },
                new MessageArgument { Text = thrower?.Id ?? "unknown code", EvidenceId = exceptionId },
                .. handledIn.Select(m => new MessageArgument { Text = m.Id, EvidenceId = exceptionId }),
                .. RuleSupport.ReasonArguments(reason, exceptionId),
            ],
            subjects: [.. new[] { Subject.Thread(thread.ManagedThreadId), Subject.Type(detail.Type), thrower }.OfType<Subject>().Concat(handledIn).Concat(reason.Subjects).Distinct()],
            evidenceIds: [exceptionId, .. stackId is null ? Array.Empty<string>() : [stackId], .. RuleSupport.ValueNotSearched(context, detail)],
            messageFormat: RuleSupport.WithReason(format, reason),
            doubt: handledIn is [] ? Doubt([exception], "exception was") : null);
    }

    /// <summary>
    /// One finding for threads that throw the same type in the same method: its sentence names the threads, and it
    /// cites each thread's exception and stack.
    /// </summary>
    private static Finding ReportThreads(RuleContext context, Subject thrower, List<(ClrThread Thread, ExceptionEvidence Exception)> throwing)
    {
        throwing.Sort(static (a, b) => a.Thread.ManagedThreadId.CompareTo(b.Thread.ManagedThreadId));
        ExceptionDetail detail = throwing[0].Exception.Exception;
        Subject[] handledIn = HandledIn(throwing[0].Exception);
        string threadsId = context.AddEvidence(new CounterEvidence
        {
            Title = RuleSupport.Count(throwing.Count, "thread", "threads") + handledIn switch
            {
                [] => $" throwing {detail.Type} in {thrower.Id}",
                [var caughtIn] => $" in the catch block in {caughtIn.Id} that caught {detail.Type}",
                [var runsIn, ..] => $" in the finally block in {runsIn.Id} that {detail.Type} passed",
            },
            Name = "threads-throwing",
            Value = throwing.Count,
            Unit = CounterUnit.Count,
        });
        List<string> exceptionIds = [.. throwing.Select(t => context.AddEvidence(t.Exception))];
        List<string> stackIds = context.AddStacksOf(throwing.Select(t => t.Thread));

        // What the exceptions come down to is one thing to say only when it was the same on every thread.
        Reason[] reasons = [.. throwing.Select(static t => Reason.Of(t.Exception.Exception))];
        Reason reason = reasons[0] with
        {
            Cause = Array.TrueForAll(reasons, r => r.Cause == reasons[0].Cause) ? reasons[0].Cause : null,
            Value = Array.TrueForAll(reasons, r => (r.Cause, r.Value?.Expression, r.Value?.Missing) == (reasons[0].Cause, reasons[0].Value?.Expression, reasons[0].Value?.Missing)) ? reasons[0].Value : null,
            Subjects = [.. reasons.SelectMany(static r => r.Subjects)],
        };
        CompositeFormat format = handledIn.Length switch { 0 => SeveralThreads, 1 => SeveralCaught, _ => SeveralInFinally };
        return context.CreateFinding(
            handledIn is [] ? FindingRole.Cause : FindingRole.Info,
            handledIn is [] ? Severity.High : Severity.Info,
            handledIn is [] ? Confidence.Medium : Confidence.High,
            arguments:
            [
                new MessageArgument { Text = RuleSupport.Threads(throwing.Select(static t => t.Thread)), EvidenceId = threadsId },
                new MessageArgument { Text = detail.Type, EvidenceId = exceptionIds[0] },
                new MessageArgument { Text = thrower.Id, EvidenceId = exceptionIds[0] },
                .. handledIn.Select(m => new MessageArgument { Text = m.Id, EvidenceId = exceptionIds[0] }),
                .. RuleSupport.ReasonArguments(reason, exceptionIds[0]),
            ],
            subjects: [.. throwing.Select(t => Subject.Thread(t.Thread.ManagedThreadId)), .. new[] { Subject.Type(detail.Type), thrower }.Concat(handledIn).Concat(reason.Subjects).Distinct()],
            evidenceIds: [threadsId, .. exceptionIds, .. stackIds, .. RuleSupport.ValueNotSearched(context, [.. throwing.Select(static t => t.Exception.Exception)])],
            messageFormat: RuleSupport.WithReason(format, reason),
            doubt: handledIn is [] ? Doubt(throwing.Select(static t => t.Exception), "exceptions were") : null);
    }

    private static string Doubt(IEnumerable<ExceptionEvidence> exceptions, string subject) =>
        exceptions.Select(static e => e.HandlerFile).OfType<string>().Distinct().ToArray() is [_, ..] files
            ? $"Neither the dump nor this machine has the code of {RuleSupport.List(files)}, which would show whether a catch block already runs for the {subject.Split(' ')[0]}."
            : $"One dump cannot show whether the {subject} about to be caught.";

    private static string RuntimesOwn(List<ClrThread> threads) => threads is [var only]
        ? $"the exception that thread {RuleSupport.Id(only)} holds is"
        : $"the exceptions that threads {RuleSupport.Threads(threads)} hold are";
}
