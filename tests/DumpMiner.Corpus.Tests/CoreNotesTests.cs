// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>Checks that nothing is read near address 0, where a process has no memory, and that the rest of it is still read.</summary>
public sealed class CoreNotesTests
{
    private const int PageSize = 0x1000;
    private const ulong NullPage = 0x10000;

    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Nothing_is_read_through_a_null_reference(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        IDataReader memory = session.Runtime!.DataTarget.DataReader;
        for (ulong address = 0; address < NullPage; address += PageSize)
        {
            Assert.False(memory.Read(address + sizeof(ulong), out byte _), $"Something is read at 0x{address + sizeof(ulong):x}.");
        }

        // ClrMD's reader that maps no memory takes only what is memory for it.
        using DataTarget plain = MachOThreadStates.LoadDump(corpusCase.DumpPath, new DataTargetOptions { UseLockFreeMemoryMapReader = false });
        byte[] expected = new byte[PageSize], actual = new byte[PageSize];
        foreach (ulong start in session.Runtime.Heap.Segments.Select(static s => s.Start).Concat(plain.EnumerateModules().Select(static m => m.ImageBase)))
        {
            int length = plain.DataReader.Read(start, expected);
            Assert.Equal(length, memory.Read(start, actual));
            Assert.True(expected.AsSpan(0, length).SequenceEqual(actual.AsSpan(0, length)), $"0x{start:x} differs.");
        }
    }
}
