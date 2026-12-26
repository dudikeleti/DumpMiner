// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using DumpMiner.Dumps;
using DumpMiner.Native;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>The runtime's walk of a thread's stack, which every reader of a thread's frames goes through.</summary>
internal static class ThreadWalk
{
    /// <summary>The runtime's frame that keeps the registers of an instruction which the processor refused.</summary>
    public const string FaultFrameName = "FaultingExceptionFrame";

    // CONTEXT_EXCEPTION_ACTIVE, the same for every architecture.
    private const uint ExceptionActive = 0x0800_0000;

    /// <summary>Whether a damaged dump lost the stack of <paramref name="thread"/> (see <see cref="LostStacks"/>), so that it has neither frames nor roots.</summary>
    public static bool IsLost(ClrThread thread) => thread.Runtime.DataTarget.DataReader is WalkContextReader walk && walk.LacksStack(thread.OSThreadId);

    /// <summary>What the runtime reports that <paramref name="thread"/> references from its stack and registers; nothing where the dump lost the stack.</summary>
    public static IEnumerable<ClrStackRoot> Roots(ClrThread thread) => IsLost(thread) ? [] : thread.EnumerateStackRoots();

    /// <summary>
    /// The frames the runtime's walk lists for <paramref name="thread"/>, innermost first; none where it finds none, as on a
    /// thread that runs only native code, and where the dump lost the stack. For such a thread ClrMD gives one, from a buffer that nothing was written to: what
    /// was read last into that memory, such as the outermost frame of the thread walked before, <c>Main</c> among them. A
    /// walk starts in managed code only where the thread's registers stand (or those of its <see cref="ManagedCallers"/>), and
    /// otherwise at a frame of the runtime.
    /// </summary>
    /// <param name="thread">The thread.</param>
    /// <param name="includeContext">Whether to read each frame's registers.</param>
    /// <param name="maxFrames">The most frames to read; null for ClrMD's own limit.</param>
    public static IEnumerable<ClrStackFrame> Frames(ClrThread thread, bool includeContext = false, int? maxFrames = null)
    {
        if (IsLost(thread))
        {
            return [];
        }

        IEnumerable<ClrStackFrame> frames = maxFrames is { } most ? thread.EnumerateStackTrace(includeContext, most) : thread.EnumerateStackTrace(includeContext);
        return frames.Take(2).ToArray() is [{ Kind: ClrStackFrameKind.ManagedMethod } only] && !IsWhereItStarts(thread, only) ? [] : frames;
    }

    /// <summary>
    /// The address of the code that <paramref name="frame"/> runs, for its place in the method's IL and source: a caller's
    /// frame stands at the instruction after its call, which can belong to the next line. So does the innermost frame of a
    /// thread that is walked from managed code whose call has not returned (see <see cref="ManagedCallers"/>). A frame whose
    /// own instruction the processor refused stands at that instruction, and the one before it can belong to another line.
    /// </summary>
    /// <param name="frame">The frame, walked with its registers.</param>
    /// <param name="above">The frame that the walk lists before it; null when it is the innermost.</param>
    public static ulong CodeAddress(ClrStackFrame frame, ClrStackFrame? above)
    {
        bool returnsHere = above is null
            ? frame.Thread is { } thread && thread.Runtime.DataTarget.DataReader is WalkContextReader walk && walk.ManagedCaller(thread.OSThreadId) is { RipIsExact: false }
            : !(above.FrameName == FaultFrameName && Faulted(frame));
        return returnsHere ? frame.InstructionPointer - 1 : frame.InstructionPointer;
    }

    // Below the frame of a fault. A helper that the method called, such as the write barrier, can be what was refused: the
    // runtime then has the method stand after that call, and clears the flag that says that its own instruction failed.
    private static bool Faulted(ClrStackFrame frame)
    {
        ReadOnlySpan<byte> context = frame.Context;
        int flags = frame.Thread?.Runtime.DataTarget.DataReader.Architecture == Architecture.X64 ? (int)Marshal.OffsetOf<AMD64Context>(nameof(AMD64Context.ContextFlags)) : 0;
        return context.Length >= flags + sizeof(uint) && (BinaryPrimitives.ReadUInt32LittleEndian(context[flags..]) & ExceptionActive) != 0;
    }

    // Where the registers cannot be read, as those of an architecture that DumpMiner does not know, the frame is taken as given.
    private static bool IsWhereItStarts(ClrThread thread, ClrStackFrame frame) =>
        ThreadRegisters.WalkStart(thread.Runtime.DataTarget.DataReader, thread.OSThreadId, new byte[ThreadRegisters.ContextSize]) is not { } registers
        || registers == (frame.InstructionPointer, frame.StackPointer);
}
