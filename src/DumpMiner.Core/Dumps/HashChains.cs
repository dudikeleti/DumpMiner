// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>
/// The hash tables that the runtime keeps of each module's types and generic methods, where a dump damaged them.
/// <para>
/// Since .NET 8 the last entry of a chain has a number in place of the next entry, made of the chain's place in the table and
/// of how often the table has grown. Where the runtime comes to the number of another chain, the table grew while it looked,
/// so it looks again. Its data access library does the same, but in a dump it finds that number each time, and never comes
/// back. A dump can have such a number when it is damaged, or was written while a table grew. Where there is no number but
/// zero, the library ends the process that asked, and the same when it takes a table for longer than it is.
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

    // More than a page has, so that one which reads as zeros does not look like the end of the table.
    private const int MostWithoutAnEnd = 1024;

    // How many more chains than a table says are looked for, since it says less than it has when one of these has its end.
    private const int Behind = 16;

    // A module has no more types, since their tokens have 24 bits for the number of one.
    private const int MostChains = 1 << 24;

    // Of an entry's value: what marks a type that the program has not loaded, or that is a pointer.
    private const ulong Marks = 3;

    // Fewer can be where their hashes lead by chance.
    private const int EntriesThatTell = 3;

    // No chain of a whole table has as many.
    private const int MaxEntries = 1000;

    /// <summary>
    /// Adds what has to be read in the tables of the <paramref name="module"/> for the runtime's library to come back from them to
    /// <paramref name="repairs"/>, by address. An entry for what <paramref name="isType"/> says is no type is left out.
    /// </summary>
    public static void Repair(IDataReader memory, ulong module, Func<ulong, bool?> isType, IDictionary<ulong, ulong> repairs)
    {
        HashSet<ulong> seen = [];
        byte[] record = new byte[PointersOfModule * memory.PointerSize];
        int read = memory.Read(module, record);
        for (int i = 0; i + memory.PointerSize <= read; i += memory.PointerSize)
        {
            ulong table = memory.PointerSize == sizeof(ulong) ? MemoryMarshal.Read<ulong>(record.AsSpan(i)) : MemoryMarshal.Read<uint>(record.AsSpan(i));
            if (table != 0 && table % (uint)memory.PointerSize == 0 && memory.ReadPointer(table, out ulong owner)
                && memory.ReadPointer(Slot(memory, table, ToChains)) is not 0 and var chains
                && (owner == module || (memory.ReadPointer(Slot(memory, chains, ToNumber)) is <= Growth and var number && IsEnd(number))) && seen.Add(chains))
            {
                RepairTable(memory, chains, isType, repairs, seen);
            }
        }
    }

    private static ulong Slot(IDataReader memory, ulong start, ulong slot) => start + (slot * (uint)memory.PointerSize);

    /// <summary>False when there is no table at <paramref name="address"/>, or not certainly one that has more than <paramref name="chainsBefore"/> chains.</summary>
    private static bool RepairTable(IDataReader memory, ulong address, Func<ulong, bool?> isType, IDictionary<ulong, ulong> repairs, HashSet<ulong> seen, uint? chainsBefore = null)
    {
        uint count = (uint)memory.ReadPointer(address);
        Table? table = Read(memory, address, count, MostWithoutAnEnd);
        if (chainsBefore is not null && !(count > chainsBefore && table is { HasItsCount: true }))
        {
            return false;
        }

        if (table is not { HasItsCount: true })
        {
            table = Read(memory, address, null, MostWithoutAnEnd);
        }
        else if (table.Chains.Count < count)
        {
            table = Read(memory, address, count, int.MaxValue);
        }

        if (table is null)
        {
            return false;
        }

        Put(address, table.Count, count);
        Put(Slot(memory, address, ToNumber), table.Number);
        if (memory.ReadPointer(Slot(memory, address, ToNext)) is not 0 and var next
            && (memory.ReadPointer(Slot(memory, next, ToNumber)) <= table.Number || !seen.Add(next) || !RepairTable(memory, next, isType, repairs, seen, table.Count)))
        {
            repairs[Slot(memory, address, ToNext)] = 0;
        }

        List<Chain> chains = table.Chains[..(int)Math.Min(table.Count, (uint)table.Chains.Count)];

        // A table has types, with what marks another kind in the lowest bits, or methods.
        bool hasTypes = chains.Sum(c => c.Entries.Count(static e => (e.Value & Marks) == 0 && e.Value != 0)) / 2 < chains.Sum(c => c.Entries.Count(e => (e.Value & Marks) == 0 && isType(e.Value) == true));
        foreach (Chain chain in chains)
        {
            // The library also takes the end of a chain that the table had before it grew. The entries before the first one of
            // another chain are still found. Where the address of an entry is lost, zeros can look like one of the first chain.
            bool lostItsEnd = !chain.IsCut && chain.End != chain.EndOf(table.Number) && (!IsEnd(chain.End) || (chain.End & Growth) >= table.Number);
            List<Entry> entries = [.. (lostItsEnd ? chain.Entries.TakeWhile(e => chain.Has(e.Hash, table.Count)) : chain.Entries).Where(e => e.Value != 0 && !(hasTypes && (e.Value & Marks) == 0 && isType(e.Value) == false))];
            if (lostItsEnd || entries.Count < chain.Entries.Count)
            {
                ulong link = Slot(memory, address, chain.Place);
                foreach (Entry entry in entries)
                {
                    Put(link, entry.Address);
                    link = entry.Link;
                }

                Put(link, lostItsEnd ? chain.EndOf(table.Number) : chain.End);
            }
        }

        return true;

        void Put(ulong at, ulong value, ulong? present = null)
        {
            if (memory.ReadPointer(at, out ulong there) && (present ?? there) != value)
            {
                repairs[at] = value;
            }
        }
    }

    /// <summary>
    /// Reads <paramref name="count"/> chains and what comes behind them, or as many as the table seems to have, until <paramref name="mostWithoutAnEnd"/>
    /// in a row have no end of their own. Null when this is no table.
    /// </summary>
    private static Table? Read(IDataReader memory, ulong address, uint? count, int mostWithoutAnEnd)
    {
        // An entry starts with one pointer, or with two in the table of a module's types by their names. Of one that is taken for the
        // other kind, neither the hash nor the next entry is where it is looked for. What is there instead of a hash can still fit
        // some greater number of chains.
        return new[] { ReadWith(1), ReadWith(2) }.OfType<Table>().OrderByDescending(static t => t.Fits).ThenBy(static t => t.WithoutAnEnd).ThenBy(static t => t.Count).FirstOrDefault();

        Table? ReadWith(ulong toNext)
        {
            List<Chain> chains = [];
            int without = 0;
            for (ulong place = ToFirst; place < ToFirst + (ulong)(count ?? uint.MaxValue) + Behind && without < mostWithoutAnEnd; place++)
            {
                Chain chain = ReadChain(memory, place, Slot(memory, address, place), toNext);
                chains.Add(chain);
                without = chain.HasItsEnd ? 0 : without + 1;
            }

            return Table.Of(chains, memory.ReadPointer(Slot(memory, address, ToNumber)), count);
        }
    }

    private static Chain ReadChain(IDataReader memory, ulong place, ulong link, ulong toNext)
    {
        List<Entry> entries = [];
        bool isCut = !memory.ReadPointer(link, out ulong next);
        while (!isCut && next != 0 && !IsEnd(next) && !IsHash(memory, next) && entries.Count < MaxEntries && !entries.Exists(e => e.Address == next))
        {
            link = Slot(memory, next, toNext);
            if (memory.ReadPointer(next, out ulong value) && memory.Read(Slot(memory, next, toNext + 1), out uint hash) && memory.ReadPointer(link, out ulong following))
            {
                entries.Add(new Entry(next, value, link, hash));
                next = following;
            }
            else
            {
                isCut = true;
            }
        }

        return new Chain(place, entries, next, isCut);
    }

    private static bool IsEnd(ulong next) => (next & 1) != 0;

    // Whether what an entry has in place of the next one is no address, but as small as the hash that an entry of the other kind has there.
    private static bool IsHash(IDataReader memory, ulong next) => memory.PointerSize == sizeof(ulong) && next <= uint.MaxValue;

    /// <param name="Chains">The chains that were read, which can be more than the table has.</param>
    /// <param name="Number">What the ends of the chains have in common.</param>
    /// <param name="Count">How many chains the table has.</param>
    /// <param name="Known">Up to where they have their ends.</param>
    private sealed record Table(List<Chain> Chains, ulong Number, uint Count, int Known)
    {
        /// <summary>
        /// Gets whether the chains that have their ends are as many as the table says. Where the last ones lost them, most entries are
        /// where their hashes lead. Where too few entries tell, as in a minidump, nothing else is where a chain would start. Behind
        /// the last one, an entry of another table can be the end of a chain with just the number that one there would have, but
        /// no two are as close to each other as chains are.
        /// </summary>
        public bool HasItsCount => Known == Count
            || (Known > Count && Count != 0 && Chains.Take(Known).Skip((int)Count).Count(static c => c.HasItsEnd) == 1)
            || (Known < Count && Count < MostChains
            && Chains.Take(Known).SelectMany(c => c.Entries.Where(e => e.Hash >= Known).Select(e => c.Has(e.Hash, Count))).ToList() is var fits
            && (fits.Count == 0 || fits.Count(static f => f) > fits.Count / 2)
            && (fits.Count >= EntriesThatTell || Chains.Skip(Known).Take((int)Count - Known).All(static c => c.IsCut || c.HasItsEnd)));

        /// <summary>Gets how much of the table is as it would be in a whole one.</summary>
        public int Fits => EntriesThatFit(Count) + Chains.Count(static c => c.HasItsEnd);

        /// <summary>Gets how many chains have something else as their end, as those of a small dump do that are read as the other kind.</summary>
        public int WithoutAnEnd => Chains.Take((int)Count).Count(static c => !c.IsCut && !c.HasItsEnd);

        /// <summary>
        /// Null when <paramref name="chains"/> are of no table: then most have no end, or one that isn't made of the
        /// <paramref name="number"/> that the table says. Without a <paramref name="count"/>, it is how many seem to have their ends.
        /// </summary>
        public static Table? Of(List<Chain> chains, ulong number, uint? count)
        {
            if (chains.Where(static c => c.HasItsEnd).GroupBy(static c => c.End & Growth).MaxBy(static g => g.Count()) is not { Key: var common })
            {
                return null;
            }

            // What comes behind the last chain can look like an end by chance, but not most of it.
            (int known, int most, int ends) = (0, int.MinValue, 0);
            for (int i = 0; i < chains.Count; i++)
            {
                ends += chains[i].HasItsEnd ? 1 : -1;
                if (chains[i].HasItsEnd && ends >= most)
                {
                    (known, most) = (i + 1, ends);
                }
            }

            if (most <= 0 && (count is null || common != number))
            {
                return null;
            }

            return new Table(chains, common, count ?? (uint)known, known);
        }

        private int EntriesThatFit(uint count) => Chains.Take(Known).Sum(c => c.Entries.Count(e => c.Has(e.Hash, count)));
    }

    /// <summary>A chain of a table.</summary>
    /// <param name="Place">Its place in the table.</param>
    /// <param name="Entries">Its entries.</param>
    /// <param name="End">What the last one has in place of the next one.</param>
    /// <param name="IsCut">Whether the dump lacks what <paramref name="End"/> leads to, or the start of the chain. The library refuses to go on there.</param>
    private sealed record Chain(ulong Place, List<Entry> Entries, ulong End, bool IsCut)
    {
        public bool HasItsEnd => IsEnd(End) && (End & ~Growth) == EndOf(0);

        public ulong EndOf(ulong number) => (Place << PlaceShift) | number;

        /// <summary>Whether an entry with this <paramref name="hash"/> belongs here. Memory that reads as zeros has none.</summary>
        public bool Has(uint hash, uint count) => hash != 0 && count != 0 && (hash % count) + ToFirst == Place;
    }

    /// <summary>An entry of a chain.</summary>
    /// <param name="Address">Where it is.</param>
    /// <param name="Value">The type or method that it stands for; 0 when the dump lost it, and then the library ends the process too.</param>
    /// <param name="Link">Where the address of the next one is.</param>
    /// <param name="Hash">The hash of its name.</param>
    private readonly record struct Entry(ulong Address, ulong Value, ulong Link, uint Hash);
}
