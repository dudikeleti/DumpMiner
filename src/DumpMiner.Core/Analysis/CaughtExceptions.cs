// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>Where a thread caught the exception it is throwing, for the evidence of that exception that every rule cites.</summary>
internal static class CaughtExceptions
{
    /// <summary>
    /// The catch clause whose handler the thread runs for the exception it throws, which the dump then shows caught: a
    /// frame of a method the exception passed through stands in the handler of a catch clause for the exception's type
    /// or a base type of it. Null when the exception is marked unhandled, when no frame stands in such a handler, and
    /// when the frames' IL offsets or the methods' clauses cannot be read, as for code whose IL-to-native map the dump
    /// lacks.
    /// </summary>
    public static CaughtBy? Find(DumpSession session, IReadOnlyDictionary<ulong, DispatchedException>? dispatched, ClrThread thread, ExceptionDetail detail, SourceLines sources)
    {
        if (dispatched?.GetValueOrDefault(thread.Address) is { Unhandled: true }
            || thread.CurrentException is not { Type: { } type } exception
            || Hex.Address(exception.Address) != detail.Address)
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
            if (at.DisplayName is { } name)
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
                    MethodDesc = Hex.Address(method.MethodDesc),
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
}
