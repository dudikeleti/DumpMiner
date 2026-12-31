// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Native;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>How the runtime ended a process without an exception that code threw. New values may be added.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<FatalErrorKind>))]
public enum FatalErrorKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>A thread ran out of stack, which the runtime cannot recover from.</summary>
    StackOverflow,

    /// <summary>Code called <c>Environment.FailFast</c>.</summary>
    FailFast,

    /// <summary>A crash outside managed code, such as an access violation in a native library, or a fatal error of the runtime itself.</summary>
    NativeCrash,
}

/// <summary>Where the methods of a recursion that overflowed a stack were read. New values may be added.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<RecursionSource>))]
public enum RecursionSource
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The frames of the thread's stack walk.</summary>
    StackWalk,

    /// <summary>
    /// Return addresses into managed code in the thread's stack memory, read because the stack walk stopped before the
    /// recursion: each address that a call pushed names the method that made the call. Only addresses that follow a call
    /// instruction and that the stack holds at least 64 times are read, and their methods must repeat in a cycle at least
    /// 64 times in a row.
    /// </summary>
    ReturnAddresses,
}

/// <summary>A thread on which the runtime ended the process without an exception that code threw.</summary>
/// <param name="Kind">What ended the process.</param>
/// <param name="OSThreadId">The OS ID of the thread.</param>
/// <param name="Activity">The managed thread and its innermost frames; null for a thread that runs no managed code.</param>
/// <param name="Crash">
/// What the crash record says of the thread: the dump's, when it names the thread, or else the one the operating system
/// saved on the thread's stack; null when neither was found.
/// </param>
/// <param name="Exception">The runtime's own exception for the error, which the thread holds; null when it holds none.</param>
/// <param name="Evidence">What the dump shows of the error.</param>
internal sealed record FatalError(FatalErrorKind Kind, uint OSThreadId, ThreadActivity? Activity, CrashEvidence? Crash, ExceptionEvidence? Exception, FatalErrorEvidence Evidence)
{
    /// <summary>Whether the dump's crash record names the thread.</summary>
    public bool Recorded => Crash is { RecordedIn: CrashRecordSource.DumpFile };

    /// <summary>The record <see cref="Crash"/> was made from.</summary>
    public CrashRecord? Record { get; init; }

    /// <summary>
    /// Whether the thread's stack shows that no handler took the exception the record is of: Windows called its
    /// <c>UnhandledExceptionFilter</c>, which ends the process. Read only for a C++ exception, which code can catch.
    /// </summary>
    public bool NoHandler { get; init; }

    /// <summary>
    /// Whether the thread holds the exception that the runtime makes for a fatal error, not one that it had caught, or was
    /// throwing, when something else ended the process.
    /// </summary>
    public bool HoldsRuntimesOwn => FatalErrors.IsRuntimesOwn(Exception?.Exception);

    /// <summary>
    /// Whether nothing but the lack of an exception tells the crash from an exception that no code caught: that ends the process
    /// with the same signal.
    /// </summary>
    public bool MayBeOfException => Kind == FatalErrorKind.NativeCrash && Record is { Kind: CrashRecordKind.Signal, Code: FatalErrors.SigAbrt } && !HoldsRuntimesOwn && Evidence.AbortMessage is null;

    /// <summary>The type of the exception given to <c>Environment.FailFast</c>; null when none was, or the dump does not show it.</summary>
    public string? GivenException { get; init; }

    /// <summary>What ended the process, as a sentence says it after "with": "a stack overflow".</summary>
    public string What => Kind switch
    {
        FatalErrorKind.StackOverflow => "a stack overflow",
        FatalErrorKind.FailFast => "a call to Environment.FailFast",
        _ => "a crash in native code",
    };
}

/// <summary>
/// Finds the threads on which the runtime ended the process without an exception that code threw: a stack overflow, a
/// call to <c>Environment.FailFast</c>, or a crash in native code. The runtime does not dispatch an exception for them;
/// as it ends the process it makes its own exception the thread's last thrown one: its preallocated
/// <c>StackOverflowException</c> for a stack overflow, and its preallocated <c>ExecutionEngineException</c> for the
/// others, with the exception given to <c>Environment.FailFast</c> as the inner exception. A Linux core also records the
/// signal of the thread, and some Windows minidumps the exception code.
/// </summary>
internal static class FatalErrors
{
    /// <summary>The most characters read of the message given to <c>Environment.FailFast</c>, as of an exception's message.</summary>
    public const int MaxMessageLength = 4096;

