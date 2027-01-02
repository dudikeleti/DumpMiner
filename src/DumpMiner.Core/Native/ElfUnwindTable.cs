// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Collections.Concurrent;
using DumpMiner.Analysis;

namespace DumpMiner.Native;

/// <summary>
/// The DWARF call frame information of an ELF module (<c>.eh_frame</c>, found through the sorted table of
/// <c>.eh_frame_hdr</c>), as GCC and Clang write it for x64 and as debuggers and C++ exceptions unwind with it.
/// </summary>
/// <remarks>
/// The runtime's dump writer (createdump) copies both sections of every ELF module into the dump, so unwinding needs
/// no file. Formats: DWARF 5 section 6.4 and the Linux Standard Base's <c>.eh_frame</c> and <c>.eh_frame_hdr</c>.
/// </remarks>
internal sealed class ElfUnwindTable : UnwindTable
{
    private const int MaxRecordBytes = 1 << 20;
    private const int MaxTableEntries = 1 << 22;
    private const int ReturnAddressColumn = 16;

    private readonly NativeModule _module;
    private readonly ulong[] _starts;
    private readonly ulong[] _entries;
    private readonly ConcurrentDictionary<ulong, Cie?> _cies = new();

    private ElfUnwindTable(NativeModule module, ulong[] starts, ulong[] entries)
    {
        _module = module;
        _starts = starts;
        _entries = entries;
    }

    public static ElfUnwindTable? TryRead(NativeModule module)
    {
        if (ElfHeaders.TryRead(module) is not { EhFrameHeader: { } header })
        {
            return null;
        }

        Span<byte> fixedPart = stackalloc byte[4];
        if (!module.TryRead(header, fixedPart) || fixedPart[0] != 1)
        {
            return null;
        }

        byte frameEncoding = fixedPart[1], countEncoding = fixedPart[2], tableEncoding = fixedPart[3];
        if (tableEncoding == DwarfReader.Omit || countEncoding == DwarfReader.Omit)
        {
            return null;
        }

        byte[] start = new byte[32];
        if (!module.TryRead(header + 4, start))
        {
            return null;
        }

        var reader = new DwarfReader(start, header + 4, dataBase: header);
        if (!reader.TryReadEncoded(frameEncoding, out _) || !reader.TryReadEncoded(countEncoding, out ulong count) || count > MaxTableEntries)
        {
            return null;
        }

        int entrySize = DwarfReader.EncodedSize(tableEncoding) * 2;
        ulong tableAddress = header + 4 + (ulong)reader.Position;
        if (entrySize == 0)
        {
            return null;
        }

        byte[] table = new byte[(int)count * entrySize];
        if (!module.TryRead(tableAddress, table))
        {
            return null;
        }

        var starts = new ulong[count];
        var entries = new ulong[count];
        var entryReader = new DwarfReader(table, tableAddress, dataBase: header);
        for (int i = 0; i < (int)count; i++)
        {
            if (!entryReader.TryReadEncoded(tableEncoding, out starts[i]) || !entryReader.TryReadEncoded(tableEncoding, out entries[i]))
            {
                return null;
            }
        }

        return new ElfUnwindTable(module, starts, entries);
    }

    public override ulong? FunctionStart(ulong address) => FindFde(address) is { } fde ? fde.Start : null;

    public override bool AnyFunctionStartsIn(ulong first, ulong last)
    {
        int index = Array.BinarySearch(_starts, first);
        if (index < 0)
        {
            index = ~index;
        }

        return last >= first && index < _starts.Length && _starts[index] <= last;
    }

    public override UnwindStep Unwind(X64Registers frame, StackMemory stack)
    {
        ulong lookup = frame.RipIsExact ? frame.Rip : frame.Rip - 1;
        if (FindFde(lookup) is not { } fde)
        {
            // Linkers write no call frame information for the procedure linkage table, the entries a call to a function
            // of another module goes through. A thread stopped at an entry's jump has pushed nothing yet: its return
            // address is on top of the stack, as debuggers also unwind it.
            return frame.RipIsExact && JumpsThroughPointer(frame.Rip)
                ? UnwindStep.ReturnAddress(frame.Clone(), stack, NativeFrameSource.LeafFunction)
                : UnwindStep.Failed(UnwindNote.NoUnwindInfo);
        }

        if (Execute(fde, lookup) is not { } row)
        {
            return UnwindStep.Failed(UnwindNote.UnwindInfoUnreadable);
        }

        return Apply(row, fde.Cie, frame, stack);
    }

