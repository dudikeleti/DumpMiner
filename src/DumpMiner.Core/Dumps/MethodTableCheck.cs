// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>
/// Whether the runtime's library can be asked about a method table. Before .NET 10 it follows some of the pointers there also
/// when they are null, and on Linux and macOS that ends this process:
/// <list type="bullet">
/// <item>Most addresses that a stack or a person gives are no method tables. The library finds that out as it goes there and
/// back: from the method table to its <c>EEClass</c>, and from that to its method table.</item>
/// <item>The method table of the heap's free space has no <c>EEClass</c>, which the library asks for the number of fields.</item>
/// </list>
/// </summary>
internal static class MethodTableCheck
{
    // The lowest bits of the pointer say what it leads to: the EEClass, or the method table that has the pointer to it. In the
    // images that .NET Framework precompiles there can be a cell on the way.
    private const ulong Tag = 3, LeadsToCell = 3;

    // The EEClass's first words: what it keeps for COM, a pointer to what few types have, and its method table.
    private const int ClassWords = 3;

    /// <summary>
    /// False when the memory at <paramref name="methodTable"/> cannot be a method table. True also when the dump lacks memory on
    /// the way, which the library says itself.
    /// </summary>
    public static bool IsPossible(IDataReader memory, ulong methodTable)
    {
        if (!TryGetClass(memory, methodTable, out ulong eeClass) || (eeClass == 0 && IsWithoutClass(memory, methodTable)))
        {
            return true;
        }

        Span<byte> words = stackalloc byte[ClassWords * sizeof(ulong)];
        words = words[..(ClassWords * memory.PointerSize)];
        if (eeClass != 0 && memory.Read(eeClass, words) != words.Length)
        {
            return true;
        }

        for (; eeClass != 0 && !words.IsEmpty; words = words[memory.PointerSize..])
        {
            ulong word = memory.PointerSize == sizeof(uint) ? BinaryPrimitives.ReadUInt32LittleEndian(words) : BinaryPrimitives.ReadUInt64LittleEndian(words);
            if (TryGetClass(memory, word, out ulong back) && back == eeClass)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether a method table has no <c>EEClass</c>, as that of the heap's free space.</summary>
    public static bool IsWithoutClass(IDataReader memory, ulong methodTable) => memory.ReadPointer(methodTable + ToClass(memory), out ulong pointer) && pointer == 0;

    // 0 for a pointer to nothing.
    private static bool TryGetClass(IDataReader memory, ulong methodTable, out ulong eeClass)
    {
        if (!memory.ReadPointer(methodTable + ToClass(memory), out eeClass) || (eeClass & Tag) == LeadsToCell)
        {
            return false;
        }

        ulong canonical = eeClass & ~Tag;
        if ((eeClass & Tag) == 0 || canonical == 0)
        {
            eeClass = canonical;
            return true;
        }

        return memory.ReadPointer(canonical + ToClass(memory), out eeClass);
    }

    // What comes before the pointer: 16 bytes of numbers, and the base type, the module and what the runtime writes to.
    private static ulong ToClass(IDataReader memory) => (ulong)(16 + (3 * memory.PointerSize));
}
