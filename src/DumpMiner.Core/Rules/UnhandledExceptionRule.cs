// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Analysis.CrashText;

namespace DumpMiner.Rules;

/// <summary>DM0002: an unhandled managed exception ended the process.</summary>
internal sealed class UnhandledExceptionRule : IRule
{
    private static readonly CompositeFormat Ended = CompositeFormat.Parse("Thread {0} ended the process with an unhandled {1} thrown in {2}.");

    // At medium confidence the exception may still have been caught, so the sentence says what the rule saw, not that the
    // process ended.
    private static readonly CompositeFormat WrittenFor = CompositeFormat.Parse("The dump was written for an exception on thread {0}, which was throwing {1} in {2}.");
    private static readonly CompositeFormat StoppedAtThrow = CompositeFormat.Parse("Thread {0} was stopped where it threw {1} in {2}, before any handler ran.");
    private static readonly CompositeFormat StoppedAtThrowAgain = CompositeFormat.Parse("Thread {0} was stopped where it threw {1} again, first thrown in {2}, before another handler ran.");

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0002",
        Title = "Unhandled exception",
        Problem = "unhandled-exception",
        Cost = RuleCost.Stacks,
        HeapAccess = HeapAccess.None,
        Description =
            "Reports the managed exception that ended the process. From .NET 11 the runtime marks an exception "
            + "unhandled when its dispatch finds no handler, and a thread with that mark is reported with high "
            + "confidence on every OS. Otherwise, a Linux core records the thread whose signal ended the process; when "
            + "that thread was throwing a managed exception, the finding has high confidence. A Windows minidump "
            + "records an exception, but tools also write one for a first-chance exception, so the finding has medium "
            + "confidence. When the dump records no crash, as on macOS and in the crash dumps the runtime writes on "
            + "Windows, a thread stopped at the throw of its exception is reported with medium confidence.",
        MessageFormat = Ended,
        OtherMessageFormats = [WrittenFor, StoppedAtThrow, StoppedAtThrowAgain, .. RuleSupport.EachWithReason(Ended, WrittenFor, StoppedAtThrow, StoppedAtThrowAgain)],
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        CrashRecord crash = context.Crash;
        if (MarkedUnhandled(context, crash, cancellationToken) is { Count: > 0 } marked)
        {
            return new Detected(marked);
        }

        if (crash.Kind == CrashRecordKind.None)
        {
            return new RuledOut("No thread has a pending signal: the dump was taken of a running process, not of a crash.");
        }

        if (crash.Kind == CrashRecordKind.Unknown)
        {
            return FromStacks(context, cancellationToken);
        }

        if (context.FatalErrors is [{ Crash: { } recorded } fatal, ..])
        {
            // A tool can write a dump at the first chance to handle an exception raised in native code, so only the
            // runtime's own errors, and a signal, are said to have ended the process.
            string how = fatal.Kind == FatalErrorKind.NativeCrash && crash.Kind == CrashRecordKind.Exception
                ? "raised in native code, not by code that threw an exception"
                : $"which ended the process with {fatal.What}, not with an exception that code threw";
            return new RuledOut($"The dump was written for {Describe(crash)} on {OSThread(crash.OSThreadId)}, {how}.")
            {
                EvidenceIds = [context.AddEvidence(recorded), context.AddEvidence(fatal.Evidence)],
            };
        }

        ClrThread? thread = context.Runtime.Threads.FirstOrDefault(t => t.IsAlive && t.OSThreadId == crash.OSThreadId);
        DispatchedException? dispatched = thread is not null && context.Dispatched?.TryGetValue(thread.Address, out var state) == true ? state : null;
        string crashId = context.AddEvidence(new CrashEvidence
        {
            Title = $"{Describe(crash)} on {OSThread(crash.OSThreadId)}",
            OSThreadId = crash.OSThreadId,
            Signal = crash.Kind == CrashRecordKind.Signal ? (int)crash.Code : null,
            ExceptionCode = crash.Kind == CrashRecordKind.Exception ? ExceptionCode(crash.Code) : null,
            Unhandled = dispatched?.Unhandled,
        });
        if (thread is null || context.ExceptionOf(thread) is not { } exception)
        {
            return new RuledOut(string.Create(CultureInfo.InvariantCulture, $"The dump was written for {Describe(crash)} on {OSThread(crash.OSThreadId)}, {(thread is { LostItsException: true } ? CrashText.HeldLostException : "which was not throwing a managed exception")}."))
            {
                EvidenceIds = [crashId],
            };
        }