    // Whether the instruction at the address jumps through a pointer next to the code, as an entry of the procedure
    // linkage table starts: jmp *disp32(%rip), with a bnd prefix, or after endbr64 as in .plt.sec. Code that jumps away
    // like that has already given back what it took of the stack.
    private bool JumpsThroughPointer(ulong address)
    {
        Span<byte> code = stackalloc byte[7];
        if (!_module.TryRead(address, code))
        {
            return false;
        }

        ReadOnlySpan<byte> jump = code.StartsWith((ReadOnlySpan<byte>)[0xF3, 0x0F, 0x1E, 0xFA]) ? code[4..] : code;
        if (jump[0] == 0xF2)
        {
            jump = jump[1..];
        }

        return jump[0] == 0xFF && jump[1] == 0x25;
    }

    private static UnwindStep Apply(Row row, Cie cie, X64Registers frame, StackMemory stack)
    {
        ulong cfa;
        if (row.CfaExpression is { } cfaExpression)
        {
            if (DwarfExpression.Evaluate(cfaExpression, frame, stack, initial: null) is not { } value)
            {
                return UnwindStep.Failed(UnwindNote.StackUnreadable);
            }

            cfa = value;
        }
        else if (X64Registers.FromDwarf(row.CfaRegister) is var cfaRegister and >= 0 && frame.TryGet(cfaRegister, out ulong baseValue))
        {
            cfa = baseValue + (ulong)row.CfaOffset;
        }
        else
        {
            return UnwindStep.Failed(UnwindNote.UnwindInfoUnreadable);
        }

        X64Registers caller = frame.Clone();
        // Calls do not keep the registers a callee may change, so the caller's are not known.
        foreach (int volatileRegister in (ReadOnlySpan<int>)[0, 1, 2, 6, 7, 8, 9, 10, 11])
        {
            caller.Forget(volatileRegister);
        }

        caller.Set(X64Registers.Rsp, cfa);
        ulong? returnAddress = null;
        for (int column = 0; column <= ReturnAddressColumn; column++)
        {
            Rule rule = row.Rules[column];
            ulong value;
            switch (rule.Kind)
            {
                case RuleKind.SameValue:
                    continue;
                case RuleKind.Undefined:
                    if (column == cie.ReturnAddressRegister)
                    {
                        return UnwindStep.Outermost;
                    }

                    if (X64Registers.FromDwarf(column) is var forgotten and >= 0)
                    {
                        caller.Forget(forgotten);
                    }

                    continue;
                case RuleKind.Offset:
                    if (!stack.TryReadPointer(cfa + (ulong)rule.Offset, out value))
                    {
                        return UnwindStep.Failed(UnwindNote.StackUnreadable);
                    }

                    break;
                case RuleKind.ValueOffset:
                    value = cfa + (ulong)rule.Offset;
                    break;
                case RuleKind.Register:
                    if (rule.Register == ReturnAddressColumn)
                    {
                        value = frame.Rip;
                    }
                    else if (X64Registers.FromDwarf(rule.Register) is var source and >= 0 && frame.TryGet(source, out value))
                    {
                    }
                    else
                    {
                        return UnwindStep.Failed(UnwindNote.UnwindInfoUnreadable);
                    }

                    break;
                case RuleKind.Expression:
                    if (DwarfExpression.Evaluate(rule.Expression!, frame, stack, initial: cfa) is not { } location || !stack.TryReadPointer(location, out value))
                    {
                        return UnwindStep.Failed(UnwindNote.StackUnreadable);
                    }

                    break;
                case RuleKind.ValueExpression:
                    if (DwarfExpression.Evaluate(rule.Expression!, frame, stack, initial: cfa) is not { } computed)
                    {
                        return UnwindStep.Failed(UnwindNote.StackUnreadable);
                    }

                    value = computed;
                    break;
                default:
                    continue;
            }

            if (column == cie.ReturnAddressRegister)
            {
                returnAddress = value;
            }
            else if (X64Registers.FromDwarf(column) is var target and >= 0)
            {
                caller.Set(target, value);
            }
        }

        if (returnAddress is not { } rip)
        {
            return UnwindStep.Failed(UnwindNote.UnwindInfoUnreadable);
        }

        // No call returns to address 0, but a signal stops a thread there that called a function through a null pointer.
        if (rip == 0 && !cie.IsSignalFrame)
        {
            return UnwindStep.Outermost;
        }

        caller.Rip = rip;
        // A signal handler's trampoline returns to where the signal stopped the thread, not after a call.
        caller.RipIsExact = cie.IsSignalFrame;
        return UnwindStep.Found(caller, cie.IsSignalFrame ? NativeFrameSource.InterruptedContext : NativeFrameSource.UnwindTable);
    }