    private const string StackOverflowType = "System.StackOverflowException";
    private const string ExecutionEngineType = "System.ExecutionEngineException";
    private const string SehExceptionType = "System.Runtime.InteropServices.SEHException";

    // STATUS_STACK_OVERFLOW.
    private const uint StackOverflowCode = 0xc00000fd;

    // SIGABRT.
    internal const uint SigAbrt = 6;

    // Cycles of more methods, and more frames before the cycle starts, are not looked for.
    private const int MaxCycle = 16;
    private const int MaxLead = 32;

    // A cycle is a cycle when it repeats at least this many times in a row.
    private const int MinRepeats = 3;

    // A cycle read from return addresses must repeat many more times: stack memory can hold stale values, and an
    // overflowed stack holds thousands of the calls of a recursion.
    internal const int MinReadRepeats = 64;

    /// <summary>The threads a fatal error ended; at most one when the dump's crash record names a thread.</summary>
    /// <param name="crash">What the dump's crash record says.</param>
    /// <param name="stacks">The threads' stacks.</param>
    /// <param name="exceptionOf">The exception a thread is throwing.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    /// <param name="site">What the dump's native side shows of a crash in native code; null when it is not read, as in tests.</param>
    public static IReadOnlyList<FatalError> Find(CrashRecord crash, ThreadStacks stacks, Func<ClrThread, ExceptionEvidence?> exceptionOf, CancellationToken cancellationToken, CrashSite? site = null)
    {
        if (crash.Kind == CrashRecordKind.None)
        {
            return [];
        }

        if (crash.Kind is CrashRecordKind.Signal or CrashRecordKind.Exception)
        {
            ThreadActivity? recorded = stacks.Activities.FirstOrDefault(a => a.Thread.OSThreadId == crash.OSThreadId);
            if (recorded is null)
            {
                return IsCrash(crash) || IsCxx(crash) ? [Create(FatalErrorKind.NativeCrash, crash, activity: null, exception: null, stacks, site, cancellationToken)] : [];
            }

            ExceptionEvidence? thrown = exceptionOf(recorded.Thread);
            FatalError? error = Classify(recorded, thrown, crash) is { } kind ? Create(kind, crash, recorded, thrown, stacks, site, cancellationToken) : null;

            // An abort on a thread whose exception a damaged dump lost is most likely that of an exception that no code caught.
            return error is null || (error.MayBeOfException && thrown is null && recorded.Thread.LostItsException) ? [] : [error];
        }

        List<FatalError> found = [];
        foreach (ThreadActivity activity in stacks.Activities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ExceptionEvidence? thrown = exceptionOf(activity.Thread);
            if (Classify(activity, thrown, crash: null) is { } kind)
            {
                found.Add(Create(kind, crash: null, activity, thrown, stacks, site, cancellationToken));
            }
        }

        if (found.Count > 0 || site is null)
        {
            return found;
        }

        // A C++ exception that no handler took ends the process through Windows' unhandled exception filter, which the
        // runtime's own dump of it is written from, and leaves the runtime no exception of its own; the record is on the
        // thread's stack. A thread that throws a managed exception other than the SEHException that managed code sees a
        // C++ exception as is ending the process for that exception.
        foreach (CrashRecord onStack in site.UnhandledCxxExceptions(cancellationToken))
        {
            ThreadActivity? activity = stacks.Activities.FirstOrDefault(a => a.Thread.OSThreadId == onStack.OSThreadId);
            ExceptionEvidence? thrown = activity is null ? null : exceptionOf(activity.Thread);
            if (thrown is null || thrown.Exception.Type == SehExceptionType)
            {
                found.Add(Create(FatalErrorKind.NativeCrash, crash: null, activity, thrown, stacks, site, cancellationToken, onStack));
            }
        }

        return found;
    }

