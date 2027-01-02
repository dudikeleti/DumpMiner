// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Native;

/// <summary>
/// The x64 function table of a PE module (<c>.pdata</c>) and the unwind codes it points to, unwound as Windows'
/// <c>RtlVirtualUnwind</c> does: prolog codes in reverse, chained entries, machine frames, and the epilog of the
/// innermost frame emulated from its instructions.
/// </summary>
/// <remarks>Format: "x64 exception handling" in Microsoft's ABI documentation.</remarks>
internal sealed class PeUnwindTable : UnwindTable
{
    private const int EntrySize = 12;
    private const int MaxChain = 32;

    private const byte PushNonVolatile = 0;
    private const byte AllocateLarge = 1;
    private const byte AllocateSmall = 2;
    private const byte SetFramePointer = 3;
    private const byte SaveNonVolatile = 4;
    private const byte SaveNonVolatileFar = 5;
    private const byte Epilog = 6;
    private const byte SaveXmm128 = 8;
    private const byte SaveXmm128Far = 9;
    private const byte PushMachineFrame = 10;
    private const byte SetFramePointerLarge = 11;

    private const byte ChainInfo = 4;

    private delegate bool MemoryRead(ulong address, Span<byte> buffer);

    private readonly ulong _base;
    private readonly MemoryRead _read;
    private readonly uint[] _begins;
    private readonly uint[] _ends;
    private readonly uint[] _unwindData;

    private PeUnwindTable(ulong from, MemoryRead read, uint[] begins, uint[] ends, uint[] unwindData)
    {
        _base = from;
        _read = read;
        _begins = begins;
        _ends = ends;
        _unwindData = unwindData;
    }

    /// <summary>
    /// The function table of <paramref name="module"/>; empty when the module has none, so that every function in it
    /// unwinds as a leaf. Null when its headers cannot be read.
    /// </summary>
    public static PeUnwindTable? TryRead(NativeModule module) => PeHeaders.TryRead(module) switch
    {
        null => null,
        { Exceptions: var (rva, size) } => FromTable(module, module.Base + rva, (int)(size / EntrySize)),
        _ => FromTable(module, module.Base, 0),
    };

    /// <summary>A table of <paramref name="count"/> function entries at <paramref name="address"/>, sorted by start.</summary>
    public static PeUnwindTable? FromTable(NativeModule module, ulong address, int count)
    {
        if (count is < 0 or > 1 << 22)
        {
            return null;
        }

        if (count == 0)
        {
            return new PeUnwindTable(module.Base, module.TryRead, [], [], []);
        }

        byte[] table = new byte[count * EntrySize];
        if (!module.TryRead(address, table))
        {
            return null;
        }

        var begins = new uint[count];
        var ends = new uint[count];
        var unwind = new uint[count];
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> entry = table.AsSpan(i * EntrySize, EntrySize);
            begins[i] = BinaryPrimitives.ReadUInt32LittleEndian(entry);
            ends[i] = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
            unwind[i] = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
        }

