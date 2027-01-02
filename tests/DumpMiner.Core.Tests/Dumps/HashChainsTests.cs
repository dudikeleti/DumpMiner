// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Dumps;
using DumpMiner.Tests.TestSupport;

namespace DumpMiner.Tests.Dumps;

/// <summary>Hash tables of a module that have only one entry, which alone tells of which kind the entries of the table are.</summary>
public sealed class HashChainsTests
{
    private const ulong Module = 0x7F00_0000_1000, Head = 0x7F00_0000_2000, Table = 0x7F00_0000_3000, Entry = 0x7F00_0000_4000, Type = 0x7F00_0000_5000;
    private const ulong Count = 23, Number = 1, FirstChain = 3;

    // An entry has the type, in the table of names one pointer more, and then the next entry and the hash. Behind it can be anything.
    public static TheoryData<int, ulong, uint, ulong, ulong> Ends
    {
        get
        {
            var ends = new TheoryData<int, ulong, uint, ulong, ulong>();
            foreach (int pointers in (ReadOnlySpan<int>)[1, 2])
            {
                foreach (uint hash in (ReadOnlySpan<uint>)[0x9692_A9E0, 0x9692_A9E1, 0x2530_A9E4])
                {
                    ulong chain = hash % Count;
                    foreach (ulong end in (ReadOnlySpan<ulong>)[0, 0x10_00FF, Entry])
                    {
                        // Zeros, a hash that leads to the same chain, and an address.
                        foreach (ulong behind in (ReadOnlySpan<ulong>)[0, chain + (Count * 1000), Type])
                        {
                            ends.Add(pointers, chain, hash, end, behind);
                        }
                    }
                }
            }

            return ends;
        }
    }

    [Theory]
    [MemberData(nameof(Ends))]
    public void The_lost_end_of_the_only_entry_s_chain_is_known(int pointers, ulong chain, uint hash, ulong end, ulong behind)
    {
        ulong link = Entry + ((ulong)pointers * sizeof(ulong));

        IReadOnlyDictionary<ulong, ulong> repairs = Repairs(pointers, chain, hash, end, behind);

        Assert.Equal([KeyValuePair.Create(link, EndOf(chain))], repairs);
    }

    [Theory]
    [MemberData(nameof(Ends))]
    public void Nothing_is_changed_where_the_end_is_there(int pointers, ulong chain, uint hash, ulong end, ulong behind)
    {
        Assert.NotEqual(EndOf(chain), end);

        Assert.Empty(Repairs(pointers, chain, hash, EndOf(chain), behind));
    }

    private static ulong EndOf(ulong chain) => ((chain + FirstChain) << 6) | Number;

    private static SortedDictionary<ulong, ulong> Repairs(int pointers, ulong chain, uint hash, ulong end, ulong behind)
    {
        ulong[] table = [Count, 0, Number, .. Enumerable.Range(0, (int)Count).Select(i => (ulong)i == chain ? Entry : EndOf((ulong)i)), .. new ulong[20]];
        ulong[] entry = [Type, .. new ulong[pointers - 1], end, hash, behind, behind, behind];
        var memory = new RangeMemory(new()
        {
            [Module] = Bytes([Module, Head, .. new ulong[200]]),
            [Head] = Bytes([Module, 0, Table]),
            [Table] = Bytes(table),
            [Entry] = Bytes(entry),
        });
        var repairs = new SortedDictionary<ulong, ulong>();
        HashChains.Repair(memory, Module, static type => type == Type, repairs);
        return repairs;

        static byte[] Bytes(ulong[] words) => MemoryMarshal.AsBytes<ulong>(words).ToArray();
    }
}