    /// <summary>
    /// What ended the process on the thread, or null when it was not a fatal error: the thread was throwing an exception
    /// that code threw, or nothing shows that it crashed. <paramref name="crash"/> is the crash record when it names the
    /// thread.
    /// </summary>
    private static FatalErrorKind? Classify(ThreadActivity activity, ExceptionEvidence? exception, CrashRecord? crash)
    {
        // It never returns, so a thread in it is ending the process, whatever exception the thread holds: programs often call
        // it from the catch block of the exception that they cannot go on after.
        if (CallsFailFast(activity.Frames))
        {
            return FatalErrorKind.FailFast;
        }

        // Managed code that a C++ exception passes through sees it as an SEHException.
        bool runtimesOwn = IsRuntimesOwn(exception?.Exception);
        if (exception is not null && !runtimesOwn && !EndedByAnother(crash, activity) && !(crash is not null && IsCxx(crash) && exception.Exception.Type == SehExceptionType))
        {
            return null;
        }

        if (exception?.Exception.Type == StackOverflowType || crash is { Kind: CrashRecordKind.Exception, Code: StackOverflowCode })
        {
            return FatalErrorKind.StackOverflow;
        }

        // A fault in managed code becomes a managed exception, such as a NullReferenceException, which code can catch, so a
        // Windows record of one alone does not say that the process ended: a tool can write the dump when the exception is
        // raised. A Linux core records a pending signal only when that signal ended the process, also where the walk lists a
        // managed frame. Only native code raises a C++ exception, whatever frames the runtime's walk lists.
        bool ended = crash is { Kind: CrashRecordKind.Signal } || activity.Frames is not [{ Kind: ClrStackFrameKind.ManagedMethod }, ..];
        return runtimesOwn || (crash is not null && (IsCrash(crash) && ended || IsCxx(crash))) ? FatalErrorKind.NativeCrash : null;
    }

    /// <summary>
    /// Whether the signal that ended the process is not the one of the exception that the thread holds, as when native code
    /// crashes in a catch block. An exception that no code caught ends the process with SIGABRT, from the runtime's own
    /// dispatch of it. So another signal is of another error, and so is a SIGABRT inside a call to native code, unless the
    /// runtime's dispatch made the call, or the runtime raised the exception in it, as for a P/Invoke whose library is missing.
    /// Where a damaged dump lacks frames that would show either, an exception that no method caught is the one that ended it.
    /// Where it lost the stack of the exception, nothing tells, see <see cref="MayBeEndedByAnother"/>.
    /// </summary>
    private static bool EndedByAnother(CrashRecord? crash, ThreadActivity activity) =>
        crash is { Kind: CrashRecordKind.Signal } && IsCrash(crash)
        && (crash.Code != SigAbrt
            || AbortedInCall(activity)
                && !(activity.LacksFrames && CaughtExceptions.WentThroughAll(activity.Frames, activity.Thread.LastThrown))
                && !LostStackOfException(activity));

    /// <summary>
    /// Whether an abort can be of the exception that the thread holds as well as of the native code that it called, since a
    /// damaged dump lost the stack of the exception.
    /// </summary>
    internal static bool MayBeEndedByAnother(CrashRecord crash, ThreadActivity activity) =>
        crash is { Kind: CrashRecordKind.Signal, Code: SigAbrt } && AbortedInCall(activity) && LostStackOfException(activity);

    // Whether a thread stopped in a call to native code that neither the runtime's dispatch of an exception made nor raised one.
    private static bool AbortedInCall(ThreadActivity activity) =>
        NativeMethod(activity.Frames) is not null
        && Caller(activity.Frames, FatalErrorKind.NativeCrash) is not { Type.DisplayName: "System.Runtime.EH" }
        && !CaughtExceptions.IsAtThrow(session: null, activity.Frames, activity.Thread.LastThrown, out _);

    private static bool LostStackOfException(ThreadActivity activity) => activity.Thread.LastThrown is { } exception && ExceptionStack.IsLost(exception);

    /// <summary>
    /// Whether the thread's innermost frame is a managed method that has a name. A walk that starts in the runtime's own
    /// code can list a managed frame without a method, which is no managed code.
    /// </summary>
    internal static bool RunsManagedCode(ThreadActivity activity) => activity.Frames is [{ Kind: ClrStackFrameKind.ManagedMethod, Method: not null }, ..];

    /// <summary>
    /// Whether the record is of a C++ exception that Microsoft's C++ runtime threw: native code threw it, and code can
    /// catch it, so it is a crash only when the stack shows that nothing did.
    /// </summary>
    internal static bool IsCxx(CrashRecord crash) => crash is { Kind: CrashRecordKind.Exception, Code: CxxException.Code };

