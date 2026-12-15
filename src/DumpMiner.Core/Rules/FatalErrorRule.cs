// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Dumps;

namespace DumpMiner.Rules;

/// <summary>DM0013: the runtime ended the process without an exception that code threw.</summary>
internal sealed class FatalErrorRule : IRule
{
    private const string NoRecord = "The dump does not record which thread crashed";

    private static readonly CompositeFormat CalledItself = CompositeFormat.Parse("Thread {0} ended the process with a stack overflow: {1} called itself until the stack ran out, {2} frames deep.");
    private static readonly CompositeFormat CalledItselfAtLeast = CompositeFormat.Parse("Thread {0} ended the process with a stack overflow: {1} called itself until the stack ran out, at least {2} frames deep.");
    private static readonly CompositeFormat Cycle = CompositeFormat.Parse("Thread {0} ended the process with a stack overflow: {1} called each other in a cycle until the stack ran out, {2} frames deep.");
    private static readonly CompositeFormat CycleAtLeast = CompositeFormat.Parse("Thread {0} ended the process with a stack overflow: {1} called each other in a cycle until the stack ran out, at least {2} frames deep.");
    private static readonly CompositeFormat ReadCalledItself = CompositeFormat.Parse("Thread {0} ended the process with a stack overflow: {1} called itself until the stack ran out. The stack walk stopped before the recursion, so the calls were read from {2} return addresses on the stack.");
    private static readonly CompositeFormat ReadCycle = CompositeFormat.Parse("Thread {0} ended the process with a stack overflow: {1} called each other in a cycle until the stack ran out. The stack walk stopped before the recursion, so the calls were read from {2} return addresses on the stack.");
    private static readonly CompositeFormat NoRecursion = CompositeFormat.Parse("Thread {0} ended the process with a stack overflow in {1}; no method on its stack calls itself.");
    private static readonly CompositeFormat OverflowWithoutFrames = CompositeFormat.Parse("Thread {0} ended the process with a stack overflow; its stack shows no managed frame, so the method that recursed is not known.");
    private static readonly CompositeFormat FailFastWithMessage = CompositeFormat.Parse("Thread {0} ended the process: {1} called Environment.FailFast with the message \"{2}\".");
    private static readonly CompositeFormat FailFastWithException = CompositeFormat.Parse("Thread {0} ended the process: {1} called Environment.FailFast with the exception {2}.");
    private static readonly CompositeFormat FailFastWithBoth = CompositeFormat.Parse("Thread {0} ended the process: {1} called Environment.FailFast with the message \"{2}\" and the exception {3}.");
    private static readonly CompositeFormat FailFastAlone = CompositeFormat.Parse("Thread {0} ended the process: {1} called Environment.FailFast.");
    private static readonly CompositeFormat ThroughNativeMethod = CompositeFormat.Parse("Thread {0} ended the process with {1} in native code that {2} called through {3}.");
    private static readonly CompositeFormat CalledFrom = CompositeFormat.Parse("Thread {0} ended the process with {1} in native code called from {2}.");
    private static readonly CompositeFormat NoManagedFrame = CompositeFormat.Parse("Thread {0} ended the process with {1} in native code; its stack shows no managed frame.");
    private static readonly CompositeFormat NativeThread = CompositeFormat.Parse("OS thread {0}, which runs no managed code, ended the process with {1}.");
    private static readonly CompositeFormat WrittenThroughNativeMethod = CompositeFormat.Parse("The dump was written for {1} on thread {0}, in native code that {2} called through {3}.");
    private static readonly CompositeFormat WrittenCalledFrom = CompositeFormat.Parse("The dump was written for {1} on thread {0}, in native code called from {2}.");
    private static readonly CompositeFormat WrittenWithoutManagedFrame = CompositeFormat.Parse("The dump was written for {1} on thread {0}, in native code; its stack shows no managed frame.");
    private static readonly CompositeFormat WrittenOnNativeThread = CompositeFormat.Parse("The dump was written for {1} on OS thread {0}, which runs no managed code.");
    private static readonly CompositeFormat FatalThroughNativeMethod = CompositeFormat.Parse("Thread {0} ended the process with a fatal error in native code that {1} called through {2}.");
    private static readonly CompositeFormat FatalCalledFrom = CompositeFormat.Parse("Thread {0} ended the process with a fatal error in native code called from {1}.");
    private static readonly CompositeFormat FatalWithoutFrames = CompositeFormat.Parse("Thread {0} ended the process with a fatal error in native code; its stack shows no managed frame.");

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0013",
        Title = "Fatal error",
        Problem = "fatal-error",
        Cost = RuleCost.Stacks,
        HeapAccess = HeapAccess.None,
        Description =
            "Reports a process that the runtime ended without an exception that code threw: a stack overflow, a call to "
            + "Environment.FailFast, or a crash in native code. A stack overflow names the methods that called each other "
            + "until the stack ran out, read from return addresses on the stack when the stack walk stops before them; "
            + "Environment.FailFast, its caller, message and exception; a native crash, the signal or exception code and "
            + "the managed code that called into native code. A Linux core records the thread whose signal ended the "
            + "process, and then the finding has high confidence; so does a Windows minidump's exception record of a stack "
            + "overflow or a fail-fast. Without such a record, as in the crash dumps the runtime writes on Windows and "
            + "macOS, the thread is the one that holds the runtime's own exception for the error, with medium confidence. "
            + "A native crash that a Windows minidump's exception record names has medium confidence too, and its sentence "
            + "says only that the dump was written for the exception, because a tool may have written it before native code "
            + "handled the exception.",
        MessageFormat = CalledItself,
        OtherMessageFormats =
        [
            CalledItselfAtLeast, Cycle, CycleAtLeast, ReadCalledItself, ReadCycle, NoRecursion, OverflowWithoutFrames,
            FailFastWithMessage, FailFastWithException, FailFastWithBoth, FailFastAlone,
            ThroughNativeMethod, CalledFrom, NoManagedFrame, NativeThread,
            WrittenThroughNativeMethod, WrittenCalledFrom, WrittenWithoutManagedFrame, WrittenOnNativeThread,
            FatalThroughNativeMethod, FatalCalledFrom, FatalWithoutFrames,
        ],
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        CrashRecord crash = context.Crash;
        if (crash.Kind == CrashRecordKind.None)
        {
            return new RuledOut("No thread has a pending signal: the dump was taken of a running process, not of a crash.");
        }

