// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Iced.Intel;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Native;

/// <summary>
/// The integer registers of one x64 frame that unwinding knows. Registers are numbered as the Windows unwind codes and
/// the CONTEXT record number them: rax, rcx, rdx, rbx, rsp, rbp, rsi, rdi, r8 to r15.
/// </summary>
internal sealed class X64Registers
{
    public const int Rsp = 4;
    public const int Rbp = 5;
    public const int Rdi = 7;
    public const int Count = 16;

    // DWARF numbers the x64 registers rax, rdx, rcx, rbx, rsi, rdi, rbp, rsp, r8 to r15.
    private static readonly int[] FromDwarfNumber = [0, 2, 1, 3, 6, 7, 5, 4, 8, 9, 10, 11, 12, 13, 14, 15];

    private readonly ulong[] _values = new ulong[Count];
    private int _known;

    /// <summary>Gets or sets the instruction pointer: in a caller's frame, where the call returns to.</summary>
    public ulong Rip { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether <see cref="Rip"/> is where the frame was stopped, as in the innermost frame
    /// or one a signal or an exception interrupted, rather than the return address of a call.
    /// </summary>
    public bool RipIsExact { get; set; }

    /// <summary>Gets the stack pointer.</summary>
    public ulong StackPointer => _values[Rsp];

    /// <summary>The registers of a context record ClrMD reads, every one known.</summary>
    public static X64Registers From(in AMD64Context context)
    {
        var registers = new X64Registers { Rip = context.Rip, RipIsExact = true };
        ReadOnlySpan<ulong> values =
        [
            context.Rax, context.Rcx, context.Rdx, context.Rbx, context.Rsp, context.Rbp, context.Rsi, context.Rdi,
            context.R8, context.R9, context.R10, context.R11, context.R12, context.R13, context.R14, context.R15,
        ];
        for (int i = 0; i < Count; i++)
        {
            registers.Set(i, values[i]);
        }

        return registers;
    }

    /// <summary>The Windows number of the register DWARF numbers <paramref name="dwarfNumber"/>; -1 for others.</summary>
    public static int FromDwarf(int dwarfNumber) => dwarfNumber is >= 0 and < Count ? FromDwarfNumber[dwarfNumber] : -1;

    public bool IsKnown(int register) => (_known & (1 << register)) != 0;

    public bool TryGet(int register, out ulong value)
    {
        value = _values[register];
        return IsKnown(register);
    }

    /// <summary>The value of a general-purpose register, or of the part of one that <paramref name="register"/> names; null when not known, and for any other register.</summary>
    public ulong? ValueOf(Register register) =>
        register.IsGPR() && register.GetFullRegister() - Register.RAX is >= 0 and < Count and var number && TryGet(number, out ulong value)
            ? register.GetSize() switch
            {
                1 when register is >= Register.AH and <= Register.BH => (value >> 8) & 0xff,
                1 => value & 0xff,
                2 => value & 0xffff,
                4 => value & 0xffffffff,
                _ => value,
            }
            : null;

    /// <summary>The value of a register that is a part of a memory operand's address, as Iced asks for it.</summary>
    public bool TryGetOperand(Register register, int elementIndex, int elementSize, out ulong value)
    {
        // The base of every segment but fs and gs is 0 in 64-bit code.
        ulong? known = register is Register.ES or Register.CS or Register.SS or Register.DS ? 0 : ValueOf(register);
        value = known ?? 0;
        return known is not null;
    }

    public void Set(int register, ulong value)
    {
        _values[register] = value;
        _known |= 1 << register;
    }

    public void Forget(int register) => _known &= ~(1 << register);

    /// <summary>A copy that a caller's frame starts from: the same registers, which unwinding then changes.</summary>
    public X64Registers Clone()
    {
        var copy = new X64Registers { Rip = Rip, RipIsExact = RipIsExact, _known = _known };
        _values.CopyTo(copy._values, 0);
        return copy;
    }

    /// <summary>Writes the registers into a context record, for the runtime's library to walk from, with <paramref name="unknown"/> in those not known.</summary>
    public void CopyTo(ref AMD64Context context, ulong unknown = 0)
    {
        context.Rip = Rip;
        context.Rax = Known(0);
        context.Rcx = Known(1);
        context.Rdx = Known(2);
        context.Rbx = Known(3);
        context.Rsp = Known(4);
        context.Rbp = Known(5);
        context.Rsi = Known(6);
        context.Rdi = Known(7);
        context.R8 = Known(8);
        context.R9 = Known(9);
        context.R10 = Known(10);
        context.R11 = Known(11);
        context.R12 = Known(12);
        context.R13 = Known(13);
        context.R14 = Known(14);
        context.R15 = Known(15);

        ulong Known(int register) => IsKnown(register) ? _values[register] : unknown;
    }
}
