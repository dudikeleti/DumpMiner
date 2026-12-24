// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Native;

/// <summary>
/// The stack of its own that a Linux signal handler runs on, and where the signal interrupted the thread's own stack. The
/// runtime handles a fault in native code on such a stack, and writes the crash dump from there.
/// </summary>
/// <param name="End">Where the signal handler's stack ends.</param>
/// <param name="InterruptedAt">The stack pointer that the interrupted code had.</param>
internal readonly record struct SignalStack(ulong End, ulong InterruptedAt)
{
    // The kernel's ucontext: uc_flags and uc_link, then uc_stack, a stack_t of the address, the flags and the size of the
    // stack that sigaltstack set. On x64 the registers follow, with rsp after 15 others. On Arm64 a signal mask of 128
    // bytes, padding and the fault's address come first, then x0 to x30 and sp.
    private const int StackAddressOffset = 16;
    private const int StackSizeOffset = 32;
    private const int X64StackPointerOffset = 40 + (15 * 8);
    private const int Arm64StackPointerOffset = 184 + (31 * 8);

    // The kernel aligns the ucontext to 16 bytes on both.
    private const int Alignment = 16;
    private const int ChunkBytes = 4096;
    private const ulong MaxBytes = 1024 * 1024;

    /// <summary>
    /// Finds the signal handler's stack that <paramref name="stackPointer"/> is on: the kernel saved the interrupted
    /// registers further out on it, with the bounds of that stack beside them. A handler that was interrupted itself, on
    /// the same stack, is passed over. Null when the thread runs on no such stack, or the dump lacks the part that says so.
    /// </summary>
    /// <param name="memory">The dump's memory.</param>
    /// <param name="architecture">The dump's processor architecture; only x64 and Arm64 are known.</param>
    /// <param name="stackPointer">The thread's stack pointer, on the signal handler's stack.</param>
    /// <param name="ownStackBase">Where the thread's own stack ends; the code that was interrupted ran below it.</param>
    /// <param name="maxOwnStackBytes">How far below <paramref name="ownStackBase"/> that code can have run.</param>
    public static SignalStack? Find(IMemoryReader memory, Architecture architecture, ulong stackPointer, ulong ownStackBase, ulong maxOwnStackBytes)
    {
        int? stackPointerOffset = architecture switch
        {
            Architecture.X64 => X64StackPointerOffset,
            Architecture.Arm64 => Arm64StackPointerOffset,
            _ => null,
        };
        if (stackPointerOffset is not { } interruptedOffset)
        {
            return null;
        }

        int contextSize = interruptedOffset + sizeof(ulong);
        Span<byte> buffer = stackalloc byte[ChunkBytes + Arm64StackPointerOffset + sizeof(ulong)];
        ulong start = (stackPointer + Alignment - 1) & ~(ulong)(Alignment - 1);
        for (ulong chunk = start; chunk - start < MaxBytes; chunk += ChunkBytes)
        {
            int read = memory.Read(chunk, buffer[..(ChunkBytes + contextSize)]);
            for (int offset = 0; offset < ChunkBytes && offset + contextSize <= read; offset += Alignment)
            {
                ReadOnlySpan<byte> context = buffer[offset..];
                ulong stack = BinaryPrimitives.ReadUInt64LittleEndian(context[StackAddressOffset..]);
                ulong size = BinaryPrimitives.ReadUInt64LittleEndian(context[StackSizeOffset..]);
                ulong interruptedAt = BinaryPrimitives.ReadUInt64LittleEndian(context[interruptedOffset..]);
                if (size <= MaxBytes && stackPointer - stack < size && chunk + (ulong)offset - stack < size && interruptedAt - stack >= size
                    && interruptedAt < ownStackBase && ownStackBase - interruptedAt <= maxOwnStackBytes)
                {
                    return new SignalStack(stack + size, interruptedAt);
                }
            }

            if (read < ChunkBytes)
            {
                return null;
            }
        }

        return null;
    }
}
