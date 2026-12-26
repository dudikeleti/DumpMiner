// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DumpMiner.Native;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>
/// Reads a thread's registers from the context the dump saved for it, also through the reader of a runtime whose library
/// gets others to walk the stack from (see <see cref="WalkContextReader"/>).
/// </summary>
internal static class ThreadRegisters
{
    /// <summary>Bytes a context buffer needs for any architecture <see cref="Read"/> supports.</summary>
    public static int ContextSize { get; } = Math.Max(Unsafe.SizeOf<AMD64Context>(), Math.Max(Unsafe.SizeOf<Arm64Context>(), Unsafe.SizeOf<X86Context>()));

    /// <summary>
    /// The stack pointer and integer registers of a thread; null when the dump holds no context for the thread, or
    /// for an architecture other than x64, Arm64 and x86.
    /// </summary>
    /// <param name="reader">The dump's reader.</param>
    /// <param name="osThreadId">The operating system's thread ID.</param>
    /// <param name="context">A buffer of at least <see cref="ContextSize"/> bytes.</param>
    public static (ulong StackPointer, ulong[] Registers)? Read(IDataReader reader, uint osThreadId, Span<byte> context)
    {
        reader = Saved(reader);
        switch (reader.Architecture)
        {
            case Architecture.X64 when GetContext<AMD64Context>(reader, osThreadId, AMD64Context.Context | AMD64Context.ContextControl | AMD64Context.ContextInteger, context):
                AMD64Context x64 = MemoryMarshal.Read<AMD64Context>(context);
                return (x64.Rsp, [x64.Rax, x64.Rbx, x64.Rcx, x64.Rdx, x64.Rsi, x64.Rdi, x64.Rbp, x64.R8, x64.R9, x64.R10, x64.R11, x64.R12, x64.R13, x64.R14, x64.R15]);
            case Architecture.Arm64 when GetContext<Arm64Context>(reader, osThreadId, Arm64Context.Context | Arm64Context.ContextControl | Arm64Context.ContextInteger, context):
                Arm64Context arm64 = MemoryMarshal.Read<Arm64Context>(context);
                return (arm64.Sp,
                [
                    arm64.X0, arm64.X1, arm64.X2, arm64.X3, arm64.X4, arm64.X5, arm64.X6, arm64.X7, arm64.X8, arm64.X9, arm64.X10,
                    arm64.X11, arm64.X12, arm64.X13, arm64.X14, arm64.X15, arm64.X16, arm64.X17, arm64.X18, arm64.X19, arm64.X20,
                    arm64.X21, arm64.X22, arm64.X23, arm64.X24, arm64.X25, arm64.X26, arm64.X27, arm64.X28, arm64.Fp, arm64.Lr,
                ]);
            case Architecture.X86 when GetContext<X86Context>(reader, osThreadId, X86Context.Context | X86Context.ContextControl | X86Context.ContextInteger, context):
                X86Context x86 = MemoryMarshal.Read<X86Context>(context);
                return (x86.Esp, [x86.Eax, x86.Ebx, x86.Ecx, x86.Edx, x86.Esi, x86.Edi, x86.Ebp]);
            default:
                return null;
        }
    }

    /// <summary>
    /// Which of the registers that <see cref="Read"/> gave leads to the frame of the method the thread runs, in code that keeps
    /// one: its return address is right above.
    /// </summary>
    public static ulong FramePointer(Architecture architecture, ulong[] registers) => registers[architecture == Architecture.Arm64 ? 29 : 6];

    /// <summary>
    /// The instruction and stack pointers of a thread: where it runs; null when the dump holds no context for the thread,
    /// or for an architecture other than x64, Arm64 and x86.
    /// </summary>
    /// <param name="reader">The dump's reader.</param>
    /// <param name="osThreadId">The operating system's thread ID.</param>
    /// <param name="context">A buffer of at least <see cref="ContextSize"/> bytes.</param>
    public static (ulong InstructionPointer, ulong StackPointer)? Pointers(IDataReader reader, uint osThreadId, Span<byte> context) =>
        WalkStart(Saved(reader), osThreadId, context);

    /// <summary>
    /// The instruction and stack pointers from which the runtime's library walks a thread's stack through
    /// <paramref name="reader"/>: where the thread runs, or the managed code that called the native code it runs (see
    /// <see cref="ManagedCallers"/>). Null when the dump holds no context for the thread, or for an architecture other than
    /// x64, Arm64 and x86.
    /// </summary>
    /// <param name="reader">The runtime's reader.</param>
    /// <param name="osThreadId">The operating system's thread ID.</param>
    /// <param name="context">A buffer of at least <see cref="ContextSize"/> bytes.</param>
    public static (ulong InstructionPointer, ulong StackPointer)? WalkStart(IDataReader reader, uint osThreadId, Span<byte> context) => reader.Architecture switch
    {
        Architecture.X64 when GetContext<AMD64Context>(reader, osThreadId, AMD64Context.Context | AMD64Context.ContextControl, context) =>
            (MemoryMarshal.Read<AMD64Context>(context).Rip, MemoryMarshal.Read<AMD64Context>(context).Rsp),
        Architecture.Arm64 when GetContext<Arm64Context>(reader, osThreadId, Arm64Context.Context | Arm64Context.ContextControl, context) =>
            (MemoryMarshal.Read<Arm64Context>(context).Pc, MemoryMarshal.Read<Arm64Context>(context).Sp),
        Architecture.X86 when GetContext<X86Context>(reader, osThreadId, X86Context.Context | X86Context.ContextControl, context) =>
            (MemoryMarshal.Read<X86Context>(context).Eip, MemoryMarshal.Read<X86Context>(context).Esp),
        _ => null,
    };

    /// <summary>The registers of a thread on x64 as the dump saved them; null when it holds none.</summary>
    public static X64Registers? OfX64(IDataReader reader, uint osThreadId)
    {
        byte[] context = new byte[Unsafe.SizeOf<AMD64Context>()];
        return GetContext<AMD64Context>(Saved(reader), osThreadId, AMD64Context.Context | AMD64Context.ContextControl | AMD64Context.ContextInteger, context)
            ? X64Registers.From(MemoryMarshal.Read<AMD64Context>(context))
            : null;
    }

    private static IDataReader Saved(IDataReader reader) => reader is WalkContextReader walk ? walk.Dump : reader;

    private static bool GetContext<T>(IDataReader reader, uint osThreadId, uint flags, Span<byte> context)
        where T : unmanaged => reader.GetThreadContext(osThreadId, flags, context[..Unsafe.SizeOf<T>()]);
}
