// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Native;

/// <summary>
/// Evaluates the DWARF expressions that call frame information uses on x64 Linux: the CFA of PLT entries and the
/// saved registers of the signal trampoline, which read the interrupted context the kernel pushed.
/// </summary>
internal static class DwarfExpression
{
    private const int MaxSteps = 1000;
    private const int MaxDepth = 64;
    private const int ReturnAddressRegister = 16;

    /// <summary>The expression's value; null when it reads a register that is not known, memory the dump lacks, or an operation it does not support.</summary>
    /// <param name="expression">The expression's bytes.</param>
    /// <param name="frame">The registers of the frame the expression describes.</param>
    /// <param name="stack">The dump's memory.</param>
    /// <param name="initial">The value pushed before the expression runs: the CFA for a register's rule; null for the CFA's own rule.</param>
    public static ulong? Evaluate(byte[] expression, X64Registers frame, StackMemory stack, ulong? initial)
    {
        var values = new Stack<ulong>();
        if (initial is { } pushed)
        {
            values.Push(pushed);
        }

        var reader = new DwarfReader(expression, 0, dataBase: 0);
        for (int step = 0; reader.Position < expression.Length; step++)
        {
            if (step > MaxSteps || values.Count > MaxDepth || !reader.TryReadByte(out byte operation))
            {
                return null;
            }

            switch (operation)
            {
                case >= 0x30 and <= 0x4F:
                    values.Push((ulong)(operation - 0x30));
                    break;
                case >= 0x70 and <= 0x8F:
                    if (!reader.TryReadSleb(out long offset) || Register(frame, operation - 0x70) is not { } baseValue)
                    {
                        return null;
                    }

                    values.Push(baseValue + (ulong)offset);
                    break;
                case 0x92:
                    if (!reader.TryReadUleb(out ulong number) || !reader.TryReadSleb(out long bregxOffset) || Register(frame, (int)Math.Min(number, int.MaxValue)) is not { } bregx)
                    {
                        return null;
                    }

                    values.Push(bregx + (ulong)bregxOffset);
                    break;
                case 0x03 or 0x0E:
                    if (!reader.TryReadUnsigned(8, out ulong constant8))
                    {
                        return null;
                    }

                    values.Push(constant8);
                    break;
                case 0x08 or 0x09 or 0x0A or 0x0B or 0x0C or 0x0D or 0x0F:
                    int size = operation switch { 0x08 or 0x09 => 1, 0x0A or 0x0B => 2, 0x0C or 0x0D => 4, _ => 8 };
                    if (!reader.TryReadUnsigned(size, out ulong constant))
                    {
                        return null;
                    }

                    bool signed = (operation & 1) == 1;
                    values.Push(!signed ? constant : size switch
                    {
                        1 => (ulong)(long)(sbyte)constant,
                        2 => (ulong)(long)(short)constant,
                        4 => (ulong)(long)(int)constant,
                        _ => constant,
                    });
                    break;
                case 0x10:
                    if (!reader.TryReadUleb(out ulong unsignedConstant))
                    {
                        return null;
                    }

                    values.Push(unsignedConstant);
                    break;
                case 0x11:
                    if (!reader.TryReadSleb(out long signedConstant))
                    {
                        return null;
                    }

                    values.Push((ulong)signedConstant);
                    break;
                case 0x06:
                    if (!values.TryPop(out ulong address) || !stack.TryReadPointer(address, out ulong loaded))
                    {
                        return null;
                    }

                    values.Push(loaded);
                    break;
                case 0x12:
                    if (!values.TryPeek(out ulong top))
                    {
                        return null;
                    }

                    values.Push(top);
                    break;
                case 0x13:
                    if (!values.TryPop(out _))
                    {
                        return null;
                    }

                    break;
                case 0x16:
                    if (!values.TryPop(out ulong first) || !values.TryPop(out ulong second))
                    {
                        return null;
                    }

                    values.Push(first);
                    values.Push(second);
                    break;
                case 0x23:
                    if (!reader.TryReadUleb(out ulong addend) || !values.TryPop(out ulong augend))
                    {
                        return null;
                    }

                    values.Push(augend + addend);
                    break;
                case 0x1A or 0x1C or 0x1E or 0x21 or 0x22 or 0x24 or 0x25 or 0x26 or 0x27 or 0x29 or 0x2A or 0x2B or 0x2C or 0x2D or 0x2E:
                    if (!values.TryPop(out ulong right) || !values.TryPop(out ulong left))
                    {
                        return null;
                    }

                    values.Push(operation switch
                    {
                        0x1A => left & right,
                        0x1C => left - right,
                        0x1E => left * right,
                        0x21 => left | right,
                        0x22 => left + right,
                        0x24 => right >= 64 ? 0 : left << (int)right,
                        0x25 => right >= 64 ? 0 : left >> (int)right,
                        0x26 => (ulong)((long)left >> (int)Math.Min(right, 63)),
                        0x27 => left ^ right,
                        0x29 => left == right ? 1UL : 0,
                        0x2A => (long)left >= (long)right ? 1UL : 0,
                        0x2B => (long)left > (long)right ? 1UL : 0,
                        0x2C => (long)left <= (long)right ? 1UL : 0,
                        0x2D => (long)left < (long)right ? 1UL : 0,
                        _ => left != right ? 1UL : 0,
                    });
                    break;
                case 0x1F:
                    if (!values.TryPop(out ulong negated))
                    {
                        return null;
                    }

                    values.Push((ulong)-(long)negated);
                    break;
                case 0x20:
                    if (!values.TryPop(out ulong inverted))
                    {
                        return null;
                    }

                    values.Push(~inverted);
                    break;
                case 0x2F or 0x28:
                    if (!reader.TryReadUnsigned(2, out ulong raw))
                    {
                        return null;
                    }

                    bool jump = operation == 0x2F || (values.TryPop(out ulong condition) && condition != 0);
                    if (jump)
                    {
                        int target = reader.Position + (short)raw;
                        if (target < 0 || target > expression.Length)
                        {
                            return null;
                        }

                        reader.Position = target;
                    }

                    break;
                case 0x96:
                    break;
                default:
                    return null;
            }
        }

        return values.TryPop(out ulong result) ? result : null;
    }

    private static ulong? Register(X64Registers frame, int dwarfNumber)
    {
        if (dwarfNumber == ReturnAddressRegister)
        {
            return frame.Rip;
        }

        return X64Registers.FromDwarf(dwarfNumber) is var register and >= 0 && frame.TryGet(register, out ulong value) ? value : null;
    }
}
