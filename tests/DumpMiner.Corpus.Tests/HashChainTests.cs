// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// Dumps in which a chain of one of the runtime's hash tables ends with the number of another chain, where the runtime's library
/// looks for a type without an end.
/// </summary>
public sealed class HashChainTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static TheoryData<string> Deadlocks => [.. CorpusCase.IdsOf("deadlock").Where(static id => !CorpusCase.Load(id).IsNetFramework)];

    [Theory]
    [MemberData(nameof(Deadlocks))]
    public void The_number_that_a_chain_ended_with_is_known(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using OpenDump dump = corpusCase.Open();
        Dictionary<ulong, ulong> lost = EveryOtherEnd(dump.Runtime);
        Assert.NotEmpty(lost);

        Assert.Empty(HashChains.Ends(dump.Runtime, Cancellation));

        using OpenDump damaged = corpusCase.Open(new WithNumbers(dump.Runtime.DataTarget.DataReader, lost.ToDictionary(static e => e.Key, static e => OfAnother(e.Value))));
        Assert.Equal(lost.OrderBy(static e => e.Key), HashChains.Ends(damaged.Runtime, Cancellation).OrderBy(static e => e.Key));
    }

    /// <summary>Without the numbers that belong there, the analysis does not end.</summary>
    [Theory]
    [MemberData(nameof(Deadlocks))]
    public void The_analysis_is_that_of_the_whole_dump(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is changed in a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        Dictionary<ulong, ulong> lost;
        using (OpenDump dump = corpusCase.Open())
        {
            lost = EveryOtherEnd(dump.Runtime);
        }

        Assert.Equal(Outcomes(static _ => { }), Outcomes(copy =>
        {
            foreach ((ulong address, ulong number) in lost)
            {
                DumpMemory.Write(copy, address, OfAnother(number));
            }
        }));

        string Outcomes(Action<string> change)
        {
            AnalysisReport report = DamagedMemoryTests.Analyze(corpusCase, change);
            return $"{report.Status}: {string.Join(", ", report.Rules.Select(static r => $"{r.RuleId} {r.Outcome} {r.ReasonCode}"))}";
        }
    }

    // The number of a chain far behind, in a table that has grown as often as the number can tell.
    private static ulong OfAnother(ulong number) => (number + (1UL << 20)) | 0x3F;

    /// <summary>
    /// Where every other chain of a module's tables ends, with the number there. The module leads to each table, which starts with
    /// the module. Its third pointer leads to how many chains there are; two words further is what the numbers are made of, and
    /// then each chain starts. An entry has one word, or two in the table of names, and then the next entry, or the number.
    /// </summary>
    private static Dictionary<ulong, ulong> EveryOtherEnd(ClrRuntime runtime)
    {
        const int Word = sizeof(ulong);
        IDataReader memory = runtime.DataTarget.DataReader;
        Dictionary<ulong, ulong> ends = [];
        foreach (ClrModule module in runtime.EnumerateModules())
        {
            for (ulong at = module.Address; at < module.Address + (128 * Word); at += Word)
            {
                if (!memory.ReadPointer(at, out ulong table) || !memory.ReadPointer(table, out ulong owner) || owner != module.Address)
                {
                    continue;
                }

                ulong chains = memory.ReadPointer(table + (2 * Word));
                ulong first = memory.ReadPointer(chains + (2 * Word));
                ulong count = memory.ReadPointer(chains);
                if (first is not (< 64 and > 0) || count > 100_000)
                {
                    continue;
                }

                foreach (ulong words in (ReadOnlySpan<ulong>)[1, 2])
                {
                    var ofTable = new Dictionary<ulong, ulong>();
                    for (ulong chain = 3; chain < count + 3; chain += 2)
                    {
                        ulong end = chains + (chain * Word);
                        ulong number = memory.ReadPointer(end);
                        for (int entries = 0; number % 2 == 0 && number != 0 && entries < 100; entries++)
                        {
                            end = number + (words * Word);
                            number = memory.ReadPointer(end);
                        }

                        if (number == (chain << 6) + first)
                        {
                            ofTable[end] = number;
                        }
                    }

                    // Taken for entries of the other kind, few chains end as they should.
                    if ((ulong)ofTable.Count == (count + 1) / 2)
                    {
                        foreach ((ulong end, ulong number) in ofTable)
                        {
                            ends[end] = number;
                        }
                    }
                }
            }
        }

        return ends;
    }

    /// <summary>A dump with other numbers in some places.</summary>
    private sealed class WithNumbers(IDataReader dump, IReadOnlyDictionary<ulong, ulong> numbers) : IDataReader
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

        public bool ReadPointer(ulong address, out ulong value) => numbers.TryGetValue(address, out value) || dump.ReadPointer(address, out value);

        public ulong ReadPointer(ulong address) => ReadPointer(address, out ulong value) ? value : 0;
    }
}