        if (context.FatalErrors is { Count: > 0 } errors)
        {
            return new Detected([.. errors.Select(error => Report(context, error, cancellationToken))]);
        }

        if (crash.Kind == CrashRecordKind.Unknown)
        {
            return new RuledOut("The dump does not record a crash, and no thread holds the exception the runtime makes when it ends the process for a stack overflow, Environment.FailFast or a crash in native code.");
        }

        string written = $"The dump was written for {CrashText.Describe(crash)} on {CrashText.OSThread(crash.OSThreadId)}";
        return context.Runtime.Threads.FirstOrDefault(t => t.IsAlive && t.OSThreadId == crash.OSThreadId) is { } thread && context.ExceptionOf(thread) is { } exception
            ? new RuledOut($"{written}, which was throwing {exception.Exception.Type}, an exception that code threw.") { EvidenceIds = [context.AddEvidence(exception)] }
            : new RuledOut(FatalErrors.IsCrash(crash)
                ? $"{written}, which was running managed code, where a fault becomes an exception that code can catch."
                : $"{written}, which is not a code that a crash raises.");
    }

    private static Finding Report(RuleContext context, FatalError error, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        FatalErrorEvidence evidence = error.Evidence;
        string errorId = context.AddEvidence(evidence);
        string? crashId = error.Crash is { } crash ? context.AddEvidence(crash) : null;
        string? stackId = error.Activity is { } activity ? context.AddStackOf(activity.Thread) : null;
        string? exceptionId = error.Exception is { } exception ? context.AddEvidence(exception) : null;
        List<Subject> subjects = error.Activity is { } named ? [Subject.Thread(named.Thread.ManagedThreadId)] : [];
        MessageArgument thread = error.Activity is { } onThread
            ? new MessageArgument { Text = RuleSupport.Id(onThread.Thread), EvidenceId = crashId ?? stackId ?? errorId }
            : new MessageArgument { Text = string.Create(CultureInfo.InvariantCulture, $"0x{error.OSThreadId:x}"), EvidenceId = crashId ?? errorId };

        (CompositeFormat format, List<MessageArgument> arguments, string? doubt) = error.Kind switch
        {
            FatalErrorKind.StackOverflow => StackOverflow(context, error, thread, errorId, stackId, subjects),
            FatalErrorKind.FailFast => FailFast(error, thread, errorId, exceptionId, subjects),
            _ => NativeCrash(context, error, thread, errorId, crashId, subjects),
        };

        return context.CreateFinding(
            FindingRole.Cause,
            Severity.Critical,
            doubt is null ? Confidence.High : Confidence.Medium,
            arguments: arguments,
            subjects: [.. subjects.Distinct()],
            evidenceIds: [.. new[] { crashId, errorId, exceptionId, stackId }.OfType<string>()],
            messageFormat: format,
            doubt: doubt);
    }

    private static (CompositeFormat, List<MessageArgument>, string?) StackOverflow(RuleContext context, FatalError error, MessageArgument thread, string errorId, string? stackId, List<Subject> subjects)
    {
        ThreadGroupEvidence? stack = error.Activity is { } activity ? context.Stacks.GroupOf(activity.Thread) : null;
        string? doubt = error.Recorded ? null : $"{NoRecord}; that this one overflowed its stack rests on the runtime's stack overflow exception, which it holds.";
        IReadOnlyList<string> recursion = error.Evidence.Recursion;
        if (error.Evidence is { RecursionSource: RecursionSource.ReturnAddresses, ReturnAddresses: { } returnAddresses })
        {
            subjects.AddRange(recursion.Select(Subject.Method));
            return (recursion.Count == 1 ? ReadCalledItself : ReadCycle,
            [
                thread,
                new MessageArgument { Text = RuleSupport.List(recursion), EvidenceId = errorId },
                new MessageArgument { Text = returnAddresses.ToString("N0", CultureInfo.InvariantCulture), EvidenceId = errorId },
            ], doubt);
        }

        if (stack?.Frames.FirstOrDefault(f => f.Kind == FrameKind.Managed) is not { } innermost)
        {
            return (OverflowWithoutFrames, [thread], error.Recorded
                ? "The thread's stack shows no managed frame, so the dump does not show which method recursed."
                : $"{NoRecord}, and the thread's stack shows no managed frame; that it overflowed its stack rests on the runtime's stack overflow exception, which it holds.");
        }

        if (recursion.Count == 0)
        {
            subjects.Add(Subject.Method(innermost.Name));
            return (NoRecursion, [thread, new MessageArgument { Text = innermost.Name, EvidenceId = stackId }], doubt);
        }

        subjects.AddRange(recursion.Select(Subject.Method));
        CompositeFormat format = (recursion.Count, stack.FrameCountIsLowerBound) switch
        {
            (1, false) => CalledItself,
            (1, true) => CalledItselfAtLeast,
            (_, false) => Cycle,
            (_, true) => CycleAtLeast,
        };
        return (format,
        [
            thread,
            new MessageArgument { Text = RuleSupport.List(recursion), EvidenceId = errorId },
            new MessageArgument { Text = stack.FrameCount.ToString("N0", CultureInfo.InvariantCulture), EvidenceId = stackId },
        ], doubt);
    }

    private static (CompositeFormat, List<MessageArgument>, string?) FailFast(FatalError error, MessageArgument thread, string errorId, string? exceptionId, List<Subject> subjects)
    {
        FatalErrorEvidence evidence = error.Evidence;
        string caller = evidence.Caller?.Name ?? "unknown code";
        if (evidence.Caller is { } method)
        {
            subjects.Add(Subject.Method(method.Name));
        }

        ExceptionDetail? passed = error.Exception?.Exception.InnerException;
        if (passed is not null)
        {
            subjects.Add(Subject.Type(passed.Type));
        }

        List<MessageArgument> arguments = [thread, new MessageArgument { Text = caller, EvidenceId = errorId }];
        if (evidence.Message is { } message)
        {
            arguments.Add(new MessageArgument { Text = message, EvidenceId = errorId });
        }

        if (passed is not null)
        {
            arguments.Add(new MessageArgument { Text = passed.Type, EvidenceId = exceptionId });
        }

        CompositeFormat format = (evidence.Message, passed) switch
        {
            (null, null) => FailFastAlone,
            (null, _) => FailFastWithException,
            (_, null) => FailFastWithMessage,
            _ => FailFastWithBoth,
        };
        return (format, arguments, error.Recorded ? null : $"{NoRecord}; that this call ended the process rests on the runtime's exception for a fatal error, which the thread holds.");
    }

    private static (CompositeFormat, List<MessageArgument>, string?) NativeCrash(RuleContext context, FatalError error, MessageArgument thread, string errorId, string? crashId, List<Subject> subjects)
    {
        FatalErrorEvidence evidence = error.Evidence;
        if (evidence.Caller is { } caller)
        {
            subjects.Add(Subject.Method(caller.Name));
        }

        if (evidence.NativeMethod is { } native)
        {
            subjects.Add(Subject.Method(native.Name));
        }

        MessageArgument? callerArgument = evidence.Caller is { } named ? new MessageArgument { Text = named.Name, EvidenceId = errorId } : null;
        MessageArgument? nativeArgument = evidence.NativeMethod is { } through ? new MessageArgument { Text = through.Name, EvidenceId = errorId } : null;
        if (error.Crash is null)
        {
            string doubt = $"{NoRecord}, nor its exception code; the runtime's exception for a fatal error, which this thread holds outside managed code, shows that the runtime ended the process from it, as it also does when it finds its own data damaged.";
            return (callerArgument, nativeArgument) switch
            {
                ({ } from, { } via) => (FatalThroughNativeMethod, [thread, from, via], doubt),
                ({ } from, null) => (FatalCalledFrom, [thread, from], doubt),
                _ => (FatalWithoutFrames, [thread], doubt),
            };
        }

        var code = new MessageArgument { Text = CrashText.Describe(context.Crash), EvidenceId = crashId };
        if (context.Crash.Kind == CrashRecordKind.Exception)
        {
            // A tool can write the dump at the first chance to handle the exception, so the sentence does not say that the
            // process ended.
            const string FirstChance = "A tool can write a dump when an exception is raised, before native code that handles it runs, so the process may have gone on.";
            return (error.Activity, callerArgument, nativeArgument) switch
            {
                (null, _, _) => (WrittenOnNativeThread, [thread, code], FirstChance),
                (_, { } from, { } via) => (WrittenThroughNativeMethod, [thread, code, from, via], FirstChance),
                (_, { } from, null) => (WrittenCalledFrom, [thread, code, from], FirstChance),
                _ => (WrittenWithoutManagedFrame, [thread, code], FirstChance),
            };
        }

        return (error.Activity, callerArgument, nativeArgument) switch
        {
            (null, _, _) => (NativeThread, [thread, code], null),
            (_, { } from, { } via) => (ThroughNativeMethod, [thread, code, from, via], null),
            (_, { } from, null) => (CalledFrom, [thread, code, from], null),
            _ => (NoManagedFrame, [thread, code], null),
        };
    }
}
