// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// Reads the header of each specimen of the object-headers scenario, one object in each state a header can be in, and
/// checks it against what the scenario did to the object.
/// </summary>
public sealed class ObjectHeaderStateTests
{
    private const string Scenario = "object-headers";

    public static TheoryData<string> Cases()
    {
        var data = new TheoryData<string>();
        foreach (string id in CorpusCase.IdsOf(Scenario))
        {
            data.Add(id);
        }

        if (data.Count == 0)
        {
            data.Add(Scenario);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_header_holds_what_the_scenario_put_there(string id)
    {
        Assert.SkipWhen(id == Scenario, $"No {Scenario} case: set {CorpusCase.EnvironmentVariable} to a corpus that has one.");
        var corpusCase = CorpusCase.Load(id);
        JsonObject facts = corpusCase.Facts;
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrObject shelf = Assert.Single(session.Runtime!.Heap.EnumerateObjects(), o => o.Type?.DisplayName == facts["shelfType"]!.GetValue<string>());
        ObjectHeader Header(string field) =>
            ObjectReport.Read(session, shelf.ReadObjectField(field).Address, new ObjectOptions(), TestContext.Current.CancellationToken).Header!;
        int Thread(string name) => facts[name]!.GetValue<int>();
        int HashCode(string field) => facts["hashCodes"]![shelf.ReadObjectField(field).Type!.DisplayName!]!.GetValue<int>();
        bool framework = corpusCase.IsNetFramework;

        ObjectHeader untouched = Header("Untouched");
        Assert.Equal(("0x00000000", HeaderContent.Empty), (untouched.Value, untouched.Content));
        Assert.Null(untouched.Monitor);
        Assert.Null(untouched.SyncBlock);

        ObjectHeader hashed = Header("Hashed");
        Assert.Equal<(HeaderContent, int?, bool)>((HeaderContent.HashCode, HashCode("Hashed"), true), (hashed.Content, hashed.HashCode, hashed.HashCodeKnown));

        ObjectHeader thin = Header("ThinLocked");
        Assert.Equal(HeaderContent.ThinLock, thin.Content);
        Assert.Equal<(int?, int)>((Thread("clerk"), facts["thinLockAcquisitions"]!.GetValue<int>()), (thin.Monitor!.OwnerThreadId, thin.Monitor.Acquisitions));
        Assert.Null(thin.SyncBlock);

        // Taking the hash code first left no room in the header for the lock: the runtime moved both into a sync block,
        // which keeps the hash code where DumpMiner can read it (not on .NET Framework).
        ObjectHeader hashedThenLocked = Header("HashedThenLocked");
        int acquisitions = facts["hashedThenLockedAcquisitions"]!.GetValue<int>();
        Assert.Equal(HeaderContent.SyncBlock, hashedThenLocked.Content);
        Assert.Equal<(int?, int)>((Thread("clerk"), acquisitions), (hashedThenLocked.Monitor!.OwnerThreadId, hashedThenLocked.Monitor.Acquisitions));
        Assert.Equal<(int?, bool)>((framework ? null : HashCode("HashedThenLocked"), !framework), (hashedThenLocked.HashCode, hashedThenLocked.HashCodeKnown));
        SyncBlockEntry entry = OwnEntry(hashedThenLocked, shelf.ReadObjectField("HashedThenLocked"));
        Assert.Equal<(bool, int, int?)>((true, acquisitions, Thread("clerk")), (entry.Held, entry.Recursion, entry.Owner?.Thread?.ManagedThreadId));
        Assert.Equal(hashedThenLocked.HashCodeKnown, entry.HashCodeKnown);
        Assert.Equal(hashedThenLocked.HashCode, entry.HashCode);

        // One thread holds the contended object and one waits to take it. On .NET Framework ClrMD reads the table, and it
        // does not count the threads waiting to take a lock.
        ObjectHeader contended = Header("Contended");
        Assert.Equal(Thread("holder"), contended.Monitor!.OwnerThreadId);
        entry = OwnEntry(contended, shelf.ReadObjectField("Contended"));
        Assert.Equal<(bool, int?, int?)>((true, Thread("holder"), framework ? null : 1), (entry.Held, entry.Owner?.Thread?.ManagedThreadId, entry.Waiting));

        // The sleeper let go of the waited object in Monitor.Wait: no thread holds it, and one waits to be pulsed. The
        // sync block names that thread on .NET 8 to 10; .NET 11 counts it in the Lock's condition, which names no thread.
        ObjectHeader waited = Header("Waited");
        Assert.Null(waited.Monitor);
        entry = OwnEntry(waited, shelf.ReadObjectField("Waited"));
        Assert.Equal<(bool, int?)>((false, framework ? null : 0), (entry.Held, entry.Waiting));
        if (framework)
        {
            Assert.True(entry.Pulsable is null or 1, $"{entry.Pulsable} threads in Monitor.Wait");
        }
        else
        {
            Assert.Equal(1, entry.Pulsable);
            Assert.Equal(
                corpusCase.RuntimeMajorVersion >= 11 ? null : [Thread("sleeper")],
                entry.PulsableThreads?.Select(t => t.Thread?.ManagedThreadId));
        }

        Assert.True(Header("Suppressed").FinalizerSuppressed);

        // .NET Framework notes in bits 31-30 of a string's header what it found in its characters, once asked; later
        // runtimes keep no note, and a string's bit 30 is never the finalizer flag.
        (string Field, StringCharsState State)[] strings =
            [("NotExamined", StringCharsState.Undetermined), ("Ascii", StringCharsState.FastOps), ("HighChars", StringCharsState.HighChars), ("SpecialSort", StringCharsState.SpecialSort)];
        foreach ((string field, StringCharsState state) in strings)
        {
            ObjectHeader header = Header(field);
            Assert.Equal<(StringCharsState?, bool)>((framework ? state : null, false), (header.StringChars, header.FinalizerSuppressed));
        }

        // The entry each header names is the one the sync block table lists at that index.
        SyncBlockTable table = SyncBlockTable.Read(session);
        foreach (string field in (string[])["HashedThenLocked", "Contended", "Waited"])
        {
            SyncBlockEntry named = Header(field).SyncBlock!;
            SyncBlockEntry listed = Assert.Single(table.Entries, e => e.Index == named.Index);
            Assert.Equal(Json(listed), Json(named));
        }
    }

    // The sync block entry a header names, which belongs to the object.
    private static SyncBlockEntry OwnEntry(ObjectHeader header, ClrObject obj)
    {
        SyncBlockEntry entry = Assert.IsType<SyncBlockEntry>(header.SyncBlock);
        Assert.Equal((header.SyncBlockIndex, false), (entry.Index, entry.Free));
        Assert.Equal(Hex.Address(obj.Address), entry.Target!.Address);
        return entry;
    }

    private static string Json(SyncBlockEntry entry) => JsonSerializer.Serialize(entry, AnalysisJsonContext.Default.SyncBlockEntry);
}
