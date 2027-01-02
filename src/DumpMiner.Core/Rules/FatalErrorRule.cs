// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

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
    // A crash in the runtime's own code while a garbage collection runs, or a fatal error the runtime raises then, is
    // almost never the runtime's own bug: the collector follows every reference, so it is the first to trip over a
    // damaged heap.
    private const string RuntimeCrashDuringGc = " A garbage collection was in progress: a crash in the runtime's own code then most often means that the managed heap was damaged earlier, as by unsafe code or by native code that wrote past a buffer.";
    private const string FatalErrorDuringGc = " A garbage collection was in progress: a fatal error then most often means that the runtime found the managed heap damaged, as by unsafe code or by native code that wrote past a buffer.";

    private const string ThroughNativeMethodText = "Thread {0} ended the process with {1}, in {2}, which {3} called through {4}.";
    private const string CalledFromText = "Thread {0} ended the process with {1}, in {2}, called from {3}.";
    private const string NoManagedFrameText = "Thread {0} ended the process with {1}, in {2}; its stack shows no managed frame.";
    private const string NoManagedCode = "which runs no managed code";
    private const string NativeThreadText = "OS thread {0}, " + NoManagedCode + ", ended the process with {1}, in {2}.";
    private const string WrittenThroughNativeMethodText = "The dump was written for {1} on thread {0}, in {2}, which {3} called through {4}.";
    private const string WrittenCalledFromText = "The dump was written for {1} on thread {0}, in {2}, called from {3}.";
    private const string WrittenWithoutManagedFrameText = "The dump was written for {1} on thread {0}, in {2}; its stack shows no managed frame.";
    private const string WrittenOnNativeThreadText = "The dump was written for {1} on OS thread {0}, " + NoManagedCode + ", in {2}.";
    private const string FatalThroughNativeMethodText = "Thread {0} ended the process with a fatal error in {1}, which {2} called through {3}.";
    private const string FatalCalledFromText = "Thread {0} ended the process with a fatal error in {1}, called from {2}.";
    private const string FatalWithoutFramesText = "Thread {0} ended the process with a fatal error in {1}; its stack shows no managed frame.";

    private static readonly CompositeFormat ThroughNativeMethod = CompositeFormat.Parse(ThroughNativeMethodText);
    private static readonly CompositeFormat CalledFrom = CompositeFormat.Parse(CalledFromText);
    private static readonly CompositeFormat NoManagedFrame = CompositeFormat.Parse(NoManagedFrameText);
    private static readonly CompositeFormat NativeThread = CompositeFormat.Parse(NativeThreadText);
    private static readonly CompositeFormat WrittenThroughNativeMethod = CompositeFormat.Parse(WrittenThroughNativeMethodText);
    private static readonly CompositeFormat WrittenCalledFrom = CompositeFormat.Parse(WrittenCalledFromText);
    private static readonly CompositeFormat WrittenWithoutManagedFrame = CompositeFormat.Parse(WrittenWithoutManagedFrameText);
    private static readonly CompositeFormat WrittenOnNativeThread = CompositeFormat.Parse(WrittenOnNativeThreadText);
    private static readonly CompositeFormat FatalThroughNativeMethod = CompositeFormat.Parse(FatalThroughNativeMethodText);
    private static readonly CompositeFormat FatalCalledFrom = CompositeFormat.Parse(FatalCalledFromText);
    private static readonly CompositeFormat FatalWithoutFrames = CompositeFormat.Parse(FatalWithoutFramesText);
    private static readonly CompositeFormat GcThroughNativeMethod = CompositeFormat.Parse(ThroughNativeMethodText + RuntimeCrashDuringGc);
    private static readonly CompositeFormat GcCalledFrom = CompositeFormat.Parse(CalledFromText + RuntimeCrashDuringGc);
    private static readonly CompositeFormat GcNoManagedFrame = CompositeFormat.Parse(NoManagedFrameText + RuntimeCrashDuringGc);
    private static readonly CompositeFormat GcNativeThread = CompositeFormat.Parse(NativeThreadText + RuntimeCrashDuringGc);
    private static readonly CompositeFormat GcWrittenThroughNativeMethod = CompositeFormat.Parse(WrittenThroughNativeMethodText + RuntimeCrashDuringGc);
    private static readonly CompositeFormat GcWrittenCalledFrom = CompositeFormat.Parse(WrittenCalledFromText + RuntimeCrashDuringGc);
    private static readonly CompositeFormat GcWrittenWithoutManagedFrame = CompositeFormat.Parse(WrittenWithoutManagedFrameText + RuntimeCrashDuringGc);
    private static readonly CompositeFormat GcWrittenOnNativeThread = CompositeFormat.Parse(WrittenOnNativeThreadText + RuntimeCrashDuringGc);
    private static readonly CompositeFormat GcFatalThroughNativeMethod = CompositeFormat.Parse(FatalThroughNativeMethodText + FatalErrorDuringGc);
    private static readonly CompositeFormat GcFatalCalledFrom = CompositeFormat.Parse(FatalCalledFromText + FatalErrorDuringGc);
    private static readonly CompositeFormat GcFatalWithoutFrames = CompositeFormat.Parse(FatalWithoutFramesText + FatalErrorDuringGc);
    // A C++ exception's message, from the thrown std::exception: text the dump holds, which a redacted report withholds.
    private static readonly CompositeFormat CxxThroughNativeMethod = WithCxxMessage(ThroughNativeMethodText, 5);
    private static readonly CompositeFormat CxxCalledFrom = WithCxxMessage(CalledFromText, 4);
    private static readonly CompositeFormat CxxNoManagedFrame = WithCxxMessage(NoManagedFrameText, 3);
    private static readonly CompositeFormat CxxNativeThread = WithCxxMessage(NativeThreadText, 3);
    private static readonly CompositeFormat CxxWrittenThroughNativeMethod = WithCxxMessage(WrittenThroughNativeMethodText, 5);
    private static readonly CompositeFormat CxxWrittenCalledFrom = WithCxxMessage(WrittenCalledFromText, 4);
    private static readonly CompositeFormat CxxWrittenWithoutManagedFrame = WithCxxMessage(WrittenWithoutManagedFrameText, 3);
    private static readonly CompositeFormat CxxWrittenOnNativeThread = WithCxxMessage(WrittenOnNativeThreadText, 3);
    // A signal that a process sent, or a fault the runtime could not turn into an exception, on a thread that ran managed code.
    private static readonly CompositeFormat InManagedCode = CompositeFormat.Parse("Thread {0} ended the process with {1}, while it ran {2}.");
    private static readonly CompositeFormat AbortThroughNativeMethod = CompositeFormat.Parse("Thread {0} ended the process with {1} after the C library reported \"{2}\", in native code that {3} called through {4}.");
    private static readonly CompositeFormat AbortCalledFrom = CompositeFormat.Parse("Thread {0} ended the process with {1} after the C library reported \"{2}\", in native code called from {3}.");
    private static readonly CompositeFormat AbortWithoutManagedFrame = CompositeFormat.Parse("Thread {0} ended the process with {1} after the C library reported \"{2}\", in native code; its stack shows no managed frame.");
    private static readonly CompositeFormat AbortOnNativeThread = CompositeFormat.Parse("OS thread {0}, " + NoManagedCode + ", ended the process with {1} after the C library reported \"{2}\".");

    // The same sentences where the dump is damaged and lacks some of the managed threads, of which this one may be one.
    private static readonly Dictionary<CompositeFormat, CompositeFormat> WhereThreadsAreLost =
        new[] { NativeThread, WrittenOnNativeThread, GcNativeThread, GcWrittenOnNativeThread, CxxNativeThread, CxxWrittenOnNativeThread, AbortOnNativeThread }.ToDictionary(
            static format => format,
            static format => CompositeFormat.Parse(format.Format.Replace(NoManagedCode, "which is not among the managed threads that this damaged dump still lists", StringComparison.Ordinal)));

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
            + "Environment.FailFast, its caller, message and exception; a native crash, the signal or exception code, the "
            + "address the faulting instruction accessed, the function where it faulted (from the crash record, or where "
            + "the thread's signal frame or exception dispatch says it was interrupted), the managed code that called into "
            + "native code, and for an abort, the message glibc recorded, such as a double free it found. A crash in the "
            + "runtime's own code while a garbage collection ran is reported as most likely a damaged managed heap. A Linux "
            + "core records the thread whose signal ended the "
            + "process, and then the finding has high confidence; so does a Windows minidump's exception record of a stack "
            + "overflow or a fail-fast. The crash dumps the runtime writes on Windows hold no exception record, but the "
            + "thread that crashed in native code still holds the record and the registers Windows saved on its stack when "
            + "it dispatched the exception; read from there, the finding has high confidence too. Without either, as in "
            + "the crash dumps the runtime writes on macOS, the thread is the one that holds the runtime's own exception for "
            + "the error, with medium confidence. A native crash that a Windows minidump's exception record names has "
            + "medium confidence too, and its sentence says only that the dump was written for the exception, because a "
            + "tool may have written it before native code handled the exception. For a native crash on x64 Windows or "
            + "Linux, the evidence explains the fault from the registers: the instruction that faulted, decoded; the "
            + "address it accessed and what is there (near 0, an address no process can use, nothing mapped, reserved, "
            + "read-only, data rather than code, or the end of the stack); a managed argument or local that holds the same "
            + "pointer; and for a jump to an address that holds no code, the call that went there. Where it cannot tell, "
            + "it says why. Three Windows exceptions that code raises are read too. A C++ exception (0xe06d7363) is named "
            + "by its type, the types a catch clause could take it as, and the message of a std::exception, read from the "
            + "throw information in the throwing module and from the thrown object; the .NET runtime's own crash dump of "
            + "one holds no exception record, so it is found on the thread whose stack shows Windows' "
            + "UnhandledExceptionFilter, which holds a copy of the record. A C++ exception that a minidump records ended "
            + "the process only when the thread's stack shows that filter; otherwise the sentence says that the dump was "
            + "written for it. A fail-fast (0xc0000409) is named by its reason code, such as a stack buffer overrun, "
            + "with the function whose buffer overran; a damaged heap (0xc0000374), by the failure the heap reported and "
            + "the heap call that found it. The runtime writes no crash dump for these two, which end the process "
            + "however they are dispatched, so their findings have high confidence.",
        MessageFormat = CalledItself,
        OtherMessageFormats =
        [
            CalledItselfAtLeast, Cycle, CycleAtLeast, ReadCalledItself, ReadCycle, NoRecursion, OverflowWithoutFrames,
            FailFastWithMessage, FailFastWithException, FailFastWithBoth, FailFastAlone,
            ThroughNativeMethod, CalledFrom, NoManagedFrame, NativeThread,
            WrittenThroughNativeMethod, WrittenCalledFrom, WrittenWithoutManagedFrame, WrittenOnNativeThread,
            FatalThroughNativeMethod, FatalCalledFrom, FatalWithoutFrames,
            GcThroughNativeMethod, GcCalledFrom, GcNoManagedFrame, GcNativeThread,
            GcWrittenThroughNativeMethod, GcWrittenCalledFrom, GcWrittenWithoutManagedFrame, GcWrittenOnNativeThread,
            GcFatalThroughNativeMethod, GcFatalCalledFrom, GcFatalWithoutFrames,
            AbortThroughNativeMethod, AbortCalledFrom, AbortWithoutManagedFrame, AbortOnNativeThread,
            CxxThroughNativeMethod, CxxCalledFrom, CxxNoManagedFrame, CxxNativeThread,
            CxxWrittenThroughNativeMethod, CxxWrittenCalledFrom, CxxWrittenWithoutManagedFrame, CxxWrittenOnNativeThread,
            InManagedCode, .. WhereThreadsAreLost.Values,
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
        ClrThread? thread = context.Runtime.Threads.FirstOrDefault(t => t.IsAlive && t.OSThreadId == crash.OSThreadId);
        return thread is not null && context.ExceptionOf(thread) is { } exception
            ? new RuledOut($"{written}, which was throwing {exception.Exception.Type}, an exception that code threw.") { EvidenceIds = [context.AddEvidence(exception)] }
            : thread is { LostItsException: true } ? new RuledOut($"{written}, {CrashText.HeldLostException}.")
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

        if (context.Stacks.LostThreads > 0 && WhereThreadsAreLost.TryGetValue(format, out CompositeFormat? whereLost))
        {
            format = whereLost;
            doubt = "If the thread is one of the managed threads that the dump lost, an exception that code threw may have ended the process.";
        }
        else if (doubt is null && error.MayBeOfException && context.Damage() is { } damage)
        {
            doubt = $"{damage.Reason} An exception that no code caught ends the process with this signal too, so one that the dump lost may have done it.";
        }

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

        if (error.GivenException is { } passed)
        {
            subjects.Add(Subject.Type(passed));
        }

        List<MessageArgument> arguments = [thread, new MessageArgument { Text = caller, EvidenceId = errorId }];
        if (evidence.Message is { } message)
        {
            arguments.Add(new MessageArgument { Text = message, EvidenceId = errorId });
        }

        if (error.GivenException is { } type)
        {
            // Mostly the exception that the thread holds: the one in the runtime's own, or the one it had caught.
            arguments.Add(new MessageArgument { Text = type, EvidenceId = exceptionId ?? errorId });
        }

        CompositeFormat format = (evidence.Message, error.GivenException) switch
        {
            (null, null) => FailFastAlone,
            (null, _) => FailFastWithException,
            (_, null) => FailFastWithMessage,
            _ => FailFastWithBoth,
        };
        return (format, arguments, error.Recorded ? null
            : error.HoldsRuntimesOwn ? $"{NoRecord}; that this call ended the process rests on the runtime's exception for a fatal error, which the thread holds."
            : $"{NoRecord}; that this call ended the process rests on the thread's stack, since no thread returns from the call.");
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

        if ((evidence.FaultLocation?.Module ?? evidence.Fault?.Call?.Module) is { } module)
        {
            subjects.Add(Subject.Module(module));
        }

        MessageArgument? callerArgument = evidence.Caller is { } named ? new MessageArgument { Text = named.Name, EvidenceId = errorId } : null;
        MessageArgument? nativeArgument = evidence.NativeMethod is { } through ? new MessageArgument { Text = through.Name, EvidenceId = errorId } : null;
        var place = new MessageArgument { Text = Place(evidence.FaultLocation, evidence.Fault?.Call), EvidenceId = errorId };
        bool duringGc = evidence.DuringGarbageCollection == true;
        if (error.Crash is null)
        {
            string doubt = $"{NoRecord}, nor its exception code; the runtime's exception for a fatal error, which this thread holds outside managed code, shows that the runtime ended the process from it, as it also does when it finds its own data damaged.";
            return (callerArgument, nativeArgument) switch
            {
                ({ } from, { } via) => (duringGc ? GcFatalThroughNativeMethod : FatalThroughNativeMethod, [thread, place, from, via], doubt),
                ({ } from, null) => (duringGc ? GcFatalCalledFrom : FatalCalledFrom, [thread, place, from], doubt),
                _ => (duringGc ? GcFatalWithoutFrames : FatalWithoutFrames, [thread, place], doubt),
            };
        }

        CrashRecord record = error.Record ?? context.Crash;
        var code = new MessageArgument { Text = CrashText.DescribeFault(record, evidence.Fault), EvidenceId = crashId };

        // Text the dump holds, which a redacted report withholds as it does the message given to Environment.FailFast.
        MessageArgument? cxxMessage = evidence.Fault?.CxxException?.Message is { } what ? new MessageArgument { Text = what, EvidenceId = errorId } : null;

        // A fail-fast and a damaged heap end the process however they are dispatched, and a C++ exception does once no
        // handler took it.
        if (error.Recorded && record.Kind == CrashRecordKind.Exception && !RaisedExceptions.EndsProcess(record) && !error.NoHandler)
        {
            // A tool can write the dump at the first chance to handle the exception, so the sentence does not say that the
            // process ended.
            string firstChance = FatalErrors.IsCxx(record)
                ? "A tool can write a dump when a C++ exception is thrown, before a catch clause takes it, and the thread's stack does not show that none did, so the process may have gone on."
                : "A tool can write a dump when an exception is raised, before native code that handles it runs, so the process may have gone on.";
            if (cxxMessage is not null)
            {
                return (error.Activity, callerArgument, nativeArgument) switch
                {
                    (null, _, _) => (CxxWrittenOnNativeThread, [thread, code, place, cxxMessage], firstChance),
                    (_, { } from, { } via) => (CxxWrittenThroughNativeMethod, [thread, code, place, from, via, cxxMessage], firstChance),
                    (_, { } from, null) => (CxxWrittenCalledFrom, [thread, code, place, from, cxxMessage], firstChance),
                    _ => (CxxWrittenWithoutManagedFrame, [thread, code, place, cxxMessage], firstChance),
                };
            }

            return (error.Activity, callerArgument, nativeArgument) switch
            {
                (null, _, _) => (duringGc ? GcWrittenOnNativeThread : WrittenOnNativeThread, [thread, code, place], firstChance),
                (_, { } from, { } via) => (duringGc ? GcWrittenThroughNativeMethod : WrittenThroughNativeMethod, [thread, code, place, from, via], firstChance),
                (_, { } from, null) => (duringGc ? GcWrittenCalledFrom : WrittenCalledFrom, [thread, code, place, from], firstChance),
                _ => (duringGc ? GcWrittenWithoutManagedFrame : WrittenWithoutManagedFrame, [thread, code, place], firstChance),
            };
        }

        if (cxxMessage is not null)
        {
            return (error.Activity, callerArgument, nativeArgument) switch
            {
                (null, _, _) => (CxxNativeThread, [thread, code, place, cxxMessage], null),
                (_, { } from, { } via) => (CxxThroughNativeMethod, [thread, code, place, from, via, cxxMessage], null),
                (_, { } from, null) => (CxxCalledFrom, [thread, code, place, from, cxxMessage], null),
                _ => (CxxNoManagedFrame, [thread, code, place, cxxMessage], null),
            };
        }

        if (evidence.AbortMessage is { } reported)
        {
            // Text the dump holds, which a redacted report withholds as it does the message given to Environment.FailFast.
            var message = new MessageArgument { Text = reported, EvidenceId = errorId };
            return (error.Activity, callerArgument, nativeArgument) switch
            {
                (null, _, _) => (AbortOnNativeThread, [thread, code, message], null),
                (_, { } from, { } via) => (AbortThroughNativeMethod, [thread, code, message, from, via], null),
                (_, { } from, null) => (AbortCalledFrom, [thread, code, message, from], null),
                _ => (AbortWithoutManagedFrame, [thread, code, message], null),
            };
        }

        if (callerArgument is not null && nativeArgument is null && evidence.FaultLocation is null && error.Activity is { } running && FatalErrors.RunsManagedCode(running))
        {
            return (InManagedCode, [thread, code, callerArgument], null);
        }

        return (error.Activity, callerArgument, nativeArgument) switch
        {
            (null, _, _) => (duringGc ? GcNativeThread : NativeThread, [thread, code, place], null),
            (_, { } from, { } via) => (duringGc ? GcThroughNativeMethod : ThroughNativeMethod, [thread, code, place, from, via], null),
            (_, { } from, null) => (duringGc ? GcCalledFrom : CalledFrom, [thread, code, place, from], null),
            _ => (duringGc ? GcNoManagedFrame : NoManagedFrame, [thread, code, place], null),
        };
    }

    /// <summary>The sentence of a native crash, with the C++ exception's message, which is argument <paramref name="index"/>, said after it.</summary>
    private static CompositeFormat WithCxxMessage(string text, int index) =>
        CompositeFormat.Parse(string.Create(CultureInfo.InvariantCulture, $"{text} The exception's message is \"{{{index}}}\"."));

    /// <summary>
    /// Where native code crashed, as a sentence says it after "in": "native code at libc.so.6!memset+0x1a", "the .NET
    /// runtime's own code at libcoreclr.so+0x4a706d", "the call at libc.so.6!qsort_r+0x7e" for a call to an address
    /// that holds no code, or "native code" when the dump does not show where.
    /// </summary>
    internal static string Place(NativeCodeLocation? fault, FaultCall? call = null) => fault switch
    {
        null => "native code",
        { Module: null } when call is not null => $"the {call.What} at {call.Location}",
        { InRuntime: true } => $"the .NET runtime's own code at {fault}",
        _ => $"native code at {fault}",
    };
}
