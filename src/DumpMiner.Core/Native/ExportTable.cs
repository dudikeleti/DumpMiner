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

    /// <summary>The module's dynamic symbol table, 24 bytes a symbol, and its string table; null when they cannot be read.</summary>
    private static (ElfHeaders Headers, byte[] Table, byte[] Names, int Count)? ReadElfSymbols(NativeModule module)
    {
        const long DtNull = 0, DtHash = 4, DtStrtab = 5, DtSymtab = 6, DtStrsz = 10, DtGnuHash = 0x6FFFFEF5;
        if (ElfHeaders.TryRead(module) is not { Dynamic: var (dynamicAddress, dynamicSize) } headers || dynamicSize is 0 or > 0x10000)
        {
            return null;
        }

        byte[] dynamic = new byte[(int)dynamicSize];
        if (!module.TryRead(dynamicAddress, dynamic))
        {
            return null;
        }

        ulong? hash = null, gnuHash = null, strings = null, symbolTable = null;
        ulong stringSize = 0;
        for (int i = 0; i + 16 <= dynamic.Length; i += 16)
        {
            long tag = BinaryPrimitives.ReadInt64LittleEndian(dynamic.AsSpan(i));
            ulong value = BinaryPrimitives.ReadUInt64LittleEndian(dynamic.AsSpan(i + 8));
            switch (tag)
            {
                case DtNull:
                    i = dynamic.Length;
                    break;
                case DtHash:
                    hash = Address(module, headers, value);
                    break;
                case DtGnuHash:
                    gnuHash = Address(module, headers, value);
                    break;
                case DtStrtab:
                    strings = Address(module, headers, value);
                    break;
                case DtSymtab:
                    symbolTable = Address(module, headers, value);
                    break;
                case DtStrsz:
                    stringSize = value;
                    break;
            }
        }

        if (strings is not { } stringTable || symbolTable is not { } symbolsAddress || stringSize is 0 or > 1 << 26
            || (hash is { } h ? HashCount(module, h) : gnuHash is { } g ? GnuHashCount(module, g) : null) is not { } count || count is <= 0 or > MaxSymbols)
        {
            return null;
        }

        byte[] table = new byte[count * 24];
        byte[] names = new byte[stringSize];
        return module.TryRead(symbolsAddress, table) && module.TryRead(stringTable, names) ? (headers, table, names, count) : null;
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
