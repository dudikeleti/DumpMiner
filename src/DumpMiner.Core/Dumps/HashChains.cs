// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>
/// The chains of entries in the hash tables that the runtime keeps of each module's types and generic methods.
/// <para>
/// Since .NET 8 the last entry of a chain has a number in place of the next entry, made of the chain's place in the table and
/// of how often the table has grown. Where the runtime comes to the number of another chain, the table grew while it looked,
/// so it looks again. Its data access library does the same, but in a dump it finds that number each time, and never comes
/// back. A dump can have such a number when it is damaged, or was written while a table grew.
/// </para>
/// </summary>
internal static class HashChains
{
    // The pointers to a module's tables are among the first of its record.
    private const int PointersOfModule = 192;

    // A table has its module, the heap it is allocated in, and then the chains: how many there are, the chains of the table that
    // takes this one's place, the number that the ends are made of, and where each chain starts.
    private const int ToChains = 2;
    private const int ToNext = 1;
    private const int ToNumber = 2;
    private const int ToFirst = 3;

    // The place of a chain is in the bits of its end above these.
    private const int PlaceShift = 6;
    private const ulong Growth = (1 << PlaceShift) - 1;

    private const int MostWithoutAnEnd = 64;

    // No chain of a whole table has as many.
    private const int MaxEntries = 10_000;

    /// <summary>
    /// What to read, by address, in place of each number that the runtime's library would not come back from: the number that
    /// belongs there. Empty for most dumps.
    /// </summary>
    public static IReadOnlyDictionary<ulong, ulong> Ends(ClrRuntime runtime, CancellationToken cancellationToken)
    {
        Dictionary<ulong, ulong> ends = [];
        if (runtime.ClrInfo.Flavor != ClrFlavor.Core)
        {
            return ends;
        }

        IDataReader memory = runtime.DataTarget.DataReader;
        HashSet<ulong> seen = [];
        byte[] record = new byte[PointersOfModule * memory.PointerSize];
        foreach (ClrModule module in runtime.EnumerateModules())
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = memory.Read(module.Address, record);
            for (int i = 0; i + memory.PointerSize <= read; i += memory.PointerSize)
            {
                ulong table = memory.PointerSize == sizeof(ulong) ? MemoryMarshal.Read<ulong>(record.AsSpan(i)) : MemoryMarshal.Read<uint>(record.AsSpan(i));
                if (table != 0 && table % (uint)memory.PointerSize == 0 && memory.ReadPointer(table, out ulong owner) && owner == module.Address)
                {
                    for (ulong chains = memory.ReadPointer(Slot(memory, table, ToChains)); chains != 0 && seen.Add(chains); chains = memory.ReadPointer(Slot(memory, chains, ToNext)))
                    {
                        Check(memory, chains, ends);
                    }
                }
            }
        }

        return ends;
    }

    /// <summary>Puts each of <paramref name="ends"/> that is in the memory from <paramref name="address"/> on into <paramref name="memory"/>.</summary>
    public static void Put(IReadOnlyDictionary<ulong, ulong> ends, ulong address, Span<byte> memory, int pointerSize)
    {
        foreach ((ulong at, ulong end) in ends)
        {
            if (at < address || at + (uint)pointerSize > address + (uint)memory.Length)
            {
                continue;
            }

            Span<byte> place = memory[(int)(at - address)..];
            if (pointerSize == sizeof(ulong))
            {
                MemoryMarshal.Write(place, end);
            }
            else
            {
                MemoryMarshal.Write(place, (uint)end);
            }
        }
    }

    private static ulong Slot(IDataReader memory, ulong start, ulong slot) => start + (slot * (uint)memory.PointerSize);

    private static void Check(IDataReader memory, ulong chains, Dictionary<ulong, ulong> ends)
    {
        // An entry starts with one pointer, or with two in the table of a module's types by their names. An entry taken for one of the
        // other kind is of another chain.
        (List<End> found, int fits) = EndsOf(memory, chains, 1);
        if (EndsOf(memory, chains, 2) is ({ } others, var fit) && fit > fits)
        {
            found = others;
        }

        if (found.Where(static e => e.IsOfItsChain).GroupBy(static e => e.Number & Growth).MaxBy(static n => n.Count()) is not { Key: var number })
        {
            return;
        }

        if (memory.ReadPointer(Slot(memory, chains, ToNumber)) != number)
        {
            ends[Slot(memory, chains, ToNumber)] = number;
        }

        foreach (End end in found)
        {
            // The library also takes the end of a chain that the table had before it grew.
            if (end.Number != (end.Place | number) && (end.Number & Growth) >= number)
            {
                ends[end.Address] = end.Place | number;
            }
        }
    }

    // Where the chains end, and how many entries and ends are of the chain that they are in. An entry has its hash behind the next entry.
    private static (List<End> Ends, int Fits) EndsOf(IDataReader memory, ulong chains, ulong toNext)
    {
        List<End> ends = [];
        int fits = 0;
        uint count = (uint)memory.ReadPointer(chains);
        for (ulong chain = ToFirst; chain < count + (ulong)ToFirst && memory.ReadPointer(Slot(memory, chains, chain), out ulong next); chain++)
        {
            ulong at = Slot(memory, chains, chain);
            int entries = 0;
            while (!IsEnd(next) && entries++ < MaxEntries && memory.ReadPointer(Slot(memory, next, toNext), out ulong following))
            {
                fits += memory.Read(Slot(memory, next, toNext + 1), out uint hash) && (hash % count) + ToFirst == chain ? 1 : 0;
                (at, next) = (Slot(memory, next, toNext), following);
            }

            if (IsEnd(next))
            {
                var end = new End(at, next, chain << PlaceShift);
                ends.Add(end);
                fits += end.IsOfItsChain ? 1 : 0;
            }

            // Something else in the module's record leads here.
            if (chain == MostWithoutAnEnd && fits == 0)
            {
                break;
            }
        }

        return (ends, fits);
    }

    private static bool IsEnd(ulong next) => (next & 1) != 0;

    /// <summary>The end of a chain: where it is, the number there, and the chain's place in the table as it is in that number.</summary>
    private readonly record struct End(ulong Address, ulong Number, ulong Place)
    {
        public bool IsOfItsChain => (Number & ~Growth) == Place;
    }
}