    private Fde? FindFde(ulong address)
    {
        int index = Array.BinarySearch(_starts, address);
        if (index < 0)
        {
            index = ~index - 1;
        }

        if (index < 0 || ParseFde(_entries[index]) is not { } fde)
        {
            return null;
        }

        return address >= fde.Start && address - fde.Start < fde.Length ? fde : null;
    }

    private Fde? ParseFde(ulong address)
    {
        if (Record(address) is not { } record || record.Bytes.Length < 4)
        {
            return null;
        }

        uint cieOffset = BinaryPrimitives.ReadUInt32LittleEndian(record.Bytes);
        if (cieOffset == 0 || _cies.GetOrAdd(record.ContentAddress - cieOffset, ParseCie) is not { } cie)
        {
            return null;
        }

        var reader = new DwarfReader(record.Bytes, record.ContentAddress, dataBase: 0) { Position = 4 };
        if (!reader.TryReadEncoded(cie.FdeEncoding, out ulong start) || !reader.TryReadEncoded((byte)(cie.FdeEncoding & 0x0F), out ulong length))
        {
            return null;
        }

        if (cie.HasAugmentationData)
        {
            if (!reader.TryReadUleb(out ulong augmentation) || !reader.Skip(augmentation))
            {
                return null;
            }
        }

        return new Fde(cie, start, length, record.Bytes[reader.Position..]);
    }

    private Cie? ParseCie(ulong address)
    {
        if (Record(address) is not { } record || record.Bytes.Length < 5 || BinaryPrimitives.ReadUInt32LittleEndian(record.Bytes) != 0)
        {
            return null;
        }

        var reader = new DwarfReader(record.Bytes, record.ContentAddress, dataBase: 0) { Position = 4 };
        if (!reader.TryReadByte(out byte version) || version is not (1 or 3 or 4) || !reader.TryReadString(out string augmentation)
            || augmentation.Contains("eh", StringComparison.Ordinal))
        {
            return null;
        }

        if (version == 4 && (!reader.TryReadByte(out _) || !reader.TryReadByte(out _)))
        {
            return null;
        }

        if (!reader.TryReadUleb(out ulong codeAlignment) || !reader.TryReadSleb(out long dataAlignment))
        {
            return null;
        }

        ulong returnAddress;
        if (version == 1)
        {
            if (!reader.TryReadByte(out byte register))
            {
                return null;
            }

            returnAddress = register;
        }
        else if (!reader.TryReadUleb(out returnAddress))
        {
            return null;
        }

        byte fdeEncoding = DwarfReader.AbsolutePointer;
        bool signal = false;
        bool hasData = augmentation.StartsWith('z');
        if (hasData)
        {
            if (!reader.TryReadUleb(out ulong length))
            {
                return null;
            }

            int end = reader.Position + (int)Math.Min(length, int.MaxValue);
            foreach (char letter in augmentation.AsSpan(1))
            {
                switch (letter)
                {
                    case 'R' when reader.TryReadByte(out byte encoding):
                        fdeEncoding = encoding;
                        break;
                    case 'L' when reader.TryReadByte(out _):
                        break;
                    case 'P' when reader.TryReadByte(out byte encoding) && reader.TryReadEncoded((byte)(encoding & 0x7F), out _):
                        break;
                    case 'S':
                        signal = true;
                        break;
                    case 'B' or 'G':
                        break;
                    default:
                        return null;
                }
            }

            reader.Position = end;
        }

        if (reader.Position > record.Bytes.Length || returnAddress > ReturnAddressColumn)
        {
            return null;
        }

        return new Cie(codeAlignment, dataAlignment, (int)returnAddress, fdeEncoding, signal, hasData, record.Bytes[reader.Position..]);
    }

