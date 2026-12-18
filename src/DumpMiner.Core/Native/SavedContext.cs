// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Native;

/// <summary>Where the operating system saved the registers of code it interrupted. New values may be added.</summary>
internal enum SavedContextKind
{
    /// <summary>
    /// Windows' exception dispatch: <c>KiUserExceptionDispatcher</c> runs on the interrupted thread's stack with the
    /// <c>CONTEXT</c> of the faulting code at its stack pointer and the <c>EXCEPTION_RECORD</c> after it.
    /// </summary>
    ExceptionDispatch,

    /// <summary>
    /// A Linux signal frame: the kernel's <c>ucontext</c> at the stack pointer of the signal handler's return trampoline,
    /// and the signal's <c>siginfo_t</c> after it.
    /// </summary>
    SignalFrame,
}

/// <summary>
/// What the operating system saved on a thread's stack when it interrupted the thread for a hardware exception or a
/// signal: every register of the interrupted code, and the record of why it interrupted it. A crash dump that records no
/// exception, as those the .NET runtime writes on Windows do not, still holds it there, as long as the handler that wrote
/// the dump ran on that thread.
/// </summary>
/// <param name="Kind">Where it was saved.</param>
/// <param name="Address">The address of the saved registers: the <c>CONTEXT</c> or the <c>ucontext</c>.</param>
/// <param name="Registers">The interrupted code's registers, every one known.</param>
/// <param name="Flags">The interrupted code's flags register.</param>
/// <param name="Record">The exception record or the signal's information, of the thread the context was read on; null when it did not check out.</param>
internal sealed record SavedContext(SavedContextKind Kind, ulong Address, X64Registers Registers, ulong Flags, CrashRecord? Record)
{
    // CONTEXT on x64: ContextFlags at 0x30, EFlags at 0x44, the integer registers from Rax at 0x78 in X64Registers'
    // order, then Rip at 0xf8. KiUserExceptionDispatcher passes RtlDispatchException the CONTEXT at its stack pointer
    // and the EXCEPTION_RECORD 0x4f0 bytes above it: after the CONTEXT's 0x4d0 bytes, and room for its extension.
    /// <summary>The size of an x64 <c>CONTEXT</c>.</summary>
    internal const int ContextSize = 0x4d0;
    private const int ContextFlagsOffset = 0x30;
    private const int EFlagsOffset = 0x44;
    private const int RaxOffset = 0x78;
    private const int RipOffset = 0xf8;
    private const uint ContextAmd64 = 0x100000;
    private const int ExceptionRecordOffset = 0x4f0;

    // The kernel's ucontext on x86-64 Linux: uc_flags, uc_link, uc_stack, then uc_mcontext, a struct sigcontext of r8 to
    // r15, rdi, rsi, rbp, rbx, rdx, rax, rcx, rsp, rip, eflags, the segment registers, err, trapno, oldmask and cr2,
    // then uc_sigmask; the rt_sigframe holds the siginfo_t right after it.
    private const int MContextOffset = 40;
    private const int SigContextRegisters = 17;
    private const int ErrOffset = MContextOffset + (19 * 8);
    private const int TrapNumberOffset = MContextOffset + (20 * 8);
    private const int UContextSize = 304;

    // sigcontext's order of r8..r15, rdi, rsi, rbp, rbx, rdx, rax, rcx, rsp as X64Registers numbers them.
    private static readonly int[] FromSigContext = [8, 9, 10, 11, 12, 13, 14, 15, 7, 6, 5, 3, 2, 0, 1, 4];

    // The x86 page fault exception, and the bits of its error code that say a write or an instruction fetch faulted.
    private const ulong PageFault = 14;
    private const ulong WriteBit = 0x2;
    private const ulong FetchBit = 0x10;

    /// <summary>For a Linux signal frame, the processor's exception number: 14 for a page fault, 13 for a general protection fault, 0 for a divide error; null otherwise.</summary>
    public ulong? TrapNumber { get; init; }

    /// <summary>For a Linux signal frame, the error code the processor gave the exception, which for a page fault says how the memory was accessed; null otherwise.</summary>
    public ulong? ErrorCode { get; init; }

