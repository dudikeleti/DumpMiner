// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;

namespace DumpMiner.Analysis;

/// <summary>Splits IL code into instructions and writes their operands as IL assembly (ildasm) does.</summary>
internal static class ILDecoder
{
    private const byte TwoBytePrefix = 0xFE;

    private static readonly FrozenDictionary<ushort, OpCode> OpCodesByValue = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(static f => (OpCode)f.GetValue(null)!)
        .ToFrozenDictionary(static o => (ushort)o.Value);

    /// <summary>
    /// Decodes <paramref name="il"/>. A byte that starts no known instruction, or an operand that runs past the end, is
    /// written as an instruction named by its byte in hexadecimal, and decoding goes on after it.
    /// </summary>
    public static IReadOnlyList<ILInstruction> Decode(ReadOnlySpan<byte> il, ILNames names)
    {
        List<ILInstruction> instructions = [];
        int offset = 0;
        while (offset < il.Length)
        {
            int start = offset;
            ushort value = il[offset++];
            if (value == TwoBytePrefix && offset < il.Length)
            {
                value = (ushort)(TwoBytePrefix << 8 | il[offset++]);
            }

            if (!OpCodesByValue.TryGetValue(value, out OpCode opCode) || OperandSize(opCode, il, offset) is not { } size || offset + size > il.Length)
            {
                instructions.Add(new ILInstruction(start, $"0x{il[start]:x2}", Operand: null, Token: null, Convert.ToHexStringLower(il.Slice(start, 1))));
                offset = start + 1;
                continue;
            }

            ReadOnlySpan<byte> operand = il.Slice(offset, size);
            offset += size;
            (string? text, string? token) = Operand(opCode, operand, offset, names);
            instructions.Add(new ILInstruction(start, opCode.Name!, text, token, Convert.ToHexStringLower(il[start..offset])));
        }

        return instructions;
    }

    /// <summary>Label of an IL offset, as IL assembly writes branch targets.</summary>
    public static string Label(int offset) => $"IL_{offset:x4}";

    private static int? OperandSize(OpCode opCode, ReadOnlySpan<byte> il, int offset) => opCode.OperandType switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => offset + 4 <= il.Length && BinaryPrimitives.ReadUInt32LittleEndian(il[offset..]) is var count && count <= (uint)(il.Length - offset - 4) / 4
            ? 4 + (int)count * 4
            : null,
        _ => 4,
    };

    private static (string? Text, string? Token) Operand(OpCode opCode, ReadOnlySpan<byte> operand, int next, ILNames names)
    {
        CultureInfo invariant = CultureInfo.InvariantCulture;
        switch (opCode.OperandType)
        {
            case OperandType.InlineNone:
                return (null, null);
            case OperandType.ShortInlineBrTarget:
                return (Label(next + (sbyte)operand[0]), null);
            case OperandType.InlineBrTarget:
                return (Label(next + BinaryPrimitives.ReadInt32LittleEndian(operand)), null);
            case OperandType.ShortInlineI:
                // ldc.i4.s takes a signed byte; unaligned. takes an unsigned one.
                return ((opCode == OpCodes.Ldc_I4_S ? (int)(sbyte)operand[0] : operand[0]).ToString(invariant), null);
            case OperandType.InlineI:
                return (BinaryPrimitives.ReadInt32LittleEndian(operand).ToString(invariant), null);
            case OperandType.InlineI8:
                return (BinaryPrimitives.ReadInt64LittleEndian(operand).ToString(invariant), null);
            case OperandType.ShortInlineR:
                return (BinaryPrimitives.ReadSingleLittleEndian(operand).ToString("R", invariant), null);
            case OperandType.InlineR:
                return (BinaryPrimitives.ReadDoubleLittleEndian(operand).ToString("R", invariant), null);
            case OperandType.ShortInlineVar:
                return (Variable(opCode, operand[0], names), null);
            case OperandType.InlineVar:
                return (Variable(opCode, BinaryPrimitives.ReadUInt16LittleEndian(operand), names), null);
            case OperandType.InlineSwitch:
                {
                    int count = BinaryPrimitives.ReadInt32LittleEndian(operand);
                    int end = next;
                    var targets = new string[count];
                    for (int i = 0; i < count; i++)
                    {
                        targets[i] = Label(end + BinaryPrimitives.ReadInt32LittleEndian(operand[(4 + i * 4)..]));
                    }

                    return ($"({string.Join(", ", targets)})", null);
                }

            default:
                {
                    int token = BinaryPrimitives.ReadInt32LittleEndian(operand);
                    return (names.Operand(token, opCode.OperandType), ILNames.Token(token));
                }
        }
    }

    // ldarg, ldarga and starg name arguments; ldloc, ldloca and stloc name locals.
    private static string Variable(OpCode opCode, int index, ILNames names) =>
        opCode.Name!.Contains("arg", StringComparison.Ordinal) ? names.Argument(index) : $"V_{index.ToString(CultureInfo.InvariantCulture)}";
}