    /// <summary>
    /// Whether the exception is one the runtime made for a fatal error rather than one that code threw: a
    /// <c>StackOverflowException</c> or an <c>ExecutionEngineException</c> that was never thrown, so its stack trace is empty.
    /// </summary>
    internal static bool IsRuntimesOwn(ExceptionDetail? exception) =>
        exception is { Type: StackOverflowType or ExecutionEngineType, FrameCount: 0 };

    /// <summary>
    /// Whether the record is of a crash: a Linux signal that a fault or an abort raises (SIGILL, SIGABRT, SIGBUS, SIGFPE
    /// or SIGSEGV), or a Windows exception code of an error, such as an access violation. A breakpoint or SIGTRAP, which
    /// tools raise to dump a running process, and the codes of managed and C++ exceptions, which code can catch, are not.
    /// </summary>
    internal static bool IsCrash(CrashRecord crash) => crash switch
    {
        { Kind: CrashRecordKind.Signal, Code: 4 or 6 or 7 or 8 or 11 } => true,
        { Kind: CrashRecordKind.Exception, Code: var code } => (code & 0xf0000000) == 0xc0000000,
        _ => false,
    };

    /// <summary>Whether the innermost frames outside the core library are those of <c>Environment.FailFast</c>.</summary>
    private static bool CallsFailFast(IReadOnlyList<ClrStackFrame> frames)
    {
        foreach (ClrStackFrame frame in frames)
        {
            // Up to .NET 8 the method is code of the runtime itself, whose frame has its name.
            if (frame.Method is { } method && IsFailFast(method))
            {
                return true;
            }

            if (frame.Kind == ClrStackFrameKind.ManagedMethod && (frame.Method is not { } other || !ClrMapping.IsCoreLibrary(other)))
            {
                return false;
            }
        }

        return false;
    }

    private static bool IsFailFast(ClrMethod method) => method is { Name: "FailFast", Type.DisplayName: "System.Environment" } && ClrMapping.IsCoreLibrary(method);

