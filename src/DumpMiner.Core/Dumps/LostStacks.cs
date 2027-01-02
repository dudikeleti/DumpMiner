// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>
/// Finds the threads whose stacks a damaged dump lost: the memory that the stack pointer leads to is not in the dump, or
/// reads as zeros, as at the end of a file whose copy stopped halfway. A Linux core holds the stacks there. Such a thread
/// looks like one that runs no managed code and holds nothing, and the runtime's library crashes on frames of zeros.
/// </summary>
internal static class LostStacks
{
    // The innermost frames of a thread lie in less than this, and each has at least a return address.
    private const int PageSize = 0x1000;

    private const ulong MaxStackBytes = 0x4000_0000;

    /// <summary>The operating system's IDs of the managed threads of <paramref name="runtime"/> whose stacks are lost.</summary>
    public static IReadOnlySet<uint> Find(ClrRuntime runtime)
    {
        IDataReader reader = runtime.DataTarget.DataReader;
        byte[] context = new byte[ThreadRegisters.ContextSize];
        return runtime.Threads
            .Where(t => t is { IsAlive: true, OSThreadId: not 0 } && ThreadRegisters.Read(reader, t.OSThreadId, context) is var (stackPointer, registers)
                && IsLost(reader, stackPointer, ThreadRegisters.FramePointer(reader.Architecture, registers)))
            .Select(static t => t.OSThreadId)
            .ToHashSet();
    }

    /// <summary>
    /// Whether the innermost part of a stack is lost. A method can keep a page of zeros of its own there, as one that takes a
    /// buffer from its stack does, and a thread that overflowed its stack points below the memory that it has: the frame that
    /// <paramref name="framePointer"/> leads to then still has its return address.
    /// </summary>
    internal static bool IsLost(IDataReader reader, ulong stackPointer, ulong framePointer)
    {
        Span<byte> innermost = stackalloc byte[PageSize];
        return !innermost[..Math.Max(0, reader.Read(stackPointer, innermost))].ContainsAnyExcept((byte)0)
            && !(framePointer > stackPointer && framePointer - stackPointer < MaxStackBytes
                && reader.ReadPointer(framePointer + (ulong)reader.PointerSize, out ulong returnAddress) && returnAddress != 0);
    }
}
