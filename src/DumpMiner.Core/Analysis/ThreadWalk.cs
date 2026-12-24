// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>The runtime's walk of a thread's stack, which every reader of a thread's frames goes through.</summary>
internal static class ThreadWalk
{
    /// <summary>
    /// The frames the runtime's walk lists for <paramref name="thread"/>, innermost first; none where it finds none, as on a
    /// thread that runs only native code. For such a thread ClrMD gives one, from a buffer that nothing was written to: what
    /// was read last into that memory, such as the outermost frame of the thread walked before, <c>Main</c> among them. A
    /// walk starts in managed code only where the thread's registers stand, and otherwise at a frame of the runtime.
    /// </summary>
    /// <param name="thread">The thread.</param>
    /// <param name="includeContext">Whether to read each frame's registers.</param>
    /// <param name="maxFrames">The most frames to read; null for ClrMD's own limit.</param>
    public static IEnumerable<ClrStackFrame> Frames(ClrThread thread, bool includeContext = false, int? maxFrames = null)
    {
        IEnumerable<ClrStackFrame> frames = maxFrames is { } most ? thread.EnumerateStackTrace(includeContext, most) : thread.EnumerateStackTrace(includeContext);
        return frames.Take(2).ToArray() is [{ Kind: ClrStackFrameKind.ManagedMethod } only] && !IsWhereItRuns(thread, only) ? [] : frames;
    }

    // Where the registers cannot be read, as those of an architecture that DumpMiner does not know, the frame is taken as given.
    private static bool IsWhereItRuns(ClrThread thread, ClrStackFrame frame) =>
        ThreadRegisters.Pointers(thread.Runtime.DataTarget.DataReader, thread.OSThreadId, new byte[ThreadRegisters.ContextSize]) is not { } registers
        || registers == (frame.InstructionPointer, frame.StackPointer);
}
