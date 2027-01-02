// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Text;
using DumpMiner.Analysis;

namespace DumpMiner.Native;

/// <summary>
/// Reads the functions a module exports, by address: the PE export directory, or the ELF dynamic symbol table. These
/// name a function only where the module lets other modules call it; <see cref="NativeSymbolFiles"/> finds the
/// module's own symbols.
/// </summary>
internal static class ExportTable
{
    private const int MaxNameLength = 512;
    private const int MaxSymbols = 1 << 20;

    public static SymbolTable? TryRead(NativeModule module) =>
        module.IsPE ? ReadPE(module) : module.IsElf ? ReadElf(module) : null;

    private static SymbolTable? ReadPE(NativeModule module)
    {
        if (PeHeaders.TryRead(module) is not { Exports: var (rva, size) })
        {
            return null;
        }

        Span<byte> directory = stackalloc byte[40];
        if (!module.TryRead(module.Base + rva, directory))
        {
            return null;
        }

        uint functionCount = BinaryPrimitives.ReadUInt32LittleEndian(directory[0x14..]);
        uint nameCount = BinaryPrimitives.ReadUInt32LittleEndian(directory[0x18..]);
        if (functionCount > MaxSymbols || nameCount > MaxSymbols)
        {
            return null;
        }

        byte[] functions = new byte[functionCount * 4];
        byte[] names = new byte[nameCount * 4];
        byte[] ordinals = new byte[nameCount * 2];
        if (!module.TryRead(module.Base + BinaryPrimitives.ReadUInt32LittleEndian(directory[0x1C..]), functions)
            || !module.TryRead(module.Base + BinaryPrimitives.ReadUInt32LittleEndian(directory[0x20..]), names)
            || !module.TryRead(module.Base + BinaryPrimitives.ReadUInt32LittleEndian(directory[0x24..]), ordinals))
        {
            return null;
        }

        List<(ulong, ulong, string)> symbols = [];
        for (int i = 0; i < nameCount; i++)
        {
            int ordinal = BinaryPrimitives.ReadUInt16LittleEndian(ordinals.AsSpan(i * 2));
            if (ordinal >= functionCount)
            {
                continue;
            }

            uint function = BinaryPrimitives.ReadUInt32LittleEndian(functions.AsSpan(ordinal * 4));
            // An address inside the export directory is a forwarder: the name of another module's function.
            if (function == 0 || (function >= rva && function < rva + size))
            {
                continue;
            }

            if (ReadName(module, module.Base + BinaryPrimitives.ReadUInt32LittleEndian(names.AsSpan(i * 4)), maxLength: MaxNameLength) is { } name)
            {
                symbols.Add((module.Base + function, 0, name));
            }
        }

        return symbols.Count == 0 ? null : new SymbolTable(symbols, NativeSymbolSource.Exports);
    }

    /// <summary>
    /// The address of the data object that the ELF module exports by <paramref name="name"/>, such as a global variable;
    /// null when it exports none by that name, or its symbol table cannot be read.
    /// </summary>
    public static ulong? FindElfObject(NativeModule module, string name)
    {
        if (!module.IsElf || ReadElfSymbols(module) is not var (headers, table, names, count))
        {
            return null;
        }

        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> symbol = table.AsSpan(i * 24, 24);
            uint nameOffset = BinaryPrimitives.ReadUInt32LittleEndian(symbol);
            // Defined objects (STT_OBJECT) that other modules can read.
            if ((symbol[4] & 0xF) != 1 || BinaryPrimitives.ReadUInt16LittleEndian(symbol[6..]) == 0 || nameOffset >= names.Length)
            {
                continue;
            }

            ReadOnlySpan<byte> rest = names.AsSpan((int)nameOffset);
            int end = rest.IndexOf((byte)0);
            if (end == name.Length && Encoding.UTF8.GetString(rest[..end]) == name)
            {
                return headers.LoadBias + BinaryPrimitives.ReadUInt64LittleEndian(symbol[8..]);
            }
        }