        if (dispatched is { Unhandled: false })
        {
            return new RuledOut(string.Create(CultureInfo.InvariantCulture, $"The dump was written for {Describe(crash)} on {OSThread(crash.OSThreadId)}, but the runtime had not marked its {exception.Exception.Type} unhandled."))
            {
                EvidenceIds = [crashId, context.AddEvidence(exception)],
            };
        }

        bool unsure = dispatched is null && context.Stacks.ActivityOf(thread) is { } activity && FatalErrors.MayBeEndedByAnother(crash, activity);
        Confidence confidence = crash.Kind == CrashRecordKind.Signal && !unsure ? Confidence.High : Confidence.Medium;
        return new Detected([Report(context, thread, exception, confidence, crashId, doubt: unsure ? "The dump is damaged: it lacks the stack of the exception, so the native code that the thread called may have ended the process." : null)]);
    }

    /// <summary>The threads whose exception the runtime marked unhandled (see <see cref="ExceptionTracker"/>).</summary>
    private static List<Finding> MarkedUnhandled(RuleContext context, CrashRecord crash, CancellationToken cancellationToken)
    {
        List<Finding> findings = [];
        if (context.Dispatched is not { } exceptions)
        {
            return findings;
        }

        foreach (ThreadActivity activity in context.Stacks.Activities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ClrThread thread = activity.Thread;
            if (!exceptions.TryGetValue(thread.Address, out DispatchedException state) || !state.Unhandled || context.ExceptionOf(thread) is not { } exception)
            {
                continue;
            }

            bool recorded = crash.Kind is CrashRecordKind.Signal or CrashRecordKind.Exception && crash.OSThreadId == thread.OSThreadId;
            string crashId = context.AddEvidence(new CrashEvidence
            {
                Title = recorded
                    ? string.Create(CultureInfo.InvariantCulture, $"The runtime marked the exception on thread {thread.ManagedThreadId} ({OSThread(thread.OSThreadId)}) unhandled, and the process stopped on {Describe(crash)}")
                    : string.Create(CultureInfo.InvariantCulture, $"The runtime marked the exception on thread {thread.ManagedThreadId} ({OSThread(thread.OSThreadId)}) unhandled"),
                OSThreadId = thread.OSThreadId,
                Signal = recorded && crash.Kind == CrashRecordKind.Signal ? (int)crash.Code : null,
                ExceptionCode = recorded && crash.Kind == CrashRecordKind.Exception ? ExceptionCode(crash.Code)
                    : state.Code != 0 ? ExceptionCode(state.Code) : null,
                Unhandled = true,
            });
            findings.Add(Report(context, thread, exception, Confidence.High, crashId));
        }

        return findings;
    }

    /// <summary>Whether the thread's exception may be unhandled: the runtime marked it, or the runtime's record of it is unknown.</summary>
    private static bool MayBeUnhandled(RuleContext context, ClrThread thread) =>
        context.Dispatched?.TryGetValue(thread.Address, out DispatchedException state) != true || state.Unhandled;

    /// <summary>Without a crash record, a thread whose innermost frame is the throw of its exception is the likely crash.</summary>
    internal static RuleResult FromStacks(RuleContext context, CancellationToken cancellationToken)
    {
        List<Finding> findings = [];
        foreach (ThreadActivity activity in context.Stacks.Activities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (CaughtExceptions.IsAtThrow(context.Session, activity.Frames, activity.Thread.LastThrown, out bool again) && MayBeUnhandled(context, activity.Thread) && !context.EndedByFatalError(activity.Thread) && context.ExceptionOf(activity.Thread) is { } exception)
            {
                findings.Add(Report(context, activity.Thread, exception, Confidence.Medium, crashId: null, again));
            }
        }

        return findings.Count > 0 ? new Detected(findings)
            : context.FatalErrors is [{ Activity: { } ended } fatal, ..] ? new RuledOut(string.Create(CultureInfo.InvariantCulture, $"Thread {ended.Thread.ManagedThreadId} ended the process with {fatal.What}, not with an exception that code threw, and no thread is stopped at the throw of an exception."))
            {
                EvidenceIds = [context.AddEvidence(fatal.Evidence)],
            }
            : LostThrows(context) ?? (RuleResult)new RuledOut("The dump does not record a crash, and no thread is stopped at the throw of an exception.");
    }

    // The stack of an exception tells where it was thrown. A dump whose fields are in files that this machine lacks is not damaged.
    private static Inconclusive? LostThrows(RuleContext context)
    {
        ClrThread[] lost = context.Session is { LacksFields: true }
            ? []
            : [.. context.Stacks.Activities.Select(static a => a.Thread).Where(t => t.LastThrown is { } exception && ExceptionStack.IsLost(exception) && MayBeUnhandled(context, t))];
        return lost switch
        {
            [] => null,
            [var one] => new Inconclusive(
                OutcomeReason.DumpDamaged,
                string.Create(CultureInfo.InvariantCulture, $"The dump is damaged: it lacks the stack of the exception that thread {one.ManagedThreadId} threw last, so whether the thread stopped at that throw is not known.")),
            _ => new Inconclusive(
                OutcomeReason.DumpDamaged,
                string.Create(CultureInfo.InvariantCulture, $"The dump is damaged: it lacks the stacks of the exceptions that {lost.Length:N0} threads threw last, so whether one of them stopped at such a throw is not known.")),
        };
    }

    private static Finding Report(RuleContext context, ClrThread thread, ExceptionEvidence exception, Confidence confidence, string? crashId, bool again = false, string? doubt = null)
    {
        string exceptionId = context.AddEvidence(exception);
        string? stackId = context.AddStackOf(thread);
        Subject? thrower = RuleSupport.ThrowingFrame(exception.Exception) is { } frame ? Subject.Method(frame.Name) : null;
        List<Subject> subjects = [Subject.Thread(thread.ManagedThreadId), Subject.Type(exception.Exception.Type)];
        if (thrower is not null)
        {
            subjects.Add(thrower);
        }

        var reason = Reason.Of(exception.Exception);
        subjects.AddRange(reason.Subjects.Except(subjects));

        CompositeFormat format = confidence == Confidence.High ? Ended : crashId is not null ? WrittenFor : again ? StoppedAtThrowAgain : StoppedAtThrow;
        return context.CreateFinding(
            FindingRole.Cause,
            Severity.Critical,
            confidence,
            arguments:
            [
                new MessageArgument { Text = RuleSupport.Id(thread), EvidenceId = crashId ?? stackId ?? exceptionId },
                new MessageArgument { Text = exception.Exception.Type, EvidenceId = exceptionId },
                new MessageArgument { Text = thrower?.Id ?? "unknown code", EvidenceId = exceptionId },
                .. RuleSupport.ReasonArguments(reason, exceptionId),
            ],
            subjects: subjects,
            evidenceIds: [.. new[] { crashId, exceptionId, stackId }.OfType<string>(), .. RuleSupport.ValueNotSearched(context, exception.Exception)],
            messageFormat: RuleSupport.WithReason(format, reason),
            doubt: doubt ?? (confidence == Confidence.High ? null
                // The sentence already says that no handler had run.
                : crashId is null ? "The dump does not record a crash, so a handler may still have caught the exception."
                : "A dump can be written when an exception is raised, before any handler runs, so the exception may still have been caught."));
    }
}
