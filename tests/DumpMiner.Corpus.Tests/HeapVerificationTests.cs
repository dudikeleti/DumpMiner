// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The heap check of every corpus dump, with the sync block table read through the runtime's data access library and
/// through its data descriptor, the way left where the library answers no sync block.
/// </summary>
public sealed class HeapVerificationTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_heap_check_finds_the_same_whichever_way_the_sync_block_table_was_read(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipWhen(corpusCase.IsNetFramework, ".NET Framework publishes no data descriptor.");
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        SyncBlockTable library = SyncBlockTable.Read(session);
        SyncBlockTable descriptor = SyncBlockTable.Read(session, throughLibrary: false);
        Assert.SkipUnless(
            library.Source == SyncBlockSource.DataAccessLibrary && descriptor.Source == SyncBlockSource.DataDescriptor,
            $"{id}: the table is read through {library.Source} and {descriptor.Source}; both ways are needed to compare them.");

        HeapVerificationReport byLibrary = HeapVerification.Take(session, library, TestContext.Current.CancellationToken).Report(new HeapVerificationOptions { Top = 0 });
        HeapVerificationReport byDescriptor = HeapVerification.Take(session, descriptor, TestContext.Current.CancellationToken).Report(new HeapVerificationOptions { Top = 0 });

        // The two tables hold the same objects at the same indexes, so each header is checked against the same entry.
        Assert.Equal(library.ObjectAt.OrderBy(e => e.Key), descriptor.ObjectAt.OrderBy(e => e.Key));
        Assert.Equal((byLibrary.Objects, byLibrary.SyncBlocks), (byDescriptor.Objects, byDescriptor.SyncBlocks));
        Assert.Equal(byLibrary.Corruptions!.Items, byDescriptor.Corruptions!.Items);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_sync_block_table_read_through_the_data_descriptor_holds_what_the_library_reads(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipWhen(corpusCase.IsNetFramework, ".NET Framework publishes no data descriptor.");
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        SyncBlockReport library = SyncBlockTable.Read(session).Report(new SyncBlockOptions { Top = 0 });
        SyncBlockReport descriptor = SyncBlockTable.Read(session, throughLibrary: false).Report(new SyncBlockOptions { Top = 0 });
        Assert.SkipUnless(
            library.Source == SyncBlockSource.DataAccessLibrary && descriptor.Source == SyncBlockSource.DataDescriptor,
            $"{id}: the table is read through {library.Source} and {descriptor.Source}; both ways are needed to compare them.");

        // The descriptor lists the entries that hold an object, and does not describe a sync block's own counts.
        Assert.Equal(
            library.Entries!.Items.Where(e => !e.Free && e.Target is not null).Select(e => (e.Index, e.Target!.Address, e.Held, e.Owner?.Thread?.ManagedThreadId, e.Recursion, e.Waiting, e.Lock)),
            descriptor.Entries!.Items.Select(e => (e.Index, e.Target!.Address, e.Held, e.Owner?.Thread?.ManagedThreadId, e.Recursion, e.Waiting, e.Lock)));
        Assert.Equal(library.Held, descriptor.Held);
    }

    // The statement run of batch-in-progress holds the printer's lock, and a set took the printer's hash code meanwhile:
    // the runtime made the printer a sync block, which keeps the run's thin lock while no thread needs a Lock.
    [Theory]
    [InlineData("batch-in-progress.net10.0")]
    [InlineData("batch-in-progress.net11.0")]
    public void A_monitor_held_in_a_sync_block_without_a_lock_names_its_owner_whichever_way_the_table_was_read(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        int run = corpusCase.Facts["thread"]!["managedThreadId"]!.GetValue<int>();
        string printerType = corpusCase.Facts["printerType"]!.GetValue<string>();
        ulong printer = session.Runtime!.Heap.EnumerateObjects().Single(o => o.Type?.DisplayName == printerType).Address;

        // The library answers no sync block on macOS from .NET 11, where both reads go through the data descriptor.
        SyncBlockTable[] tables = [SyncBlockTable.Read(session), SyncBlockTable.Read(session, throughLibrary: false)];
        Assert.Equal(id.EndsWith("net11.0", StringComparison.Ordinal) ? SyncBlockSource.DataDescriptor : SyncBlockSource.ClrMD, tables[1].Source);
        foreach (SyncBlockTable table in tables)
        {
            SyncBlockEntry entry = table.Entries.Single(e => table.ObjectAt.GetValueOrDefault(e.Index) == printer);
            Assert.True(entry.Held, $"{table.Source}: the printer's monitor is not held");
            Assert.Equal<(int, int?)>((1, run), (entry.Recursion, entry.Owner?.Thread?.ManagedThreadId));
            Assert.Null(entry.Lock);
            Assert.Equal(table.Source == SyncBlockSource.ClrMD ? null : (int?)0, entry.Waiting);
        }

        ObjectMonitor monitor = Assert.IsType<ObjectMonitor>(ObjectReport.Read(session, printer, new ObjectOptions(), TestContext.Current.CancellationToken).Header!.Monitor);
        Assert.Equal<(int?, int, string?)>((run, 1, null), (monitor.Owner?.ManagedThreadId, monitor.Acquisitions, monitor.Lock));
    }
}
