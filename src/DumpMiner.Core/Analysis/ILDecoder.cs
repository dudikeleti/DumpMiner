// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Collections.Immutable;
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
    /// Splits <paramref name="il"/> into operations. A byte that starts no known instruction, or an operand that runs past
    /// the end, is an operation of one byte without an operation code, and reading goes on after it.
    /// </summary>
    public static List<ILOperation> Read(ReadOnlySpan<byte> il)
    {
        List<ILOperation> operations = [];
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
                offset = start + 1;
                operations.Add(new ILOperation(start, offset, null, 0, []));
                continue;
            }

            ReadOnlySpan<byte> operand = il.Slice(offset, size);
            offset += size;
            operations.Add(new ILOperation(start, offset, opCode, Number(opCode, operand, offset), Targets(opCode, operand, offset)));
        }

        return operations;
    }

    /// <summary>
    /// Decodes <paramref name="il"/>. What <see cref="Read"/> gives no operation code is written as an instruction named by
    /// its byte in hexadecimal.
    /// </summary>
    public static IReadOnlyList<ILInstruction> Decode(ReadOnlySpan<byte> il, ILNames names)
    {
        List<ILInstruction> instructions = [];
        foreach (ILOperation operation in Read(il))
        {
            string bytes = Convert.ToHexStringLower(il[operation.Offset..operation.End]);
            if (operation.Code is not { } opCode)
            {
                instructions.Add(new ILInstruction(operation.Offset, $"0x{bytes}", Operand: null, Token: null, bytes));
                continue;
            }

            (string? text, string? token) = Operand(opCode, operation, names);
            instructions.Add(new ILInstruction(operation.Offset, opCode.Name!, text, token, bytes));
        }

        return instructions;
    }

    /// <summary>
    /// Finds the next operation that names a field or a method, reading as <see cref="Read"/> does but keeping nothing:
    /// for a search through the code of whole modules.
    /// </summary>
    /// <param name="il">The IL.</param>
    /// <param name="offset">Where to go on; afterwards, where the operation after the one found starts.</param>
    /// <param name="start">Where the operation found starts.</param>
    /// <param name="opCode">Its operation code.</param>
    /// <param name="token">The token of the field or the method.</param>
    public static bool NextMember(ReadOnlySpan<byte> il, ref int offset, out int start, out OpCode opCode, out int token)
    {
        while (NextToken(il, ref offset, out start, out opCode, out token))
        {
            if (opCode.OperandType is not OperandType.InlineTok)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>As <see cref="NextMember"/>, but finds <c>ldtoken</c> too, which names a type, a field or a method, as <c>typeof</c> does.</summary>
    /// <param name="il">The IL.</param>
    /// <param name="offset">Where to go on; afterwards, where the operation after the one found starts.</param>
    /// <param name="start">Where the operation found starts.</param>
    /// <param name="opCode">Its operation code.</param>
    /// <param name="token">What it names.</param>
    public static bool NextToken(ReadOnlySpan<byte> il, ref int offset, out int start, out OpCode opCode, out int token)
    {
        while (offset < il.Length)
        {
            start = offset;
            ushort value = il[offset++];
            if (value == TwoBytePrefix && offset < il.Length)
            {
                value = (ushort)(TwoBytePrefix << 8 | il[offset++]);
            }

            if (!OpCodesByValue.TryGetValue(value, out opCode) || OperandSize(opCode, il, offset) is not { } size || offset + size > il.Length)
            {
                offset = start + 1;
                continue;
            }

            int operand = offset;
            offset += size;
            if (opCode.OperandType is OperandType.InlineField or OperandType.InlineMethod or OperandType.InlineTok)
            {
                token = BinaryPrimitives.ReadInt32LittleEndian(il[operand..]);
                return true;
            }
        }

        (start, opCode, token) = (il.Length, default, 0);
        return false;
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

    // The operand as a number: a constant (a floating-point one by its bits), a token, a variable or a branch's target.
    private static long Number(OpCode opCode, ReadOnlySpan<byte> operand, int next) => opCode.OperandType switch
    {
        OperandType.InlineNone or OperandType.InlineSwitch => 0,
        OperandType.ShortInlineBrTarget => next + (sbyte)operand[0],
        OperandType.InlineBrTarget => next + BinaryPrimitives.ReadInt32LittleEndian(operand),
        // ldc.i4.s takes a signed byte; unaligned. takes an unsigned one.
        OperandType.ShortInlineI => opCode == OpCodes.Ldc_I4_S ? (sbyte)operand[0] : operand[0],
        OperandType.ShortInlineVar => operand[0],
        OperandType.InlineVar => BinaryPrimitives.ReadUInt16LittleEndian(operand),
        OperandType.InlineI8 or OperandType.InlineR => BinaryPrimitives.ReadInt64LittleEndian(operand),
        _ => BinaryPrimitives.ReadInt32LittleEndian(operand),
    };

    private static ImmutableArray<int> Targets(OpCode opCode, ReadOnlySpan<byte> operand, int next)
    {
        switch (opCode.OperandType)
        {
            case OperandType.ShortInlineBrTarget or OperandType.InlineBrTarget:
                return [(int)Number(opCode, operand, next)];
            case OperandType.InlineSwitch:
                var targets = ImmutableArray.CreateBuilder<int>((operand.Length / 4) - 1);
                for (int at = 4; at < operand.Length; at += 4)
                {
                    targets.Add(next + BinaryPrimitives.ReadInt32LittleEndian(operand[at..]));
                }

                return targets.MoveToImmutable();
            default:
                return [];
        }
    }

    private static (string? Text, string? Token) Operand(OpCode opCode, ILOperation operation, ILNames names)
    {
        CultureInfo invariant = CultureInfo.InvariantCulture;
        return opCode.OperandType switch
        {
            OperandType.InlineNone => (null, null),
            OperandType.ShortInlineBrTarget or OperandType.InlineBrTarget => (Label((int)operation.Operand), null),
            OperandType.ShortInlineI or OperandType.InlineI or OperandType.InlineI8 => (operation.Operand.ToString(invariant), null),
            OperandType.ShortInlineR => (BitConverter.Int32BitsToSingle((int)operation.Operand).ToString("R", invariant), null),
            OperandType.InlineR => (BitConverter.Int64BitsToDouble(operation.Operand).ToString("R", invariant), null),
            OperandType.ShortInlineVar or OperandType.InlineVar => (Variable(opCode, (int)operation.Operand, names), null),
            OperandType.InlineSwitch => ($"({string.Join(", ", operation.Targets.Select(Label))})", null),
            _ => (names.Operand((int)operation.Operand, opCode.OperandType), ILNames.Token((int)operation.Operand)),
        };
    }

    // ldarg, ldarga and starg name arguments; ldloc, ldloca and stloc name locals.
    private static string Variable(OpCode opCode, int index, ILNames names) =>
        opCode.Name!.Contains("arg", StringComparison.Ordinal) ? names.Argument(index) : $"V_{index.ToString(CultureInfo.InvariantCulture)}";
}

/// <summary>One operation of a method's IL.</summary>
/// <param name="Offset">Where it starts.</param>
/// <param name="End">Where the next one starts.</param>
/// <param name="Code">Its operation code; null for a byte that starts no known instruction.</param>
/// <param name="Operand">
/// The operand as a number: a constant (a floating-point one by its bits), a metadata token, the number of a variable, or
/// the offset a branch goes to; 0 for an operation without one.
/// </param>
/// <param name="Targets">The offsets a branch or a switch may go to, besides the next operation.</param>
internal sealed record ILOperation(int Offset, int End, OpCode? Code, long Operand, ImmutableArray<int> Targets);
