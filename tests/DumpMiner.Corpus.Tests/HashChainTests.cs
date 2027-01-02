// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// Dumps that damaged the runtime's hash tables of types, where the runtime's library looks for a type without an end, or ends the
/// process.
/// </summary>
public sealed class HashChainTests
{
    private const int KindsOfDamage = 6;
    private const int Word = sizeof(ulong);
    private const ulong FirstChain = 3;
    private const string Longer = "a greater length";
    private const ulong Nowhere = 1UL << 40;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static TheoryData<string> Deadlocks => [.. CorpusCase.IdsOf("deadlock").Where(static id => !CorpusCase.Load(id).IsNetFramework)];

    [Theory]
    [MemberData(nameof(Deadlocks))]
    public void What_a_table_lost_is_known(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using OpenDump dump = corpusCase.Open();
        Assert.Null(LibraryRepairs.Find(dump.Runtime, Cancellation));
        List<Table> tables = Tables(dump.Runtime);

        // Each table with each damage.
        foreach (int first in Enumerable.Range(0, KindsOfDamage))
        {
            List<Loss> losses = Losses(dump.Runtime, tables, first);
            Assert.NotEmpty(losses);

            // What lies behind a table looks like another chain then, whose entries a small dump would lack.
            Dictionary<ulong, ulong> there = losses.ToDictionary(static l => l.Address, static l => l.Value);
            foreach (ulong behind in losses.Where(static l => l.What == Longer).Select(static l => l.Address + ((l.Repair.Value + 3) * sizeof(ulong))).Where(a => !tables.Exists(t => t.Address == a)))
            {
                there.TryAdd(behind, Nowhere);
            }

            using OpenDump damaged = corpusCase.Open(new WithPointers(dump.Runtime.DataTarget.DataReader, there));
            IReadOnlyDictionary<ulong, ulong> repairs = Assert.IsType<LibraryRepairs>(LibraryRepairs.Find(damaged.Runtime, Cancellation)).Values;

            Assert.All(losses, l => Assert.Equal((l.What, l.Repair.Value), (l.What, repairs.GetValueOrDefault(l.Repair.Address))));
            Assert.Equal(losses.Count, repairs.Count);
        }
    }

    /// <summary>
    /// The runtime can put an entry of another table right behind a table. It ends with the number of its own chain, which can be
    /// the one that a further chain of the first table would have. Taken for one, what comes after it was read as chains too.
    /// </summary>
    [Theory]
    [MemberData(nameof(Deadlocks))]
    public void A_table_ends_where_it_says(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using OpenDump dump = corpusCase.Open();
        List<Table> tables = Tables(dump.Runtime);
        HashSet<ulong> ofTables = [.. tables.SelectMany(static t => t.Links).SelectMany(static l => l)];
        foreach (ulong behind in (ReadOnlySpan<ulong>)[0, 1])
        {
            var there = tables.Select(t => (Table: t, Chain: FirstChain + t.Count + behind))
                .ToDictionary(static c => c.Table.Address + (c.Chain * Word), static c => (c.Chain << 6) + c.Table.Number);
            Assert.NotEmpty(there.Keys.Except(ofTables));
            using OpenDump other = corpusCase.Open(new WithPointers(dump.Runtime.DataTarget.DataReader, there.Where(t => !ofTables.Contains(t.Key)).ToDictionary()));

            Assert.Null(LibraryRepairs.Find(other.Runtime, Cancellation));
        }
    }

    /// <summary>Without what belongs there, the analysis does not end, or the process does.</summary>
    [Theory]
    [MemberData(nameof(Deadlocks))]
    public void The_analysis_is_that_of_the_whole_dump(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is changed in a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        List<Loss> losses;
        using (OpenDump dump = corpusCase.Open())
        {
            losses = Losses(dump.Runtime, Tables(dump.Runtime));
        }

        Assert.Equal(Outcomes(static _ => { }), Outcomes(copy =>
        {
            foreach (Loss loss in losses)
            {
                DumpMemory.Write(copy, loss.Address, loss.Value);
            }
        }));

        string Outcomes(Action<string> change)
        {
            AnalysisReport report = DamagedMemoryTests.Analyze(corpusCase, change);
            return $"{report.Status}: {string.Join(", ", report.Rules.Select(static r => $"{r.RuleId} {r.Outcome} {r.ReasonCode}"))}";
        }
    }

    /// <summary>What is wrong in a damaged dump, and what has to be read for it.</summary>
    private sealed record Loss(string What, ulong Address, ulong Value, (ulong Address, ulong Value) Repair)
    {
        /// <summary>Another <paramref name="value"/> in place of the <paramref name="right"/> one.</summary>
        public Loss(string what, ulong address, ulong right, ulong value)
            : this(what, address, value, (address, right))
        {
        }
    }

    /// <summary>A table.</summary>
    /// <param name="Address">Where it says how many chains there are, then the table that takes this one's place, what the numbers are made of, and where each chain starts.</param>
    /// <param name="Count">How many chains there are.</param>
    /// <param name="Number">What the numbers are made of.</param>
    /// <param name="Links">Where each chain has the address of its first entry, of each later one, and its end.</param>
    private sealed record Table(ulong Address, ulong Count, ulong Number, List<List<ulong>> Links);

