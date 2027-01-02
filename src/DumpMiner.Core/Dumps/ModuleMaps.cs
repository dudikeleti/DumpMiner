// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>
/// The runtime's lists of the types that a module defines, and that it refers to. The runtime's library goes through such a
/// list in one call, which ends at the first type whose method table the dump lacks, so the types behind it look as if the
/// program never loaded them. Asked for a type by its token, the library answers for each alone.
/// </summary>
internal static unsafe class ModuleMaps
{
    /// <summary>The list of the types that a module defines, and that of those it refers to.</summary>
    public const int Defined = 0, Referred = 1;

    /// <summary>What a list has in the lowest bits of a type's address.</summary>
    public const ulong Flags = 3;

    private const int GetModuleData = 13;
    private const int TraverseModuleMap = 14;

    private const int TypeReferences = 0x01, TypeDefinitions = 0x02;

    // DacpModuleData has some twenty fields, none wider than eight bytes. The fourth is the address of the metadata, and the 11th
    // and 12th are those of the two lists.
    private const int ModuleDataFields = 64, MetadataField = 3, ListField = 10;

    // The parts of ECMA-335 II.24.2 that lead to the number of rows of a table.
    private const uint MetadataSignature = 0x424A5342;
    private const int VersionLength = 12, Version = 16, ValidTables = 8, Rows = 24;

    /// <summary>
    /// Has <paramref name="library"/>, an <c>ISOSDacInterface</c>, call <paramref name="each"/> for each type of a list, and
    /// goes on where the library stops.
    /// </summary>
    /// <returns>What the library returned: not 0 when the dump lacks some of the types.</returns>
    public static int Traverse(nint library, LibraryMemory? memory, int list, ulong module, delegate* unmanaged<uint, ulong, nint, void> each, nint state)
    {
        Listing listing = new() { Each = each, State = state };
        int result = ((delegate* unmanaged<nint, int, ulong, delegate* unmanaged<uint, ulong, Listing*, void>, Listing*, int>)(*(nint**)library)[TraverseModuleMap])(library, list, module, &Pass, &listing);
        if (result != 0 && memory is not null)
        {
            int table = list == Defined ? TypeDefinitions : TypeReferences;
            uint rows = RowsOf(library, memory, module, table);
            for (uint row = listing.Last + 1; row <= rows; row++)
            {
                if (DacProcess.Mapped(library, module, ((uint)table << 24) | row) is not 0 and var methodTable)
                {
                    each(row, methodTable, state);
                }
            }
        }

        return result;
    }

    /// <summary>The types of a list, each with the place in the runtime's memory where the list has it.</summary>
    public static IReadOnlyList<(ulong Place, ulong MethodTable)> Types(nint library, LibraryMemory memory, int list, ulong module)
    {
        ulong* data = stackalloc ulong[ModuleDataFields];
        if (((delegate* unmanaged<nint, ulong, ulong*, int>)(*(nint**)library)[GetModuleData])(library, module, data) != 0)
        {
            return [];
        }

        List<(uint Row, ulong MethodTable)> types = [];
        var state = GCHandle.Alloc(types);
        try
        {
            Traverse(library, memory, list, module, &Collect, GCHandle.ToIntPtr(state));
        }
        finally
        {
            state.Free();
        }

        ulong start = data[ListField + list];
        return [.. types.Select(t => (start + (t.Row * (ulong)memory.PointerSize), t.MethodTable))];
    }

    [UnmanagedCallersOnly]
    private static void Collect(uint row, ulong methodTable, nint state) => ((List<(uint Row, ulong MethodTable)>)GCHandle.FromIntPtr(state).Target!).Add((row, methodTable));

    /// <summary>
    /// Whether the dump lacks the runtime's record of a module, which leads to its file and to its metadata: then the module, its
    /// types and its methods have no names. The library fails for a module with a name too, where neither the dump nor this
    /// machine has its file.
    /// </summary>
    public static bool LacksRecord(nint library, ClrModule module)
    {
        ulong* data = stackalloc ulong[ModuleDataFields];
        return ((delegate* unmanaged<nint, ulong, ulong*, int>)(*(nint**)library)[GetModuleData])(library, module.Address, data) != 0
            && string.IsNullOrEmpty(module.Name);
    }

    [UnmanagedCallersOnly]
    private static void Pass(uint row, ulong methodTable, Listing* listing)
    {
        listing->Last = row;
        listing->Each(row, methodTable, listing->State);
    }

    /// <summary>How many rows a table of a module's metadata has; 0 when neither the dump nor a file has the start of the metadata.</summary>
    private static uint RowsOf(nint library, LibraryMemory memory, ulong module, int table)
    {
        ulong* data = stackalloc ulong[ModuleDataFields];
        if (((delegate* unmanaged<nint, ulong, ulong*, int>)(*(nint**)library)[GetModuleData])(library, module, data) != 0 || data[MetadataField] is not (not 0 and var metadata))
        {
            return 0;
        }

        Span<byte> root = stackalloc byte[512];
        root = root[..memory.Read(metadata, root)];
        if (root.Length < Version || BinaryPrimitives.ReadUInt32LittleEndian(root) != MetadataSignature)
        {
            return 0;
        }

        // The version, two bytes of flags and the number of streams; then for each stream where it starts, its size, and its
        // name with zeros up to a multiple of four bytes.
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(root[VersionLength..]);
        for (int stream = Version + (int)Math.Min(version, (uint)root.Length) + 4; stream + 12 <= root.Length;)
        {
            ReadOnlySpan<byte> name = root[(stream + 8)..];
            if (name.IndexOf((byte)0) is not (>= 0 and var length))
            {
                return 0;
            }

            if (name[..length].SequenceEqual("#~"u8) || name[..length].SequenceEqual("#-"u8))
            {
                Span<byte> tables = stackalloc byte[Rows + (64 * sizeof(uint))];
                tables = tables[..memory.Read(metadata + BinaryPrimitives.ReadUInt32LittleEndian(root[stream..]), tables)];
                ulong valid = tables.Length < Rows ? 0 : BinaryPrimitives.ReadUInt64LittleEndian(tables[ValidTables..]);
                int at = Rows + (BitOperations.PopCount(valid & ((1UL << table) - 1)) * sizeof(uint));
                return (valid & (1UL << table)) != 0 && at + sizeof(uint) <= tables.Length ? BinaryPrimitives.ReadUInt32LittleEndian(tables[at..]) : 0;
            }

            stream += 8 + ((length + 4) & ~3);
        }

        return 0;
    }

    /// <summary>What a list's types are handed on to, and the last one that the library gave.</summary>
    private struct Listing
    {
        public delegate* unmanaged<uint, ulong, nint, void> Each;
        public nint State;
        public uint Last;
    }
}