    private (byte[] Bytes, ulong ContentAddress)? Record(ulong address)
    {
        if (!_module.TryReadUInt32(address, out uint length) || length is 0 or 0xFFFFFFFF or > MaxRecordBytes)
        {
            return null;
        }

        byte[] bytes = new byte[length];
        return _module.TryRead(address + 4, bytes) ? (bytes, address + 4) : null;
    }

    // The unwind rules at an address: run the CIE's instructions, then the FDE's up to the address.
    private static Row? Execute(Fde fde, ulong address)
    {
        var initial = new Row();
        if (!Run(fde.Cie.Instructions, fde.Cie, initial, initialRow: null, fde.Start, ulong.MaxValue))
        {
            return null;
        }

        Row row = initial.Clone();
        return Run(fde.Instructions, fde.Cie, row, initial, fde.Start, address) ? row : null;
    }

    private static bool Run(byte[] program, Cie cie, Row row, Row? initialRow, ulong location, ulong target)
    {
        var reader = new DwarfReader(program, 0, dataBase: 0);
        Stack<Row> remembered = [];
        while (reader.Position < program.Length)
        {
            if (!reader.TryReadByte(out byte instruction))
            {
                return false;
            }

            int high = instruction >> 6, low = instruction & 0x3F;
            ulong operand1 = 0, operand2 = 0;
            long signed = 0;
            switch (high)
            {
                case 1:
                    location += (ulong)low * cie.CodeAlignment;
                    if (location > target)
                    {
                        return true;
                    }

                    continue;
                case 2:
                    if (!reader.TryReadUleb(out operand1) || !SetRule(row, (ulong)low, RuleKind.Offset, (long)operand1 * cie.DataAlignment))
                    {
                        return false;
                    }

                    continue;
                case 3:
                    if (!Restore(row, initialRow, low))
                    {
                        return false;
                    }

                    continue;
            }

            switch (instruction)
            {
                case 0x00:
                    break;
                case 0x01:
                    if (!reader.TryReadEncoded(cie.FdeEncoding, out location))
                    {
                        return false;
                    }

                    if (location > target)
                    {
                        return true;
                    }

                    break;
                case 0x02 or 0x03 or 0x04:
                    if (!reader.TryReadUnsigned(instruction == 0x02 ? 1 : instruction == 0x03 ? 2 : 4, out operand1))
                    {
                        return false;
                    }

                    location += operand1 * cie.CodeAlignment;
                    if (location > target)
                    {
                        return true;
                    }

                    break;
                case 0x05:
                    if (!reader.TryReadUleb(out operand1) || !reader.TryReadUleb(out operand2) || !SetRule(row, operand1, RuleKind.Offset, (long)operand2 * cie.DataAlignment))
                    {
                        return false;
                    }

                    break;
                case 0x06:
                    if (!reader.TryReadUleb(out operand1) || !Restore(row, initialRow, (int)Math.Min(operand1, int.MaxValue)))
                    {
                        return false;
                    }

                    break;
                case 0x07 or 0x08:
                    if (!reader.TryReadUleb(out operand1) || !SetRule(row, operand1, instruction == 0x07 ? RuleKind.Undefined : RuleKind.SameValue, 0))
                    {
                        return false;
                    }

                    break;
                case 0x09:
                    if (!reader.TryReadUleb(out operand1) || !reader.TryReadUleb(out operand2) || operand2 > ReturnAddressColumn || !SetRule(row, operand1, RuleKind.Register, 0, (int)operand2))
                    {
                        return false;
                    }

                    break;
                case 0x0A:
                    remembered.Push(row.Clone());
                    break;
                case 0x0B:
                    if (!remembered.TryPop(out Row? saved))
                    {
                        return false;
                    }

                    // The rule for the CFA comes back too: compilers bracket an epilog's CFA changes with these.
                    saved.CopyTo(row);
                    break;
                case 0x0C:
                    if (!reader.TryReadUleb(out operand1) || !reader.TryReadUleb(out operand2))
                    {
                        return false;
                    }

                    row.SetCfa((int)Math.Min(operand1, int.MaxValue), (long)operand2);
                    break;
                case 0x0D:
                    if (!reader.TryReadUleb(out operand1))
                    {
                        return false;
                    }

                    row.SetCfa((int)Math.Min(operand1, int.MaxValue), row.CfaOffset);
                    break;
                case 0x0E:
                    if (!reader.TryReadUleb(out operand1))
                    {
                        return false;
                    }

                    row.SetCfa(row.CfaRegister, (long)operand1);
                    break;
                case 0x0F:
                    if (!reader.TryReadBlock(out byte[] cfaExpression))
                    {
                        return false;
                    }

                    row.CfaExpression = cfaExpression;
                    break;
                case 0x10 or 0x16:
                    if (!reader.TryReadUleb(out operand1) || !reader.TryReadBlock(out byte[] expression)
                        || !SetRule(row, operand1, instruction == 0x10 ? RuleKind.Expression : RuleKind.ValueExpression, 0, expression: expression))
                    {
                        return false;
                    }

                    break;
                case 0x11 or 0x15:
                    if (!reader.TryReadUleb(out operand1) || !reader.TryReadSleb(out signed)
                        || !SetRule(row, operand1, instruction == 0x11 ? RuleKind.Offset : RuleKind.ValueOffset, signed * cie.DataAlignment))
                    {
                        return false;
                    }

                    break;
                case 0x12:
                    if (!reader.TryReadUleb(out operand1) || !reader.TryReadSleb(out signed))
                    {
                        return false;
                    }

                    row.SetCfa((int)Math.Min(operand1, int.MaxValue), signed * cie.DataAlignment);
                    break;
                case 0x13:
                    if (!reader.TryReadSleb(out signed))
                    {
                        return false;
                    }

                    row.SetCfa(row.CfaRegister, signed * cie.DataAlignment);
                    break;
                case 0x14:
                    if (!reader.TryReadUleb(out operand1) || !reader.TryReadUleb(out operand2) || !SetRule(row, operand1, RuleKind.ValueOffset, (long)operand2 * cie.DataAlignment))
                    {
                        return false;
                    }

                    break;
                case 0x2E:
                    if (!reader.TryReadUleb(out _))
                    {
                        return false;
                    }

                    break;
                case 0x2F:
                    if (!reader.TryReadUleb(out operand1) || !reader.TryReadUleb(out operand2) || !SetRule(row, operand1, RuleKind.Offset, -(long)operand2 * cie.DataAlignment))
                    {
                        return false;
                    }

                    break;
                default:
                    return false;
            }
        }

        return true;
    }