    /// <summary>
    /// The registers the operating system saved for the frame <paramref name="interrupted"/>, which it interrupted, read
    /// where the frame unwinding went through to find it keeps them. Null when the frame was not interrupted, the
    /// platform's layout is not known, or what is there does not match the frame: its instruction and stack pointers
    /// must be those unwinding found.
    /// </summary>
    public static SavedContext? Read(IDataReader memory, NativeEntry interrupted, uint osThreadId)
    {
        if (interrupted is not { Source: NativeFrameSource.InterruptedContext, InterruptedFrom: { } at } || memory is not { PointerSize: 8, Architecture: Architecture.X64 })
        {
            return null;
        }

        OSPlatform os = memory.TargetPlatform;
        return os == OSPlatform.Windows ? ReadWindows(memory, at, interrupted, osThreadId)
            : os == OSPlatform.Linux ? ReadLinux(memory, at, interrupted, osThreadId)
            : null;
    }

    private static SavedContext? ReadWindows(IDataReader memory, ulong at, NativeEntry interrupted, uint osThreadId)
    {
        byte[] context = new byte[ContextSize];
        if (memory.Read(at, context) != context.Length || FromContext(context) is not { } registers || !Matches(registers, interrupted))
        {
            return null;
        }

        // The record must be the one of this context: Windows sets its address to the instruction the context stopped at.
        byte[] exception = new byte[CrashRecord.ExceptionRecordSize];
        CrashRecord? record = memory.Read(at + ExceptionRecordOffset, exception) == exception.Length
            && CrashRecord.FromExceptionRecord(osThreadId, exception) is { InstructionAddress: { } address } read && address == registers.Rip
            && BinaryPrimitives.ReadUInt32LittleEndian(exception.AsSpan(24)) <= 15
                ? read
                : null;
        return new SavedContext(SavedContextKind.ExceptionDispatch, at, registers, BinaryPrimitives.ReadUInt32LittleEndian(context.AsSpan(EFlagsOffset)), record);
    }

    /// <summary>The registers of an x64 <c>CONTEXT</c>; null when its flags do not say it is one.</summary>
    internal static X64Registers? FromContext(ReadOnlySpan<byte> context)
    {
        if (context.Length < ContextSize || (BinaryPrimitives.ReadUInt32LittleEndian(context[ContextFlagsOffset..]) & ContextAmd64) == 0)
        {
            return null;
        }

        var registers = new X64Registers { Rip = BinaryPrimitives.ReadUInt64LittleEndian(context[RipOffset..]), RipIsExact = true };
        for (int i = 0; i < X64Registers.Count; i++)
        {
            registers.Set(i, BinaryPrimitives.ReadUInt64LittleEndian(context[(RaxOffset + (i * 8))..]));
        }

        return registers;
    }

    private static SavedContext? ReadLinux(IDataReader memory, ulong at, NativeEntry interrupted, uint osThreadId)
    {
        byte[] frame = new byte[UContextSize + CrashRecord.SignalInfoSize];
        if (memory.Read(at, frame) != frame.Length)
        {
            return null;
        }

        ReadOnlySpan<byte> mcontext = frame.AsSpan(MContextOffset);
        var registers = new X64Registers { Rip = BinaryPrimitives.ReadUInt64LittleEndian(mcontext[(16 * 8)..]), RipIsExact = true };
        for (int i = 0; i < FromSigContext.Length; i++)
        {
            registers.Set(FromSigContext[i], BinaryPrimitives.ReadUInt64LittleEndian(mcontext[(i * 8)..]));
        }

        if (!Matches(registers, interrupted))
        {
            return null;
        }

        ulong trap = BinaryPrimitives.ReadUInt64LittleEndian(frame.AsSpan(TrapNumberOffset));
        ulong error = BinaryPrimitives.ReadUInt64LittleEndian(frame.AsSpan(ErrOffset));
        ReadOnlySpan<byte> info = frame.AsSpan(UContextSize);
        int signal = BinaryPrimitives.ReadInt32LittleEndian(info);
        CrashRecord? record = signal is > 0 and <= 64
            ? CrashRecord.WithSignalInfo(new CrashRecord(CrashRecordKind.Signal, osThreadId, (uint)signal), info)
            : null;

        // A page fault's error code says how the memory was accessed, which the signal's information does not.
        if (record is { FaultAddress: not null } && trap == PageFault)
        {
            record = record with { Access = (error & FetchBit) != 0 ? FaultAccess.Execute : (error & WriteBit) != 0 ? FaultAccess.Write : FaultAccess.Read };
        }

        return new SavedContext(SavedContextKind.SignalFrame, at, registers, BinaryPrimitives.ReadUInt64LittleEndian(mcontext[(SigContextRegisters * 8)..]), record)
        {
            TrapNumber = trap,
            ErrorCode = error,
        };
    }

    private static bool Matches(X64Registers registers, NativeEntry interrupted) =>
        registers.Rip == interrupted.InstructionPointer && registers.StackPointer == interrupted.StackPointer;
}