        return new PeUnwindTable(module.Base, module.TryRead, begins, ends, unwind);
    }

    /// <summary>
    /// The table of a method that the runtime compiled as the process ran. On every system it writes what Windows wants of such
    /// a method, its own part before those of its handlers, right behind the code.
    /// </summary>
    /// <param name="memory">The dump's memory.</param>
    /// <param name="start">Where the method's code starts.</param>
    /// <param name="size">The size of its code.</param>
    public static PeUnwindTable OfCompiled(IDataReader memory, ulong start, uint size) =>
        new(start, (address, buffer) => memory.Read(address, buffer) == buffer.Length, [0], [size], [(uint)(((start + size + 3) & ~3UL) - start)]);

    public override ulong? FunctionStart(ulong address)
    {
        if (address < _base || Find((uint)Math.Min(address - _base, uint.MaxValue)) is not { } entry)
        {
            return null;
        }

        // A function split into parts has one entry per part; the part's chain leads to the function's first.
        for (int i = 0; i < MaxChain && ReadUnwindInfo(entry.UnwindData) is { } info && (info.Flags & ChainInfo) != 0; i++)
        {
            if (info.Chained is not { } parent)
            {
                break;
            }

            entry = parent;
        }

        return _base + entry.Begin;
    }

    public override bool AnyFunctionStartsIn(ulong first, ulong last)
    {
        if (last < first || last < _base)
        {
            return false;
        }

        uint from = (uint)Math.Min(Math.Max(first, _base) - _base, uint.MaxValue);
        uint to = (uint)Math.Min(last - _base, uint.MaxValue);
        int index = Array.BinarySearch(_begins, from);
        if (index < 0)
        {
            index = ~index;
        }

        return index < _begins.Length && _begins[index] <= to;
    }

    public override UnwindStep Unwind(X64Registers frame, StackMemory stack)
    {
        if (frame.Rip < _base)
        {
            return UnwindStep.Failed(UnwindNote.NoUnwindInfo);
        }

        uint rva = (uint)Math.Min(frame.Rip - _base, uint.MaxValue);
        if (Find(frame.RipIsExact ? rva : rva - 1) is not { } entry)
        {
            // A function that calls nothing and keeps nothing on the stack needs no entry: its return address is on top.
            return UnwindStep.ReturnAddress(frame.Clone(), stack, NativeFrameSource.LeafFunction);
        }

        if (ReadUnwindInfo(entry.UnwindData) is not { } info)
        {
            return UnwindStep.Failed(UnwindNote.UnwindInfoUnreadable);
        }

        X64Registers caller = frame.Clone();
        foreach (int volatileRegister in (ReadOnlySpan<int>)[0, 1, 2, 8, 9, 10, 11])
        {
            caller.Forget(volatileRegister);
        }

        // The innermost frame can stop in an epilog, which has already undone part of the prolog.
        if (frame.RipIsExact && EpilogUnwind(frame, caller, entry, info, rva, stack) is { } fromEpilog)
        {
            return fromEpilog;
        }

        ulong frameBase = EstablisherFrame(frame, info, rva - entry.Begin);
        bool machineFrame = false;
        for (int chain = 0; ; chain++)
        {
            uint offset = rva - entry.Begin;
            if (!ApplyPrologCodes(caller, info, offset, frameBase, stack, ref machineFrame))
            {
                return UnwindStep.Failed(UnwindNote.StackUnreadable);
            }

            if ((info.Flags & ChainInfo) == 0)
            {
                break;
            }

            if (chain >= MaxChain || info.Chained is not { } parent || ReadUnwindInfo(parent.UnwindData) is not { } parentInfo)
            {
                return UnwindStep.Failed(UnwindNote.UnwindInfoUnreadable);
            }

            entry = parent;
            info = parentInfo;
        }

        if (machineFrame)
        {
            // An exception stops a thread at address 0 when it called a function through a null pointer.
            caller.RipIsExact = true;
            return UnwindStep.Found(caller, NativeFrameSource.InterruptedContext);
        }

        return UnwindStep.ReturnAddress(caller, stack, NativeFrameSource.UnwindTable);
    }

    private static ulong EstablisherFrame(X64Registers frame, UnwindInfo info, uint offset)
    {
        frame.TryGet(X64Registers.Rsp, out ulong rsp);
        if (info.FrameRegister == 0)
        {
            return rsp;
        }

        frame.TryGet(info.FrameRegister, out ulong framePointer);
        uint frameOffset = info.FrameOffsetScaled;
        if (offset >= info.SizeOfProlog || (info.Flags & ChainInfo) != 0)
        {
            return framePointer - (frameOffset * 16);
        }

        // In the prolog, the frame pointer counts only once the instruction that sets it has run.
        for (int index = 0; index < info.Codes.Length; index += Slots(info.Codes, index))
        {
            byte op = (byte)(info.Codes[index] >> 8 & 0x0F);
            if (op is SetFramePointer or SetFramePointerLarge)
            {
                return offset >= (byte)info.Codes[index] ? framePointer - (frameOffset * 16) : rsp;
            }
        }

        return rsp;
    }

    private static bool ApplyPrologCodes(X64Registers caller, UnwindInfo info, uint offset, ulong frameBase, StackMemory stack, ref bool machineFrame)
    {
        ushort[] codes = info.Codes;
        for (int index = 0; index < codes.Length;)
        {
            byte codeOffset = (byte)codes[index];
            byte op = (byte)(codes[index] >> 8 & 0x0F);
            byte opInfo = (byte)(codes[index] >> 12);
            int slots = Slots(codes, index);
            if (index + slots > codes.Length)
            {
                return false;
            }

            if (offset < codeOffset)
            {
                index += slots;
                continue;
            }

            ulong rsp = caller.StackPointer;
            switch (op)
            {
                case PushNonVolatile:
                    if (!stack.TryReadPointer(rsp, out ulong pushed))
                    {
                        return false;
                    }

                    caller.Set(opInfo, pushed);
                    caller.Set(X64Registers.Rsp, rsp + 8);
                    break;
                case AllocateLarge:
                    ulong size = opInfo == 0 ? codes[index + 1] * 8UL : codes[index + 1] | ((ulong)codes[index + 2] << 16);
                    caller.Set(X64Registers.Rsp, rsp + size);
                    break;
                case AllocateSmall:
                    caller.Set(X64Registers.Rsp, rsp + (opInfo * 8UL) + 8);
                    break;
                case SetFramePointer:
                    caller.TryGet(info.FrameRegister, out ulong framePointer);
                    caller.Set(X64Registers.Rsp, framePointer - (info.FrameOffsetScaled * 16UL));
                    break;
                case SetFramePointerLarge:
                    caller.TryGet(info.FrameRegister, out ulong largeFramePointer);
                    caller.Set(X64Registers.Rsp, largeFramePointer - ((codes[index + 1] | ((ulong)codes[index + 2] << 16)) * 16));
                    break;
                case SaveNonVolatile or SaveNonVolatileFar:
                    ulong saveOffset = op == SaveNonVolatile ? codes[index + 1] * 8UL : codes[index + 1] | ((ulong)codes[index + 2] << 16);
                    if (!stack.TryReadPointer(frameBase + saveOffset, out ulong saved))
                    {
                        return false;
                    }

                    caller.Set(opInfo, saved);
                    break;
                case PushMachineFrame:
                    ulong frameStart = rsp + (opInfo != 0 ? 8UL : 0);
                    if (!stack.TryReadPointer(frameStart, out ulong interrupted) || !stack.TryReadPointer(frameStart + 24, out ulong interruptedRsp))
                    {
                        return false;
                    }

                    caller.Rip = interrupted;
                    caller.Set(X64Registers.Rsp, interruptedRsp);
                    machineFrame = true;
                    break;
                default:
                    // Epilog markers and saved vector registers change no integer register.
                    break;
            }

            index += slots;
        }

        return true;
    }

    // RtlVirtualUnwind's check of the instructions at the stop: an optional stack release, pops, then a return or a jump
    // out of the function. Version 2 unwind information lists its epilogs instead.
    private UnwindStep? EpilogUnwind(X64Registers frame, X64Registers caller, Entry entry, UnwindInfo info, uint rva, StackMemory stack)
    {
        if (info.Version >= 2)
        {
            return Version2Epilog(caller, entry, info, rva, stack);
        }

        byte[] code = new byte[64];
        if (!_read(frame.Rip, code))
        {
            return null;
        }

        int position = 0;
        ulong rsp = caller.StackPointer;
        if (code[0] == 0x48 && code[1] == 0x83 && code[2] == 0xC4)
        {
            rsp += (ulong)(long)(sbyte)code[3];
            position = 4;
        }
        else if (code[0] == 0x48 && code[1] == 0x81 && code[2] == 0xC4)
        {
            rsp += (ulong)(long)BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(3));
            position = 7;
        }
        else if ((code[0] & 0xFE) == 0x48 && code[1] == 0x8D)
        {
            int register = ((code[0] & 1) << 3) | (code[2] & 7);
            if (register == 0 || register != info.FrameRegister || !frame.TryGet(register, out ulong framePointer))
            {
                return null;
            }

            switch (code[2] & 0xF8)
            {
                case 0x60:
                    rsp = framePointer + (ulong)(long)(sbyte)code[3];
                    position = 4;
                    break;
                case 0xA0:
                    rsp = framePointer + (ulong)(long)BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(3));
                    position = 7;
                    break;
                default:
                    return null;
            }
        }

        List<int> pops = [];
        while (position + 1 < code.Length)
        {
            if ((code[position] & 0xF8) == 0x58)
            {
                pops.Add(code[position] & 7);
                position++;
            }
            else if ((code[position] & 0xF0) == 0x40 && (code[position + 1] & 0xF8) == 0x58)
            {
                pops.Add(((code[position] & 1) << 3) | (code[position + 1] & 7));
                position += 2;
            }
            else
            {
                break;
            }
        }

        if (code[position] == 0xF2)
        {
            position++;
        }

        bool epilog = code[position] is 0xC3 or 0xC2
            || (code[position] == 0xF3 && code[position + 1] == 0xC3)
            || (code[position] == 0xFF && code[position + 1] == 0x25)
            || ((code[position] & 0xF8) == 0x48 && code[position + 1] == 0xFF && (code[position + 2] & 0x38) == 0x20)
            || (code[position] is 0xE9 or 0xEB && JumpLeaves(entry, rva + (uint)position, code.AsSpan(position)));
        if (!epilog)
        {
            return null;
        }

        foreach (int register in pops)
        {
            if (!stack.TryReadPointer(rsp, out ulong popped))
            {
                return UnwindStep.Failed(UnwindNote.StackUnreadable);
            }

            caller.Set(register, popped);
            rsp += 8;
        }

        caller.Set(X64Registers.Rsp, rsp);
        return UnwindStep.ReturnAddress(caller, stack, NativeFrameSource.UnwindTable);
    }

    // A jump to the start of the function, or out of it, ends the function as a tail call does.
    private bool JumpLeaves(Entry entry, uint at, ReadOnlySpan<byte> code)
    {
        long target = code[0] == 0xEB ? at + 2L + (sbyte)code[1] : at + 5L + BinaryPrimitives.ReadInt32LittleEndian(code[1..]);
        if (target >= entry.Begin && target < entry.End)
        {
            return target == entry.Begin;
        }

        return target < 0 || target > uint.MaxValue || Find((uint)target) is not { } other || other.Begin == (uint)target;
    }

    private UnwindStep? Version2Epilog(X64Registers caller, Entry entry, UnwindInfo info, uint rva, StackMemory stack)
    {
        ushort[] codes = info.Codes;
        if (codes.Length == 0 || (codes[0] >> 8 & 0x0F) != Epilog)
        {
            return null;
        }

        uint size = (byte)codes[0];
        uint? within = null;
        if ((codes[0] >> 12 & 1) != 0 && rva - (entry.End - size) < size)
        {
            within = rva - (entry.End - size);
        }

        for (int index = 1; within is null && index < codes.Length && (codes[index] >> 8 & 0x0F) == Epilog; index++)
        {
            uint distance = (uint)((byte)codes[index] + ((codes[index] >> 12) * 256));
            if (distance == 0)
            {
                break;
            }

            uint start = entry.End - distance;
            if (rva - start < size)
            {
                within = rva - start;
            }
        }

        if (within is not { } epilogOffset)
        {
            return null;
        }

        // The pushes the epilog has not yet popped, found in the entry or, for a part of a function, its chain.
        UnwindInfo current = info;
        int first = -1;
        for (int chain = 0; chain <= MaxChain; chain++)
        {
            for (int index = 0; index < current.Codes.Length; index += Slots(current.Codes, index))
            {
                if ((current.Codes[index] >> 8 & 0x0F) is PushNonVolatile or PushMachineFrame)
                {
                    first = index;
                    break;
                }
            }

            if (first >= 0 || (current.Flags & ChainInfo) == 0 || current.Chained is not { } parent || ReadUnwindInfo(parent.UnwindData) is not { } parentInfo)
            {
                break;
            }

            current = parentInfo;
        }

        ulong rsp = caller.StackPointer;
        uint consumed = 0;
        int position = first;
        for (; position >= 0 && position < current.Codes.Length && (current.Codes[position] >> 8 & 0x0F) == PushNonVolatile; position++)
        {
            int register = current.Codes[position] >> 12;
            if (consumed >= epilogOffset)
            {
                if (!stack.TryReadPointer(rsp, out ulong popped))
                {
                    return UnwindStep.Failed(UnwindNote.StackUnreadable);
                }

                caller.Set(register, popped);
                rsp += 8;
            }

            consumed += register >= 8 ? 2u : 1u;
        }

        caller.Set(X64Registers.Rsp, rsp);
        return UnwindStep.ReturnAddress(caller, stack, NativeFrameSource.UnwindTable);
    }

    private Entry? Find(uint rva)
    {
        int index = Array.BinarySearch(_begins, rva);
        if (index < 0)
        {
            index = ~index - 1;
        }

        if (index < 0 || rva >= _ends[index])
        {
            return null;
        }

        var entry = new Entry(_begins[index], _ends[index], _unwindData[index]);
        // An entry can point at another entry, which holds the unwind information.
        for (int i = 0; i < MaxChain && (entry.UnwindData & 1) != 0; i++)
        {
            if (ReadEntry(_base + (entry.UnwindData & ~1u)) is not { } target)
            {
                return null;
            }

            entry = entry with { UnwindData = target.UnwindData };
        }

        return entry;
    }

    private Entry? ReadEntry(ulong address)
    {
        Span<byte> bytes = stackalloc byte[EntrySize];
        return _read(address, bytes)
            ? new Entry(BinaryPrimitives.ReadUInt32LittleEndian(bytes), BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]), BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]))
            : null;
    }

    private UnwindInfo? ReadUnwindInfo(uint rva)
    {
        Span<byte> header = stackalloc byte[4];
        ulong address = _base + rva;
        if (!_read(address, header) || (header[0] & 7) is 0 or > 2)
        {
            return null;
        }

        int count = header[2];
        byte[] codes = new byte[(count + (count & 1)) * 2 + (((header[0] >> 3) & ChainInfo) != 0 ? EntrySize : 0)];
        if (codes.Length > 0 && !_read(address + 4, codes))
        {
            return null;
        }

        var slots = new ushort[count];
        for (int i = 0; i < count; i++)
        {
            slots[i] = BinaryPrimitives.ReadUInt16LittleEndian(codes.AsSpan(i * 2));
        }

        byte flags = (byte)(header[0] >> 3);
        Entry? chained = null;
        if ((flags & ChainInfo) != 0)
        {
            ReadOnlySpan<byte> entry = codes.AsSpan((count + (count & 1)) * 2, EntrySize);
            chained = new Entry(BinaryPrimitives.ReadUInt32LittleEndian(entry), BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]), BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]));
        }

        return new UnwindInfo((byte)(header[0] & 7), flags, header[1], header[3] & 0x0F, (uint)(header[3] >> 4), slots, chained);
    }

    private static int Slots(ushort[] codes, int index)
    {
        byte op = (byte)(codes[index] >> 8 & 0x0F);
        byte opInfo = (byte)(codes[index] >> 12);
        return op switch
        {
            AllocateLarge => opInfo == 0 ? 2 : 3,
            SaveNonVolatile or Epilog or SaveXmm128 => 2,
            SaveNonVolatileFar or SaveXmm128Far or SetFramePointerLarge or 7 => 3,
            _ => 1,
        };
    }

    private readonly record struct Entry(uint Begin, uint End, uint UnwindData);

    private sealed record UnwindInfo(byte Version, byte Flags, byte SizeOfProlog, int FrameRegister, uint FrameOffsetScaled, ushort[] Codes, Entry? Chained);
}
