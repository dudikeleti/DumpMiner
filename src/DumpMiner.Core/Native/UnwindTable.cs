// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Native;

/// <summary>The unwind information of one module: how to find a frame's caller from the frame's registers.</summary>
internal abstract class UnwindTable
{
    /// <summary>Gets the caller of the frame whose registers are <paramref name="frame"/>, or why it cannot be found.</summary>
    public abstract UnwindStep Unwind(X64Registers frame, StackMemory stack);

    /// <summary>Where the function that holds <paramref name="address"/> starts, as the table records it; null when it records no function there.</summary>
    public abstract ulong? FunctionStart(ulong address);

    /// <summary>Whether the table records a function that starts at an address from <paramref name="first"/> to <paramref name="last"/>.</summary>
    public abstract bool AnyFunctionStartsIn(ulong first, ulong last);
}

/// <summary>The result of unwinding one frame.</summary>
/// <param name="Caller">The caller's registers; null when they could not be found, and <paramref name="Stop"/> says why.</param>
/// <param name="Source">How the caller's registers were found.</param>
/// <param name="Stop">Why the caller could not be found; null when it was, or when the frame is the stack's first.</param>
/// <param name="EndOfStack">Whether the frame is the first on its thread's stack, so it has no caller.</param>
internal readonly record struct UnwindStep(X64Registers? Caller, NativeFrameSource Source, UnwindNote? Stop, bool EndOfStack)
{
    public static UnwindStep Found(X64Registers caller, NativeFrameSource source = NativeFrameSource.UnwindTable) => new(caller, source, null, false);

    public static UnwindStep Failed(UnwindNote stop) => new(null, NativeFrameSource.UnwindTable, stop, false);

    public static UnwindStep Outermost => new(null, NativeFrameSource.UnwindTable, null, true);

    /// <summary>The caller of a frame that keeps nothing on the stack: its return address is on top of the stack.</summary>
    public static UnwindStep ReturnAddress(X64Registers caller, StackMemory stack, NativeFrameSource source)
    {
        ulong rsp = caller.StackPointer;
        if (!stack.TryReadPointer(rsp, out ulong returnAddress))
        {
            return Failed(UnwindNote.StackUnreadable);
        }

        if (returnAddress == 0)
        {
            return Outermost;
        }

        caller.Rip = returnAddress;
        caller.RipIsExact = false;
        caller.Set(X64Registers.Rsp, rsp + 8);
        return Found(caller, source);
    }
}

/// <summary>Reads the stack, and the memory of saved registers, from the dump.</summary>
internal sealed class StackMemory(IDataReader memory)
{
    public bool TryReadPointer(ulong address, out ulong value)
    {
        Span<byte> bytes = stackalloc byte[8];
        bool read = memory.Read(address, bytes) == 8;
        value = read ? BitConverter.ToUInt64(bytes) : 0;
        return read;
    }
}
