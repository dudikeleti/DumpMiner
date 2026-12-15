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
            return new RuledOut(string.Create(CultureInfo.InvariantCulture, $"The dump was written for {Describe(crash)} on {OSThread(crash.OSThreadId)}, which was not throwing a managed exception."))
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

        Confidence confidence = crash.Kind == CrashRecordKind.Signal ? Confidence.High : Confidence.Medium;
        return new Detected([Report(context, thread, exception, confidence, crashId)]);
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
            if (IsAtThrow(activity) && MayBeUnhandled(context, activity.Thread) && context.ExceptionOf(activity.Thread) is { } exception)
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
    /// later), as on Windows, where dispatch calls into the runtime to write the dump. An exception that a runtime
    /// helper raises, such as the <c>OutOfMemoryException</c> of an allocation, is dispatched from the helper's frame
    /// instead, and on Linux and macOS the helper's frame is the innermost one. Before .NET 9, and on .NET Framework,
    /// the runtime dispatches every exception from a helper, so a <c>throw</c> leaves the frame of the throw helper
    /// innermost. A thread running a catch block has the handler's frames above them.
    /// </summary>
    private static bool IsAtThrow(ThreadActivity activity)
    {
        IReadOnlyList<ClrStackFrame> frames = activity.Frames;
        bool dispatching = false;
        for (int i = 0; i < frames.Count; i++)
        {
            ClrStackFrame frame = frames[i];
            if (frame.Kind == ClrStackFrameKind.Runtime)
            {
                switch (frame.FrameName)
                {
                    case { } name when name.EndsWith("ExceptionFrame", StringComparison.Ordinal):
                        return true;
                    case "DynamicHelperFrame":
                        return dispatching || RaisedBy(frames.ElementAtOrDefault(i + 1), activity.Thread.CurrentException);
                    case { } name when name.StartsWith("HelperMethodFrame", StringComparison.Ordinal):
                        return RaisedBy(frames.ElementAtOrDefault(i + 1), activity.Thread.CurrentException);
                }
            }
            else if (frame.Method is { Type.Name: "System.Runtime.EH" } method && ClrMapping.IsCoreLibrary(method))
            {
                dispatching = true;
            }
            else
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the exception was raised in the frame that called the helper, so the helper is not one that a catch
    /// block or a finally block calls: the exception's stack trace has the same frame, at the same stack address. A
    /// handler runs as a funclet, with a frame of its own. Any frame of the trace counts, not only the first: an
    /// exception that <c>ExceptionDispatchInfo</c> throws again keeps the frames of its first throw ahead of the
    /// frames of this one.
    /// </summary>
    private static bool RaisedBy(ClrStackFrame? caller, ClrException? exception) =>
        caller is { Kind: ClrStackFrameKind.ManagedMethod, Method: { } method } &&
        exception is not null &&
        exception.EnumerateExceptionStackTrace().Any(f =>
            f.Kind == ClrStackFrameKind.ManagedMethod && f.StackPointer == caller.StackPointer && f.Method?.MethodDesc == method.MethodDesc);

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
            evidenceIds: [.. new[] { crashId, exceptionId, stackId }.OfType<string>()],
            doubt: confidence == Confidence.High
                ? null
                : "A dump can be written when an exception is raised, before any handler runs, so the exception may still have been caught.");
    }

    private static string Describe(CrashRecord crash) => crash.Kind == CrashRecordKind.Signal
        ? string.Create(CultureInfo.InvariantCulture, $"signal {crash.Code}{SignalName(crash.Code)}")
        : $"exception {ExceptionCode(crash.Code)}";

    // The signals that end a process and have the same number on Linux and macOS; the runtime raises SIGABRT for an
    // unhandled exception.
    private static string SignalName(uint signal) => signal switch
    {
        4 => " (SIGILL, an illegal instruction)",
        6 => " (SIGABRT, an abort)",
        8 => " (SIGFPE, an arithmetic error)",
        11 => " (SIGSEGV, an access to memory it may not touch)",
        _ => string.Empty,
    };

    // In hex, as the thread views and debuggers show OS thread IDs.
    private static string OSThread(uint id) => string.Create(CultureInfo.InvariantCulture, $"OS thread 0x{id:x}");

    private static string ExceptionCode(uint code) => string.Create(CultureInfo.InvariantCulture, $"0x{code:x8}");
}