        return null;
    }

    private static SymbolTable? ReadElf(NativeModule module)
    {
        if (ReadElfSymbols(module) is not var (headers, table, names, count))
        {
            return null;
        }

        List<(ulong, ulong, string)> symbols = [];
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> symbol = table.AsSpan(i * 24, 24);
            uint nameOffset = BinaryPrimitives.ReadUInt32LittleEndian(symbol);
            int type = symbol[4] & 0xF, binding = symbol[4] >> 4, visibility = symbol[5] & 3;
            ushort section = BinaryPrimitives.ReadUInt16LittleEndian(symbol[6..]);
            ulong value = BinaryPrimitives.ReadUInt64LittleEndian(symbol[8..]);
            ulong size = BinaryPrimitives.ReadUInt64LittleEndian(symbol[16..]);
            // Defined functions (and GNU indirect functions) that other modules can call.
            if (type is not (2 or 10) || binding is not (1 or 2) || visibility is 1 or 2 || section == 0 || size == 0 || nameOffset >= names.Length)
            {
                continue;
            }

            ReadOnlySpan<byte> rest = names.AsSpan((int)nameOffset);
            int end = rest.IndexOf((byte)0);
            if (end is <= 0 or > MaxNameLength)
            {
                continue;
            }

            ulong start = headers.LoadBias + value;
            symbols.Add((start, start + size, Encoding.UTF8.GetString(rest[..end])));
        }

        return symbols.Count == 0 ? null : new SymbolTable(symbols, NativeSymbolSource.Exports);
    }

    /// <summary>
    /// The function of the ELF module itself that its code calls through the slot of its linkage table at
    /// <paramref name="slot"/>, as the loader finds it: a dump of the heap does not hold the slot. Null for a function of
    /// another module, and when the module's tables cannot be read.
    /// </summary>
    public static ulong? FindLinkedElfFunction(NativeModule module, ulong slot)
    {
        const long DtPltRelSz = 2, DtSymtab = 6, DtRela = 7, DtRelaSz = 8, DtJmpRel = 23;
        const uint GlobDat = 6, JumpSlot = 7, Relative = 8;
        const int StFunc = 2;
        const int EntrySize = 24, MaxBytes = 1 << 26;
        if (!module.IsElf || ReadDynamic(module) is not var (headers, dynamic))
        {
            return null;
        }

        foreach ((long at, long size) in (ReadOnlySpan<(long, long)>)[(DtJmpRel, DtPltRelSz), (DtRela, DtRelaSz)])
        {
            if (!dynamic.TryGetValue(at, out ulong address) || !dynamic.TryGetValue(size, out ulong bytes) || bytes is 0 or > MaxBytes)
            {
                continue;
            }

            byte[] relocations = new byte[bytes - (bytes % EntrySize)];
            if (!module.TryRead(Address(module, headers, address), relocations))
            {
                continue;
            }

            for (int i = 0; i < relocations.Length; i += EntrySize)
            {
                ReadOnlySpan<byte> relocation = relocations.AsSpan(i, EntrySize);
                if (BinaryPrimitives.ReadUInt64LittleEndian(relocation) != slot - headers.LoadBias)
                {
                    continue;
                }

                byte[] symbol = new byte[EntrySize];
                return BinaryPrimitives.ReadUInt32LittleEndian(relocation[8..]) switch
                {
                    Relative => headers.LoadBias + BinaryPrimitives.ReadUInt64LittleEndian(relocation[16..]),
                    GlobDat or JumpSlot when dynamic.TryGetValue(DtSymtab, out ulong symbols)
                        && module.TryRead(Address(module, headers, symbols) + (BinaryPrimitives.ReadUInt32LittleEndian(relocation[12..]) * (ulong)EntrySize), symbol)
                        && (symbol[4] & 0xF) == StFunc && BinaryPrimitives.ReadUInt16LittleEndian(symbol.AsSpan(6)) != 0
                        => headers.LoadBias + BinaryPrimitives.ReadUInt64LittleEndian(symbol.AsSpan(8)),
                    _ => null,
                };
            }
        }

        return null;
    }

    /// <summary>The module's dynamic symbol table, 24 bytes a symbol, and its string table; null when they cannot be read.</summary>
    private static (ElfHeaders Headers, byte[] Table, byte[] Names, int Count)? ReadElfSymbols(NativeModule module)
    {
        const long DtHash = 4, DtStrtab = 5, DtSymtab = 6, DtStrsz = 10, DtGnuHash = 0x6FFFFEF5;
        if (ReadDynamic(module) is not var (headers, dynamic)
            || !dynamic.TryGetValue(DtStrtab, out ulong strings) || !dynamic.TryGetValue(DtSymtab, out ulong symbols)
            || !dynamic.TryGetValue(DtStrsz, out ulong stringSize) || stringSize is 0 or > 1 << 26)
        {
            return null;
        }

        int? counted = dynamic.TryGetValue(DtHash, out ulong hash) ? HashCount(module, Address(module, headers, hash))
            : dynamic.TryGetValue(DtGnuHash, out ulong gnuHash) ? GnuHashCount(module, Address(module, headers, gnuHash))
            : null;
        if (counted is not { } count || count is <= 0 or > MaxSymbols)
        {
            return null;
        }

        byte[] table = new byte[count * 24];
        byte[] names = new byte[stringSize];
        return module.TryRead(Address(module, headers, symbols), table) && module.TryRead(Address(module, headers, strings), names) ? (headers, table, names, count) : null;
    }

    // The values of the module's dynamic section, by tag. Of the tags that can stand there more than once, the last.
    private static (ElfHeaders Headers, Dictionary<long, ulong> Values)? ReadDynamic(NativeModule module)
    {
        if (ElfHeaders.TryRead(module) is not { Dynamic: var (address, size) } headers || size is 0 or > 0x10000)
        {
            return null;
        }

        byte[] dynamic = new byte[(int)size];
        if (!module.TryRead(address, dynamic))
        {
            return null;
        }

        Dictionary<long, ulong> values = [];
        for (int i = 0; i + 16 <= dynamic.Length && BinaryPrimitives.ReadInt64LittleEndian(dynamic.AsSpan(i)) is not 0 and var tag; i += 16)
        {
            values[tag] = BinaryPrimitives.ReadUInt64LittleEndian(dynamic.AsSpan(i + 8));
        }

        return (headers, values);
    }

    // The loader rewrites the dynamic section's addresses to the process's; a file's copy holds the link-time ones.
    private static ulong Address(NativeModule module, ElfHeaders headers, ulong value) =>
        value >= module.Base && value < module.End ? value : value + headers.LoadBias;

    private static int? HashCount(NativeModule module, ulong address) =>
        module.TryReadUInt32(address + 4, out uint chains) ? (int)Math.Min(chains, int.MaxValue) : null;

    // The GNU hash table does not store the symbol count: it is one past the last symbol of the last chain.
    private static int? GnuHashCount(NativeModule module, ulong address)
    {
        Span<byte> header = stackalloc byte[16];
        if (!module.TryRead(address, header))
        {
            return null;
        }

        uint bucketCount = BinaryPrimitives.ReadUInt32LittleEndian(header);
        uint symbolOffset = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        uint bloomSize = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        if (bucketCount is 0 or > MaxSymbols || bloomSize > MaxSymbols || symbolOffset > MaxSymbols)
        {
            return null;
        }

        ulong buckets = address + 16 + (bloomSize * 8UL);
        byte[] bucketBytes = new byte[bucketCount * 4];
        if (!module.TryRead(buckets, bucketBytes))
        {
            return null;
        }

        uint last = 0;
        for (int i = 0; i < bucketCount; i++)
        {
            last = Math.Max(last, BinaryPrimitives.ReadUInt32LittleEndian(bucketBytes.AsSpan(i * 4)));
        }

        if (last < symbolOffset)
        {
            return (int)symbolOffset;
        }

        if (last > MaxSymbols)
        {
            return null;
        }

        ulong chains = buckets + (bucketCount * 4UL);
        for (uint symbol = last; symbol - last < MaxSymbols; symbol++)
        {
            if (!module.TryReadUInt32(chains + ((symbol - symbolOffset) * 4UL), out uint chainHash))
            {
                return null;
            }

            if ((chainHash & 1) != 0)
            {
                return (int)symbol + 1;
            }
        }

        return null;
    }

    private static string? ReadName(NativeModule module, ulong address, int maxLength)
    {
        byte[] buffer = new byte[64];
        var name = new StringBuilder();
        while (name.Length < maxLength)
        {
            int length = buffer.Length;
            // The name can end near the end of a readable range: shrink the read until it succeeds.
            while (length > 0 && !module.TryRead(address, buffer.AsSpan(0, length)))
            {
                length /= 2;
            }

            if (length == 0)
            {
                return null;
            }

            int end = buffer.AsSpan(0, length).IndexOf((byte)0);
            name.Append(Encoding.ASCII.GetString(buffer, 0, end < 0 ? length : end));
            if (end >= 0)
            {
                return name.Length == 0 ? null : name.ToString();
            }

            address += (ulong)length;
        }

        return null;
    }
}