    // Columns past the return address hold registers DumpMiner does not unwind, such as vector registers: their rules are read and dropped.
    private static bool SetRule(Row row, ulong column, RuleKind kind, long offset, int register = 0, byte[]? expression = null)
    {
        if (column <= ReturnAddressColumn)
        {
            row.Rules[(int)column] = new Rule(kind, offset, register, expression);
        }

        return column < 128;
    }

    private static bool Restore(Row row, Row? initialRow, int column)
    {
        if (initialRow is null)
        {
            return false;
        }

        if (column <= ReturnAddressColumn)
        {
            row.Rules[column] = initialRow.Rules[column];
        }

        return true;
    }

    private enum RuleKind
    {
        SameValue,
        Undefined,
        Offset,
        ValueOffset,
        Register,
        Expression,
        ValueExpression,
    }

    private readonly record struct Rule(RuleKind Kind, long Offset, int Register, byte[]? Expression);

    private sealed class Row
    {
        public int CfaRegister { get; private set; }

        public long CfaOffset { get; private set; }

        public byte[]? CfaExpression { get; set; }

        public Rule[] Rules { get; private set; } = new Rule[ReturnAddressColumn + 1];

        public void SetCfa(int register, long offset)
        {
            CfaRegister = register;
            CfaOffset = offset;
            CfaExpression = null;
        }

        public Row Clone()
        {
            var copy = new Row();
            CopyTo(copy);
            return copy;
        }

        public void CopyTo(Row target)
        {
            target.CfaRegister = CfaRegister;
            target.CfaOffset = CfaOffset;
            target.CfaExpression = CfaExpression;
            target.Rules = (Rule[])Rules.Clone();
        }
    }

    private sealed record Cie(ulong CodeAlignment, long DataAlignment, int ReturnAddressRegister, byte FdeEncoding, bool IsSignalFrame, bool HasAugmentationData, byte[] Instructions);

    private sealed record Fde(Cie Cie, ulong Start, ulong Length, byte[] Instructions);
}