    /// <summary>The fatal error on the thread, with what the dump shows of it.</summary>
    /// <param name="kind">What ended the process.</param>
    /// <param name="crash">What the dump's crash record says of the thread; null when the record does not name it.</param>
    /// <param name="activity">The managed thread and its frames; null for a thread that runs no managed code.</param>
    /// <param name="exception">The exception the thread holds; null when none.</param>
    /// <param name="stacks">The threads' stacks.</param>
    /// <param name="site">What the dump's native side shows; null when it is not read.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <param name="onStack">For a dump whose file records no crash, the record of the exception found on the thread's stack, which no handler took.</param>
    private static FatalError Create(FatalErrorKind kind, CrashRecord? crash, ThreadActivity? activity, ExceptionEvidence? exception, ThreadStacks stacks, CrashSite? site, CancellationToken cancellationToken, CrashRecord? onStack = null)
    {
        uint osThreadId = activity?.Thread.OSThreadId ?? crash!.OSThreadId;
        IReadOnlyList<ClrStackFrame> frames = activity?.Frames ?? [];
        ClrMethod? caller = Caller(frames, kind);
        ClrMethod? nativeMethod = kind == FatalErrorKind.NativeCrash ? NativeMethod(frames) : null;
        (IReadOnlyList<string> recursion, RecursionSource? source, int? returnAddresses) = kind == FatalErrorKind.StackOverflow && activity is not null
            ? RecursionOn(activity.Thread, stacks, cancellationToken)
            : ([], null, null);
        string? message = kind == FatalErrorKind.FailFast && activity is not null
            ? FailFastMessage(activity.Thread) ?? exception?.Exception.Message
            : null;
        // A C++ exception was raised by code, not by a fault: where it was thrown is the frame of the module that threw it.
        bool cxx = (onStack ?? crash) is { } raisedRecord && IsCxx(raisedRecord);
        CrashSiteFault? siteFault = kind == FatalErrorKind.NativeCrash && !cxx ? site?.Fault(crash, osThreadId, cancellationToken) : null;
        CrashRecord? record = onStack ?? Merge(crash, siteFault?.Saved?.Record);
        bool noHandler = onStack is not null || cxx && site?.InUnhandledExceptionFilter(osThreadId, cancellationToken) == true;
        (NativeFault Fault, NativeCodeLocation? Location)? raised = kind == FatalErrorKind.NativeCrash && record is not null
            ? site?.ExplainRaised(record, siteFault?.Saved, noHandler, fromStack: onStack is not null, cancellationToken)
            : null;
        NativeCodeLocation? fault = cxx ? raised?.Location : raised?.Location ?? siteFault?.Location;
        NativeFault? detail = raised?.Fault ?? (siteFault is null ? null : site?.Explain(record, siteFault.Saved, fault, activity?.Thread, cancellationToken));
        // glibc records why it aborted, as for a double free or a failed assertion; another abort leaves no message.
        string? abortMessage = kind == FatalErrorKind.NativeCrash && crash is { Kind: CrashRecordKind.Signal, Code: SigAbrt } ? site?.AbortMessage() : null;
        string where = activity is null
            ? string.Create(CultureInfo.InvariantCulture, $"OS thread 0x{osThreadId:x}")
            : string.Create(CultureInfo.InvariantCulture, $"thread {activity.Thread.ManagedThreadId}");
        var evidence = new FatalErrorEvidence
        {
            Title = kind switch
            {
                FatalErrorKind.StackOverflow => $"Stack overflow on {where}",
                FatalErrorKind.FailFast => $"Environment.FailFast on {where}",
                _ when cxx => noHandler ? $"Unhandled C++ exception on {where}" : $"C++ exception on {where}",
                _ when fault is { InRuntime: true } => $"Crash in the .NET runtime's own code on {where}",
                _ => $"Crash in native code on {where}",
            },
            Error = kind,
            Thread = activity is null ? null : ClrMapping.Thread(activity.Thread),
            OSThreadId = osThreadId,
            Recursion = recursion,
            RecursionSource = source,
            ReturnAddresses = returnAddresses,
            Message = message,
            NativeMethod = nativeMethod is null ? null : ClrMapping.Method(nativeMethod),
            Caller = caller is null ? null : ClrMapping.Method(caller),
            FaultLocation = fault,
            // Without a crash record, the runtime itself raised the error, as when it finds its own data damaged.
            DuringGarbageCollection = !cxx && (fault is { InRuntime: true } || kind == FatalErrorKind.NativeCrash && crash is null) ? site?.DuringGarbageCollection : null,
            AbortMessage = abortMessage,
            Fault = detail,
        };
        CrashEvidence? recorded = record is null ? null : CrashEvidenceOf(record, detail) with
        {
            RecordedIn = crash is null ? CrashRecordSource.ThreadStack : CrashRecordSource.DumpFile,
        };
        return new FatalError(kind, osThreadId, activity, recorded, exception, evidence)
        {
            Record = record,
            NoHandler = noHandler,
            GivenException = kind != FatalErrorKind.FailFast ? null
                : IsRuntimesOwn(exception?.Exception) ? exception!.Exception.InnerException?.Type
                : activity is null ? null : FailFastException(activity.Thread),
        };
    }

    /// <summary>
    /// The record of the fault: the dump's, with how the memory was accessed when only the record saved on the thread's
    /// stack says it, as a Linux signal frame's page fault error code does; else the saved one, when it is of a crash.
    /// </summary>
    private static CrashRecord? Merge(CrashRecord? dump, CrashRecord? saved) => (dump, saved) switch
    {
        (null, { } stack) => IsCrash(stack) ? stack : null,
        ({ Access: null } file, { Kind: CrashRecordKind.Signal, Access: { } access } stack) when file.Kind == stack.Kind && file.Code == stack.Code && file.FaultAddress == stack.FaultAddress && file.FaultAddress is not null
            => file with { Access = access },
        _ => dump,
    };

    /// <summary>
    /// The managed method that called <c>Environment.FailFast</c>, or the native code that crashed: the innermost managed
    /// frame outside <c>Environment.FailFast</c>, outside the stubs the runtime makes, such as the IL stub of a P/Invoke,
    /// which run no code of the program, and other than a P/Invoke itself.
    /// </summary>
    private static ClrMethod? Caller(IReadOnlyList<ClrStackFrame> frames, FatalErrorKind kind) => frames
        .FirstOrDefault(f => f is { Kind: ClrStackFrameKind.ManagedMethod, Method: { } m } && !IsStub(m) && !IsPInvoke(m) && !(kind == FatalErrorKind.FailFast && IsFailFast(m)))?.Method;

