// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Code;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// How far the handling of the exception that a thread is throwing has come, for the evidence of that exception that every
/// rule cites: the catch block that caught it, or the finally block that runs before that catch block does.
/// </summary>
internal static class CaughtExceptions
{
    // The frame of the runtime where it prepares a method for its first call.
    private const string PrestubFrame = "PrestubMethodFrame";

    // The most bytes of code that load the arguments of a call to native code.
    private const int MaxCallSetup = 64;

    /// <summary>
    /// The catch clause whose handler the thread runs for the exception it throws, which the dump then shows caught: a
    /// frame of a method the exception passed through stands in the handler of a catch clause for the exception's type
    /// or a base type of it, or of one with a filter, which accepted it. Or the finally block that the thread runs for it:
    /// the runtime runs those once it has found the catch block that takes the exception. Both null when the exception is
    /// marked unhandled, when the thread raises it, for the first time or again, when no frame stands in such a handler,
    /// and when the frames' IL offsets or the methods' clauses cannot be read, as for code whose IL-to-native map the dump
    /// lacks. Where neither the dump nor this machine has the clauses, also the file that does.
    /// </summary>
    public static (CaughtBy? CaughtBy, FinallyRun? RunsFinally, string? MissingFile) Find(DumpSession session, IReadOnlyDictionary<ulong, DispatchedException>? dispatched, ClrThread thread, ExceptionDetail detail, SourceLines sources)
    {
        if (dispatched?.GetValueOrDefault(thread.Address) is { Unhandled: true }
            || thread.LastThrown is not { Type: { } type } exception
            || Hex.Address(exception.Address) != detail.Address)
        {
            return default;
        }

        // Where the exception passed through each method, by the IL offset of its stack trace's frame: a return
        // address, so the call that threw or that the exception passed through is the instruction before it.
        Dictionary<ulong, int?> passedThrough = [];
        ClrMethod? outermost = null;
        foreach (ClrStackFrame traced in ExceptionStack.Frames(exception))
        {
            if (traced.Method is { MethodDesc: not 0 } through)
            {
                outermost = through;
                if (!passedThrough.ContainsKey(through.MethodDesc))
                {
                    passedThrough.Add(through.MethodDesc, traced.InstructionPointer == 0 ? null : StackReport.IlOffset(through, traced.InstructionPointer - 1, session).Offset);
                }
            }
        }

        HashSet<string> catches = [];
        for (ClrType? at = type; at is not null; at = at.BaseType)
        {
            if (at.DisplayName is { } name)
            {
                catches.Add(name);
            }
        }

        // The handler of an exception runs on top of the frames that raised it, so a frame below them, as the catch block
        // that called the method which now throws, handles another one.
        ClrStackFrame? above = null;
        string? missing = null;
        foreach (ClrStackFrame frame in ThreadWalk.Frames(thread, includeContext: true).TakeWhile(FramesAbove(session, exception)))
        {
            ulong ip = ThreadWalk.CodeAddress(frame, above, session.Dac);
            above = frame;
            if (frame is not { Kind: ClrStackFrameKind.ManagedMethod, Method: { } method }
                || !passedThrough.TryGetValue(method.MethodDesc, out int? thrownAt) || thrownAt is not { } through
                || StackReport.IlOffset(method, ip, session).Offset is not { } offset)
            {
                continue;
            }

            if (MethodBodyReader.Read(session, method).IL is not { } il)
            {
                missing ??= CodeReader.IsOfProgram(method.Type.Module) ? CodeTarget.FileName(method.Type.Module) : null;
                continue;
            }

            // The exception passed through the clause's try block and the frame runs its handler: an exception thrown
            // inside that handler, which no clause has caught yet, passed through the handler, not the try block.
            ExceptionClause? clause = il.ExceptionClauses.FirstOrDefault(c => c.Kind != ExceptionClauseKind.Unknown
                && Covers(c, through)
                && offset >= c.HandlerOffset && offset < c.HandlerOffset + c.HandlerLength
                && (c.Kind != ExceptionClauseKind.Catch || c.CatchType is { } caught && catches.Contains(Unscoped(caught))));
            if (clause is null)
            {
                continue;
            }

            (SourceLocation? source, SourceNote? note) = sources.Find(method, offset);
            if (clause.Kind is ExceptionClauseKind.Catch or ExceptionClauseKind.Filter)
            {
                return (new CaughtBy
                {
                    Method = ClrMapping.MethodName(method),
                    MethodDesc = Hex.Address(method.MethodDesc),
                    CatchType = clause.CatchType is { } caught ? Unscoped(caught) : FilteredType(il, clause),
                    FilterOffset = clause.FilterOffset,
                    PassedAt = through,
                    TryOffset = clause.TryOffset,
                    TryLength = clause.TryLength,
                    HandlerOffset = clause.HandlerOffset,
                    HandlerLength = clause.HandlerLength,
                    RunsAt = offset,
                    Source = source,
                    SourceNote = note,
                }, null, null);
            }

            // The trace of an exception ends in the method that catches it.
            return outermost is { } catching && MayCatch(session, catching, passedThrough[catching.MethodDesc])
                ? (null, new FinallyRun
                {
                    Method = ClrMapping.MethodName(method),
                    MethodDesc = Hex.Address(method.MethodDesc),
                    CatchMethod = ClrMapping.MethodName(catching),
                    PassedAt = through,
                    TryOffset = clause.TryOffset,
                    TryLength = clause.TryLength,
                    HandlerOffset = clause.HandlerOffset,
                    HandlerLength = clause.HandlerLength,
                    RunsAt = offset,
                    Source = source,
                    SourceNote = note,
                }, null)
                : default;
        }

        return (null, null, missing);
    }

