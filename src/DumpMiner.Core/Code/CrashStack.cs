// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Rules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>What made the innermost method of a crash stop.</summary>
internal enum CrashStop
{
    /// <summary>The processor refused the instruction, and the runtime made an exception of it.</summary>
    Fault,

    /// <summary>
    /// What the method called was refused memory: a stub between it and the method it calls, the object of the call; or a
    /// helper of the runtime, such as the write barrier, the address that it was told to store a reference at.
    /// </summary>
    FaultInCall,

    /// <summary>Code threw the exception.</summary>
    Throw,
}

/// <summary>The frames an exception went through, from the one that threw it on, with what the thread's stack still holds of them.</summary>
internal sealed class CrashStack
{
    private CrashStack(IReadOnlyList<CrashFrame> frames, CrashStop stop)
    {
        Frames = frames;
        Stop = stop;
    }

    /// <summary>The frames, innermost first. While the thread is still where it threw, they go on to the thread's start.</summary>
    public IReadOnlyList<CrashFrame> Frames { get; }

    public CrashStop Stop { get; }

    /// <summary>The frame at a position; null past the last one.</summary>
    public CrashFrame? this[int index] => index >= 0 && index < Frames.Count ? Frames[index] : null;

    /// <summary>The frames of an exception; null when it has none, or the method that threw is not known.</summary>
    /// <param name="session">The open dump.</param>
    /// <param name="runtime">The runtime.</param>
    /// <param name="code">Reads the methods' IL.</param>
    /// <param name="exception">The exception.</param>
    /// <param name="thread">The thread that threw it; null when it is not known.</param>
    public static CrashStack? Read(DumpSession session, ClrRuntime runtime, CodeReader code, ClrException exception, ClrThread? thread)
    {
        List<ClrStackFrame> recorded = [.. exception.EnumerateExceptionStackTrace()];
        if (recorded is not [{ Method: { } thrower } first, ..])
        {
            return null;
        }

        IReadOnlyList<DacFrame> live = thread is null ? [] : session.Dac?.Frames(thread.OSThreadId) ?? [];
        int at = live.Index().Where(f => f.Item.StackPointer == first.StackPointer && f.Item.InstructionPointer - first.InstructionPointer <= 1)
            .Select(static f => f.Index).DefaultIfEmpty(-1).First();
        string? runtimeFrame = at < 0 || live[at].RuntimeFrame == 0 ? null
            : ThreadWalk.Frames(thread!).FirstOrDefault(f => f.Kind == ClrStackFrameKind.Runtime && f.StackPointer == live[at].RuntimeFrame)?.FrameName;

        // The exception keeps the address of the instruction that was refused; of a call, an address inside the call.
        NativeCode? native = NativeCode.At(session, runtime, thrower.Type.Module, first.InstructionPointer + 1, returns: true);
        bool exact = native is { IsWhole: true } ? native.IndexOf(first.InstructionPointer) >= 0
            : runtimeFrame is not null ? runtimeFrame == ThreadWalk.FaultFrameName && live[at].InstructionPointer == first.InstructionPointer
            // Of a part of the code, only that a call ends there can be seen.
            : native is not null && !(native.IndexBefore(first.InstructionPointer + 1) is >= 0 and var before && native.IsCall(before));
        CrashStop stop = exact ? CrashStop.Fault
            : runtimeFrame is null || runtimeFrame == ThrowRegisters.FrameName || runtimeFrame.StartsWith("HelperMethodFrame", StringComparison.Ordinal) ? CrashStop.Throw
            : CrashStop.FaultInCall;

        List<CrashFrame> frames = [];
        if (at >= 0)
        {
            foreach (DacFrame frame in live.Skip(at))
            {
                bool faulted = frames.Count == 0 && exact;
                if ((frames.Count == 0 ? thrower : runtime.GetMethodByInstructionPointer(faulted ? frame.InstructionPointer : frame.InstructionPointer - 1)) is { } method)
                {
                    // The frame of a fault has every register, also when a helper that the method called was refused.
                    bool allRegisters = frames.Count == 0 && (exact || runtimeFrame == ThreadWalk.FaultFrameName);
                    frames.Add(new CrashFrame(session, runtime, code, method, frame.InstructionPointer, faulted, frame, allRegisters));
                }
            }
        }
        else
        {
            foreach (ClrStackFrame frame in recorded)
            {
                bool faulted = frames.Count == 0 && exact;
                if (frame.Method is { } method)
                {
                    frames.Add(new CrashFrame(session, runtime, code, method, faulted ? frame.InstructionPointer : frame.InstructionPointer + 1, faulted, null, faulted));
                }
            }
        }

        return new CrashStack(frames, stop);
    }

    /// <summary>
    /// The frame that called the one at a position. The code of a handler runs as a method of its own above the frame of
    /// the method it belongs to, which has the call.
    /// </summary>
    public int CallerOf(int index)
    {
        CrashFrame frame = Frames[index];
        if (frame.IsInHandler)
        {
            for (int i = index + 1; i < Frames.Count; i++)
            {
                if (Frames[i].Method.MethodDesc == frame.Method.MethodDesc)
                {
                    return i + 1;
                }
            }
        }

        return index + 1;
    }

    /// <summary>Whether a frame's method is the program's own.</summary>
    public static bool IsProgram(CrashFrame frame) => RuleSupport.IsProgramFrame(ClrMapping.MethodName(frame.Method), ClrMapping.FileName(frame.Method.Type.Module.Name));
}