    /// <summary>
    /// The method through which managed code called the native code that crashed: the method of the first
    /// <c>InlinedCallFrame</c> above the innermost managed frame of the program, other than a stub, or, from .NET 11 on,
    /// the P/Invoke that is that frame, since its marshalling code runs as the method itself.
    /// </summary>
    private static ClrMethod? NativeMethod(IReadOnlyList<ClrStackFrame> frames) => frames
        .TakeWhile(f => f.Kind != ClrStackFrameKind.ManagedMethod || f.Method is { } m && (IsStub(m) || IsPInvoke(m)))
        .FirstOrDefault(f => f.Method is { } m && !IsStub(m) && (f.FrameName == HeapGraph.NativeCallFrame || IsPInvoke(m)))?.Method;

    internal static bool IsPInvoke(ClrMethod method) => (method.Attributes & System.Reflection.MethodAttributes.PinvokeImpl) != 0;

    private static bool IsStub(ClrMethod method) => IsStub(method.Type.DisplayName, method.Name);

    /// <summary>
    /// Whether a method is a stub the runtime makes, such as <c>IL_STUB_PInvoke</c>, which marshals the arguments of a
    /// P/Invoke: its class is <c>ILStubClass</c>, or <c>DomainBoundILStubClass</c> on .NET Framework, whose name the
    /// runtime does not always give.
    /// </summary>
    internal static bool IsStub(string? typeName, string? methodName) =>
        methodName?.StartsWith("IL_STUB", StringComparison.Ordinal) == true || typeName is "ILStubClass" or "DomainBoundILStubClass";

    /// <summary>
    /// The recursion that overflowed the thread's stack: read from its frames, or, when the stack walk stopped before the
    /// recursion, from the return addresses on the stack (see <see cref="ReadRecursion"/>). The walk stopped before it when
    /// it ended by itself within the frames kept of a stack, without a frame of any method of the recursion read.
    /// </summary>
    private static (IReadOnlyList<string> Methods, RecursionSource? Source, int? ReturnAddresses) RecursionOn(ClrThread thread, ThreadStacks stacks, CancellationToken cancellationToken)
    {
        if (stacks.GroupOf(thread) is not { } group)
        {
            return ([], null, null);
        }

        string[] walked = [.. group.Frames.Where(f => f.Kind == FrameKind.Managed).Select(f => f.Name)];
        if (Recursion(walked) is { Count: > 0 } recursion)
        {
            return (recursion, RecursionSource.StackWalk, null);
        }

        return group.FrameCount <= ClrMapping.MaxFrames && ReadRecursion(thread, cancellationToken) is { } read && !read.Methods.Any(walked.Contains)
            ? (read.Methods, RecursionSource.ReturnAddresses, read.ReturnAddresses)
            : ([], null, null);
    }

    /// <summary>
    /// The recursion that return addresses on the thread's stack show, without its stack walk: its methods in the order
    /// they call each other, and how many return addresses in a row return into them. Null when no cycle of up to 16
    /// methods repeats at least 64 times in a row, starting within the innermost 32 return addresses of those that the
    /// stack holds at least 64 times.
    /// </summary>
    internal static (IReadOnlyList<string> Methods, int ReturnAddresses)? ReadRecursion(ClrThread thread, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> names = ReturnAddresses.Repeated(thread, MinReadRepeats, cancellationToken);
        if (Cycle(names, MinReadRepeats) is not var (start, length, run))
        {
            return null;
        }

        // A return address belongs to the method that made the call, so these names are the frames' shifted by one: the
        // same cycle, which Methods names the same however it starts.
        return (Methods(names.Skip(start).Take(length)), run + length);
    }

    private static CrashEvidence CrashEvidenceOf(CrashRecord crash, NativeFault? detail) => new()
    {
        Title = $"{CrashText.DescribeFault(crash, detail)} on {CrashText.OSThread(crash.OSThreadId)}",
        OSThreadId = crash.OSThreadId,
        Signal = crash.Kind == CrashRecordKind.Signal ? (int)crash.Code : null,
        ExceptionCode = crash.Kind == CrashRecordKind.Exception ? CrashText.ExceptionCode(crash.Code) : null,
        Unhandled = null,
        SignalCode = crash.SignalCode,
        FaultAddress = crash.FaultAddress is { } address ? Hex.Address(address) : null,
        FaultAccess = crash.Access,
        InstructionAddress = crash.InstructionAddress is { } instruction ? Hex.Address(instruction) : null,
    };