    /// <summary>
    /// Whether the thread is stopped where its exception was raised: above the runtime's exception frame there are
    /// only runtime transitions and the core library's exception dispatch (<c>System.Runtime.EH</c>, .NET 9 and
    /// later), as on Windows, where dispatch calls into the runtime to write the dump. A thread running a catch block has
    /// the handler's frames above them.
    /// </summary>
    /// <param name="session">The open dump, for the IL of a catch block; null when only its runtime is known.</param>
    /// <param name="frames">The thread's innermost frames.</param>
    /// <param name="exception">The exception that the thread is throwing.</param>
    /// <param name="again">Whether an earlier throw raised it first, as when a catch block throws it again: its trace then starts elsewhere.</param>
    public static bool IsAtThrow(DumpSession? session, IReadOnlyList<ClrStackFrame> frames, ClrException? exception, out bool again)
    {
        again = false;
        bool dispatching = false;
        for (int i = 0; i < frames.Count; i++)
        {
            ClrStackFrame frame = frames[i];
            if (frame.Kind == ClrStackFrameKind.Runtime)
            {
                if (Raises(session, frame, frames.Skip(i + 1).FirstOrDefault(static f => !IsStub(f)), exception, dispatching))
                {
                    again = frame.FrameName is not (PrestubFrame or HeapGraph.NativeCallFrame)
                        && frames.Skip(i + 1).FirstOrDefault(static f => f.Kind == ClrStackFrameKind.ManagedMethod)?.Method is { } raising
                        && exception is not null && ExceptionStack.Frames(exception).FirstOrDefault()?.Method is { } first
                        && first.MethodDesc != raising.MethodDesc;
                    return true;
                }
            }
            else if (IsDispatch(frame))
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

    /// <summary>Whether a frame, taken innermost first, stands above every frame that raises an exception.</summary>
    private static Func<ClrStackFrame, bool> FramesAbove(DumpSession session, ClrException exception)
    {
        ClrStackFrame? pending = null;
        bool dispatching = false;
        return frame =>
        {
            // Whether a helper's frame raises shows only in the frame that called it.
            if (pending is not null && Raises(session, pending, frame, exception, dispatching))
            {
                return false;
            }

            if (pending is null || !IsStub(frame))
            {
                pending = frame.Kind == ClrStackFrameKind.Runtime ? frame : null;
                dispatching = frame.Kind == ClrStackFrameKind.Runtime ? dispatching : IsDispatch(frame);
            }

            return true;
        };
    }

    private static bool IsDispatch(ClrStackFrame frame) => frame.Method is { Type.DisplayName: "System.Runtime.EH" } method && ClrMapping.IsCoreLibrary(method);

    // A stub that marshals the arguments of a P/Invoke stands between the runtime's frame and the method that called it, and
    // the trace of an exception leaves it out.
    private static bool IsStub(ClrStackFrame frame) => frame.Method is { } method && FatalErrors.IsStub(method.Type.DisplayName, method.Name);

    /// <summary>
    /// Whether the runtime raises an exception from a frame of its own. An exception that a runtime helper raises, such as
    /// the <c>OutOfMemoryException</c> of an allocation, is dispatched from the helper's frame, and on Linux and macOS the
    /// helper's frame is the innermost one. Before .NET 9, and on .NET Framework, the runtime dispatches every exception
    /// from a helper, so a <c>throw</c> leaves the frame of the throw helper innermost. What preparing a method fails with,
    /// such as the <c>InvalidProgramException</c> of IL the JIT rejects, is raised from the prestub's frame, and the
    /// exception's trace starts at the method that frame prepares, or at its caller when that method is a P/Invoke. The core
    /// library calls the runtime as native code for a cast that fails, a static constructor and an assembly to load, and
    /// the runtime looks for the library of a P/Invoke at the first call: those exceptions leave the frame of a call to
    /// native code innermost.
    /// </summary>
    private static bool Raises(DumpSession? session, ClrStackFrame frame, ClrStackFrame? caller, ClrException? exception, bool dispatching) => frame.FrameName switch
    {
        { } name when name.EndsWith("ExceptionFrame", StringComparison.Ordinal) => true,
        "DynamicHelperFrame" => dispatching || RaisedBy(caller, exception),
        { } name when name.StartsWith(HeapGraph.HelperFrame, StringComparison.Ordinal) => RaisedBy(caller, exception) || RaisedAgainBy(session, caller, exception),
        PrestubFrame => Prepared(frame, exception) && RaisedBy(caller, exception) || RaisedByCall(caller, exception),
        HeapGraph.NativeCallFrame => RaisedByCall(caller, exception),
        _ => false,
    };

    /// <summary>
    /// Whether the exception was raised in the frame that called the helper, so the helper is not one that a catch
    /// block or a finally block calls: the exception's stack trace has the same frame, at the same stack address. A
    /// handler runs as a funclet, with a frame of its own. Any frame of the trace counts, not only the first: an
    /// exception that <c>ExceptionDispatchInfo</c> throws again keeps the frames of its first throw ahead of the
    /// frames of this one.
    /// </summary>
    private static bool RaisedBy(ClrStackFrame? caller, ClrException? exception) => PassedThrough(caller, exception).Any();

    /// <summary>
    /// Whether the frame that called the helper is a catch block that throws the exception again, which its trace does not
    /// record: the trace goes on past the method that caught the exception, where it ended until then, or, when nothing
    /// called that method, the block's code calls the helper for a <c>throw;</c>.
    /// </summary>
    private static bool RaisedAgainBy(DumpSession? session, ClrStackFrame? caller, ClrException? exception)
    {
        if (caller is not { Kind: ClrStackFrameKind.ManagedMethod, Method: { } method } || exception is null)
        {
            return false;
        }

        ClrStackFrame[] trace = [.. ExceptionStack.Frames(exception)];
        int caught = Array.FindLastIndex(trace, f => f.Method?.MethodDesc == method.MethodDesc && f.StackPointer > caller.StackPointer);
        if (caught < 0)
        {
            return false;
        }

        return trace.Skip(caught + 1).Any(f => f.StackPointer > trace[caught].StackPointer)
            || session is not null && MethodBodyReader.Read(session, method).IL is { } il
                && StackReport.IlOffset(method, caller.InstructionPointer - 1, session).Offset is { } offset
                && il.Instructions.FirstOrDefault(i => i.Offset == offset)?.OpCode == "rethrow";
    }

    /// <summary>
    /// Whether the exception was raised in the very call that the caller makes now. A method that caught an exception, and
    /// then calls native code from the same frame, makes another call.
    /// </summary>
    private static bool RaisedByCall(ClrStackFrame? caller, ClrException? exception) => PassedThrough(caller, exception).Any(f => AreAtSameCall(f, caller!)
        // Precompiled code of the core library announces a call to native code before it loads the arguments, and the frame
        // has the address of that.
        || (long)(f.InstructionPointer - caller!.InstructionPointer) is > 0 and <= MaxCallSetup && caller.Method is { CompilationType: MethodCompilationType.Ngen } method && ClrMapping.IsCoreLibrary(method));

    /// <summary>
    /// The exception's frames that are the caller's: of the same method, at the same stack address. ClrMD describes no dynamic
    /// method, such as a compiled expression, and none that a damaged dump lost, so a frame of one is known by the call it makes.
    /// </summary>
    private static IEnumerable<ClrStackFrame> PassedThrough(ClrStackFrame? caller, ClrException? exception) =>
        caller is { Kind: ClrStackFrameKind.ManagedMethod } && exception is not null
            ? ExceptionStack.Frames(exception).Where(f => f.Kind == ClrStackFrameKind.ManagedMethod && f.StackPointer == caller.StackPointer
                && (caller.Method is { } method && f.Method is { } traced ? traced.MethodDesc == method.MethodDesc : AreAtSameCall(f, caller)))
            : [];

    // The trace has the return address, or an address inside the call.
    private static bool AreAtSameCall(ClrStackFrame traced, ClrStackFrame caller) => (long)(traced.InstructionPointer - caller.InstructionPointer) is >= -4 and <= 0;

    /// <summary>
    /// Whether the exception went through every managed method that the thread's frames still show. The trace of one that was
    /// caught ends in the method that caught it, so methods further out are not in it.
    /// </summary>
    public static bool WentThroughAll(IReadOnlyList<ClrStackFrame> frames, ClrException? exception) =>
        exception is null || ExceptionStack.Frames(exception).LastOrDefault() is not { } outermost
        || !frames.Any(f => f.Kind == ClrStackFrameKind.ManagedMethod && f.StackPointer > outermost.StackPointer);

    /// <summary>Whether the exception's trace starts at the method that the prestub's frame prepares.</summary>
    private static bool Prepared(ClrStackFrame prestub, ClrException? exception) =>
        prestub.Method is { } method &&
        exception is not null && ExceptionStack.Frames(exception).FirstOrDefault() is { Method: { } first } &&
        first.MethodDesc == method.MethodDesc;

    /// <summary>Whether a clause of the method may catch what passed through it at an offset, as far as its IL can be read.</summary>
    private static bool MayCatch(DumpSession session, ClrMethod method, int? passedAt) =>
        passedAt is { } offset && MethodBodyReader.Read(session, method).IL is { } il
        && il.ExceptionClauses.Any(c => c.Kind is ExceptionClauseKind.Catch or ExceptionClauseKind.Filter && Covers(c, offset));

    private static bool Covers(ExceptionClause clause, int offset) => offset >= clause.TryOffset && offset < clause.TryOffset + clause.TryLength;

    /// <summary>
    /// The type that a clause with a filter takes: a compiler starts the filter with a check of the type that the source
    /// gives, and leaves the check out when it gives none.
    /// </summary>
    private static string FilteredType(MethodIL il, ExceptionClause clause) =>
        il.Instructions.FirstOrDefault(i => i.Offset == clause.FilterOffset) is { OpCode: "isinst", Operand: { } filtered } ? Unscoped(filtered) : "System.Object";

    // A type of another assembly, as "[System.Runtime]System.FormatException", by its full name.
    private static string Unscoped(string type) => type[(type.StartsWith('[') ? type.IndexOf(']', StringComparison.Ordinal) + 1 : 0)..];
}