    /// <summary>
    /// The tables of each module. The module leads to each, which starts with the module, and its third pointer to the chains. An
    /// entry has one word, or two in the table of names, and then the next entry, or the number of the chain.
    /// </summary>
    private static List<Table> Tables(ClrRuntime runtime)
    {
        IDataReader memory = runtime.DataTarget.DataReader;
        List<Table> tables = [];
        foreach (ClrModule module in runtime.EnumerateModules())
        {
            for (ulong at = module.Address; at < module.Address + (128 * Word); at += Word)
            {
                if (!memory.ReadPointer(at, out ulong table) || !memory.ReadPointer(table, out ulong owner) || owner != module.Address)
                {
                    continue;
                }

                ulong chains = memory.ReadPointer(table + (2 * Word));
                ulong number = memory.ReadPointer(chains + (2 * Word));
                ulong count = memory.ReadPointer(chains);
                if (number is < 64 and > 0 && count < 100_000 && (ChainsOf(1) ?? ChainsOf(2)) is { } links && !tables.Exists(t => t.Address == chains))
                {
                    tables.Add(new Table(chains, count, number, links));
                }

                // Null when a chain doesn't end as it should, since the entries are of the other kind.
                List<List<ulong>>? ChainsOf(ulong words)
                {
                    List<List<ulong>> all = [];
                    for (ulong chain = FirstChain; chain < count + FirstChain; chain++)
                    {
                        List<ulong> links = [chains + (chain * Word)];
                        while (memory.ReadPointer(links[^1]) is not 0 and var entry && entry % 2 == 0 && links.Count < 100)
                        {
                            links.Add(entry + (words * Word));
                        }

                        if (memory.ReadPointer(links[^1]) != (chain << 6) + number)
                        {
                            return null;
                        }

                        all.Add(links);
                    }

                    return all;
                }
            }
        }

        return tables;
    }

    /// <summary>Something else for each of the <paramref name="tables"/>, and for some of its chains.</summary>
    private static List<Loss> Losses(ClrRuntime runtime, List<Table> tables, int first = 0)
    {
        IDataReader memory = runtime.DataTarget.DataReader;
        List<Loss> losses = [];
        for (int i = 0; i < tables.Count; i++)
        {
            (ulong chains, ulong count, ulong number, List<List<ulong>> links) = tables[i];
            losses.Add(((first + i) % KindsOfDamage) switch
            {
                0 => new("no length", chains, count, 0),
                1 => new(Longer, chains, count, (count * 16) + 5),
                2 => new("a smaller length", chains, count, count / 2),
                3 => new("another number", chains + (2 * Word), number, 0),
                4 => new("a next table that is none", chains + Word, 0, links.First(static l => l.Count > 0)[0]),
                _ => new("itself as the next table", chains + Word, 0, chains),
            });
            losses.AddRange(links.SkipLast(1).Select(OfChain).OfType<Loss>());
        }

        return losses;

        Loss? OfChain(List<ulong> links, int chain)
        {
            ulong end = memory.ReadPointer(links[^1]);
            return (chain % 16) switch
            {
                0 => new("the end of another chain", links[^1], end, (end + (1UL << 20)) | 0x3F),
                4 => new("no end", links[^1], end, 0),
                8 when links.Count > 1 => new("the chain once more", links[^1], end, memory.ReadPointer(links[0])),
                12 when links.Count > 1 => new("an entry without a type", memory.ReadPointer(links[0]), 0, (links[0], memory.ReadPointer(links[1]))),
                _ => null,
            };
        }
    }

    /// <summary>A dump with other values in some places.</summary>
    private sealed class WithPointers(IDataReader dump, IReadOnlyDictionary<ulong, ulong> pointers) : IDataReader
    {
        public string DisplayName => dump.DisplayName;

        public bool IsThreadSafe => dump.IsThreadSafe;

        public OSPlatform TargetPlatform => dump.TargetPlatform;

        public Architecture Architecture => dump.Architecture;

        public int ProcessId => dump.ProcessId;

        public int PointerSize => dump.PointerSize;

        public IEnumerable<ModuleInfo> EnumerateModules() => dump.EnumerateModules();

        public bool GetThreadContext(uint threadID, uint contextFlags, Span<byte> context) => dump.GetThreadContext(threadID, contextFlags, context);

        public void FlushCachedData() => dump.FlushCachedData();

        public int Read(ulong address, Span<byte> buffer) => dump.Read(address, buffer);

        public bool Read<T>(ulong address, out T value)
            where T : unmanaged => dump.Read(address, out value);

        public T Read<T>(ulong address)
            where T : unmanaged => dump.Read<T>(address);

        public bool ReadPointer(ulong address, out ulong value) => pointers.TryGetValue(address, out value) || dump.ReadPointer(address, out value);

        public ulong ReadPointer(ulong address) => ReadPointer(address, out ulong value) ? value : 0;
    }
}
