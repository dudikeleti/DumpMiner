// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>DM0002: an unhandled managed exception ended the process.</summary>
internal sealed class UnhandledExceptionRule : IRule
{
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
        MessageFormat = CompositeFormat.Parse("Thread {0} ended the process with an unhandled {1} thrown in {2}."),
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

        string crashId = context.AddEvidence(new CrashEvidence
        {
            Title = string.Create(CultureInfo.InvariantCulture, $"{Describe(crash)} on OS thread {crash.OSThreadId}"),
            OSThreadId = crash.OSThreadId,
            Signal = crash.Kind == CrashRecordKind.Signal ? (int)crash.Code : null,
            ExceptionCode = crash.Kind == CrashRecordKind.Exception ? ExceptionCode(crash) : null,
        });
        if (context.Runtime.Threads.FirstOrDefault(t => t.IsAlive && t.OSThreadId == crash.OSThreadId) is not { } thread ||
            context.ExceptionOf(thread) is not { } exception)
        {
            return new RuledOut(string.Create(CultureInfo.InvariantCulture, $"The dump was written for {Describe(crash)} on OS thread {crash.OSThreadId}, which was not throwing a managed exception."))
            {
                EvidenceIds = [crashId],
            };
        }

        if (NotMarkedUnhandled(context, thread))
        {
            return new RuledOut(string.Create(CultureInfo.InvariantCulture, $"The dump was written for {Describe(crash)} on OS thread {crash.OSThreadId}, but the runtime had not marked its {exception.Exception.Type} unhandled."))
            {
                EvidenceIds = [crashId, context.AddEvidence(exception)],
            };
        }

        Confidence confidence = crash.Kind == CrashRecordKind.Signal ? Confidence.High : Confidence.Medium;
        return new Detected([Report(context, thread, exception, confidence, crashId)]);
    }

    /// <summary>
    /// The threads whose exception the runtime marked unhandled. The mark is the runtime's own record that dispatch found
    /// no handler, made before any crash dump is written, so it decides on every OS and whatever wrote the dump.
    /// </summary>
    private static List<Finding> MarkedUnhandled(RuleContext context, CrashRecord crash, CancellationToken cancellationToken)
    {
        List<Finding> findings = [];
        if (context.RuntimeExceptions is not { } exceptions)
        {
            return findings;
        }

        foreach (ThreadActivity activity in context.Stacks.Activities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ClrThread thread = activity.Thread;
            if (!exceptions.TryGetValue(thread.Address, out RuntimeException state) || !state.Unhandled || context.ExceptionOf(thread) is not { } exception)
            {
                continue;
            }

            bool recorded = crash.Kind is CrashRecordKind.Signal or CrashRecordKind.Exception && crash.OSThreadId == thread.OSThreadId;
            string crashId = context.AddEvidence(new CrashEvidence
            {
                Title = recorded
                    ? string.Create(CultureInfo.InvariantCulture, $"{Describe(crash)} on OS thread {thread.OSThreadId}, whose exception the runtime marked unhandled")
                    : string.Create(CultureInfo.InvariantCulture, $"The runtime marked the exception on OS thread {thread.OSThreadId} unhandled"),
                OSThreadId = thread.OSThreadId,
                Signal = recorded && crash.Kind == CrashRecordKind.Signal ? (int)crash.Code : null,
                ExceptionCode = recorded && crash.Kind == CrashRecordKind.Exception ? ExceptionCode(crash)
                    : state.ExceptionCode != 0 ? Hex(state.ExceptionCode) : null,
                Unhandled = true,
            });
            findings.Add(Report(context, thread, exception, Confidence.High, crashId));
        }

        return findings;
    }

    /// <summary>Whether the runtime publishes its exception marks and has not marked the thread's exception unhandled.</summary>
    private static bool NotMarkedUnhandled(RuleContext context, ClrThread thread) =>
        context.RuntimeExceptions?.TryGetValue(thread.Address, out RuntimeException state) == true && !state.Unhandled;

    /// <summary>Without a crash record, a thread whose innermost frame is the throw of its exception is the likely crash.</summary>
    private static RuleResult FromStacks(RuleContext context, CancellationToken cancellationToken)
    {
        List<Finding> findings = [];
        foreach (ThreadActivity activity in context.Stacks.Activities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsAtThrow(activity) && !NotMarkedUnhandled(context, activity.Thread) && context.ExceptionOf(activity.Thread) is { } exception)
            {
                findings.Add(Report(context, activity.Thread, exception, Confidence.Medium, crashId: null));
            }
        }

        return findings.Count > 0
            ? new Detected(findings)
            : new RuledOut("The dump does not record a crash, and no thread is stopped at the throw of an exception.");
    }

    /// <summary>
    /// Whether the thread is stopped where its exception was raised: above the runtime's exception frame there are
    /// only runtime transitions and the core library's exception dispatch (<c>System.Runtime.EH</c>, .NET 9 and
    /// later), as on Windows, where dispatch calls into the runtime to write the dump. A thread running a catch block
    /// has the handler's frames above them.
    /// </summary>
    private static bool IsAtThrow(ThreadActivity activity)
    {
        foreach (ClrStackFrame frame in activity.Frames)
        {
            if (frame.Kind == ClrStackFrameKind.Runtime)
            {
                if (frame.FrameName?.EndsWith("ExceptionFrame", StringComparison.Ordinal) == true)
                {
                    return true;
                }
            }
            else if (frame.Method is not { Type.Name: "System.Runtime.EH" } method || !ClrMapping.IsCoreLibrary(method))
            {
                return false;
            }
        }

        return false;
    }

    private static Finding Report(RuleContext context, ClrThread thread, ExceptionEvidence exception, Confidence confidence, string? crashId)
    {
        string exceptionId = context.AddEvidence(exception);
        string? stackId = context.AddStackOf(thread);
        Subject? thrower = RuleSupport.ThrowingFrame(exception.Exception) is { } frame ? Subject.Method(frame.Name) : null;
        List<Subject> subjects = [Subject.Thread(thread.ManagedThreadId), Subject.Type(exception.Exception.Type)];
        if (thrower is not null)
        {
            subjects.Add(thrower);
        }

        return context.CreateFinding(
            FindingRole.Cause,
            Severity.Critical,
            confidence,
            arguments:
            [
                new MessageArgument { Text = RuleSupport.Id(thread), EvidenceId = crashId ?? stackId ?? exceptionId },
                new MessageArgument { Text = exception.Exception.Type, EvidenceId = exceptionId },
                new MessageArgument { Text = thrower?.Id ?? "unknown code", EvidenceId = exceptionId },
            ],
            subjects: subjects,
            evidenceIds: [.. new[] { crashId, exceptionId, stackId }.OfType<string>()]);
    }

    private static string Describe(CrashRecord crash) => crash.Kind == CrashRecordKind.Signal
        ? string.Create(CultureInfo.InvariantCulture, $"signal {crash.Code}")
        : $"exception {ExceptionCode(crash)}";

    private static string ExceptionCode(CrashRecord crash) => Hex(crash.Code);

    private static string Hex(uint code) => string.Create(CultureInfo.InvariantCulture, $"0x{code:x8}");
}