    /// <summary>
    /// The message given to <c>Environment.FailFast</c>: the string that a frame of <c>Environment.FailFast</c> pins
    /// while it passes the text to the runtime, or, up to .NET 8, that the runtime's own frame for it keeps. Null when no
    /// frame has exactly one string, as when the caller gave no message, or the dump does not hold the string.
    /// </summary>
    private static string? FailFastMessage(ClrThread thread)
    {
        ClrObject? pinned = null;
        foreach (ClrStackRoot root in ThreadWalk.Roots(thread))
        {
            if (root is not { StackFrame: { Method: { } method } frame } || !(root.IsPinned || frame.Kind == ClrStackFrameKind.Runtime) || !IsFailFast(method) || root.Object is not { IsValid: true, Type.IsString: true } text)
            {
                continue;
            }

            if (pinned is { } other && other.Address != text.Address)
            {
                // The runtime's own callers pass a second text; which is the message is not known.
                return null;
            }

            pinned = text;
        }

        return pinned?.AsString(MaxMessageLength) is { } message ? ObjectReader.Sanitize(message) : null;
    }

    /// <summary>
    /// The type of the exception given to <c>Environment.FailFast</c>, which its frames reference; null when they reference
    /// none, or several.
    /// </summary>
    private static string? FailFastException(ClrThread thread)
    {
        ClrObject[] given = [.. ThreadWalk.Roots(thread)
            .Where(static r => r is { StackFrame.Method: { } method, Object: { IsValid: true, IsException: true } } && IsFailFast(method))
            .Select(static r => r.Object)
            .DistinctBy(static o => o.Address)];
        return given is [{ Type.DisplayName: { } type }] ? type : null;
    }

    /// <summary>
    /// The methods of the cycle that repeats on a stack, in the order they call each other (see <see cref="Methods"/>); one
    /// method when it calls itself, and none when no cycle of up to 16 methods repeats at least 3 times in a row within the
    /// innermost 32 frames of <paramref name="names"/>, the managed frames of the stack, innermost first. Of the cycles that
    /// repeat, the one that repeats over the most frames is taken, and of those the shortest. A method that appears twice
    /// in the cycle is listed once.
    /// </summary>
    internal static IReadOnlyList<string> Recursion(IReadOnlyList<string> names) =>
        Cycle(names, MinRepeats) is var (start, length, _) ? Methods(names.Skip(start).Take(length)) : [];

    /// <summary>
    /// Where the cycle that <see cref="Recursion"/> looks for starts in <paramref name="names"/>, how many entries it has,
    /// and how many entries from its start equal the entry one cycle further; null when no cycle repeats at least
    /// <paramref name="minRepeats"/> times.
    /// </summary>
    private static (int Start, int Length, int Run)? Cycle(IReadOnlyList<string> names, int minRepeats)
    {
        (int Length, int Start, int Run) best = (0, 0, 0);
        for (int length = 1; length <= MaxCycle; length++)
        {
            for (int start = 0; start <= MaxLead && start + length < names.Count; start++)
            {
                int run = 0;
                while (start + run + length < names.Count && names[start + run] == names[start + run + length])
                {
                    run++;
                }

                if (run >= length * (minRepeats - 1) && run > best.Run)
                {
                    best = (length, start, run);
                }
            }
        }

        return best.Length == 0 ? null : (best.Start, best.Length, best.Run);
    }

    /// <summary>
    /// The methods of one turn of a cycle, given innermost first as a stack lists them, in the order they call each other,
    /// starting where that order sorts first by name. Where a turn starts on a stack depends only on where the stack ran
    /// out, and the same recursion must read the same in every dump of it.
    /// </summary>
    private static List<string> Methods(IEnumerable<string> innermostFirst)
    {
        string[] calls = [.. innermostFirst.Reverse()];
        int first = 0;
        for (int start = 1; start < calls.Length; start++)
        {
            if (CompareTurns(calls, start, first) < 0)
            {
                first = start;
            }
        }

        return [.. calls[first..].Concat(calls[..first]).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>Compares the turns of <paramref name="cycle"/> that start at <paramref name="a"/> and at <paramref name="b"/>, name by name.</summary>
    private static int CompareTurns(string[] cycle, int a, int b)
    {
        for (int i = 0; i < cycle.Length; i++)
        {
            int order = string.CompareOrdinal(cycle[(a + i) % cycle.Length], cycle[(b + i) % cycle.Length]);
            if (order != 0)
            {
                return order;
            }
        }

        return 0;
    }
}
