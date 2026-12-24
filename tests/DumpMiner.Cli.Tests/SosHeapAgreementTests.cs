// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.Cli;

/// <summary>
/// The heap statistics of <c>types</c> and <c>objects</c>, the duplicate strings of <c>strings</c>, the sync block table
/// of <c>sync-blocks</c>, the checks of <c>verify-heap</c> and the records of <c>out-of-memory</c> are what SOS's
/// <c>dumpheap -stat</c>, <c>dumpgen</c>, <c>dumpheap -mt</c>, <c>dumpheap -strings</c>, <c>syncblk -all</c>,
/// <c>verifyheap</c> and <c>analyzeoom</c> print for corpus dumps of .NET 10 and 11, and for copies of them with
/// corrupted objects.
/// </summary>
public sealed partial class SosAgreementTests
{
    // Scenarios whose heaps hold what these commands report: monitors held and waited for, a System.Threading.Lock, a
    // finalizer blocked on a lock, an out-of-memory failure, and growing collections of objects and strings.
    private static readonly string[] HeapScenarios = ["deadlock", "busy-lock", "threading-lock-deadlock", "finalizer-lock-wait", "loh-fragmentation-oom", "event-handler-leak"];

    // dumpgen's names of the parts of the heap, as types --generation names them.
    private static readonly (string Sos, string DumpMiner)[] Generations = [("gen0", "gen0"), ("gen1", "gen1"), ("gen2", "gen2"), ("loh", "large"), ("poh", "pinned"), ("foh", "frozen")];

    // The method tables of this many types, those with the most objects, are listed with dumpheap -mt.
    private const int MaxMethodTables = 4;

    public static TheoryData<string> HeapCases() => Cases(HeapScenarios);

    // The heap scenarios, and object-headers: an object in each state a sync block can be in (held, waited for, waited on
    // in Monitor.Wait, holding a hash code).
    public static TheoryData<string> SyncBlockCases() => Cases([.. HeapScenarios, "object-headers"]);

    private static TheoryData<string> Cases(string[] scenarios)
    {
        var data = new TheoryData<string>();
        if (Environment.GetEnvironmentVariable("DUMPMINER_CORPUS") is { Length: > 0 } root && Directory.Exists(root))
        {
            IEnumerable<string> cases =
                from scenario in scenarios
                from runtime in (string[])["net10.0", "net11.0"]
                where File.Exists(Path.Combine(root, $"{scenario}.{runtime}", "dump.dmp"))
                select $"{scenario}.{runtime}";
            foreach (string id in CorpusPart.Of(cases))
            {
                data.Add(id);
            }
        }

        if (data.Count == 0)
        {
            data.Add("(no corpus)");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(HeapCases))]
    public void Types_count_what_dumpheap_and_dumpgen_print(string id)
    {
        (string sos, string dump, _, string runtimeDirectory) = SosCase(id);
        using var walkable = new WalkableDump(dump);

        TypeReport all = walkable.WithFillers(Read(AnalysisJsonContext.Default.TypeReport, "types", dump, "--offline", "--liveness", "all", "--by-method-table", "--top", "0"));
        TypeReport live = Read(AnalysisJsonContext.Default.TypeReport, "types", dump, "--offline", "--by-method-table", "--top", "0");
        TypeReport[] parts = [.. Generations.Select(g => Read(AnalysisJsonContext.Default.TypeReport, "types", dump, "--offline", "--liveness", "all", "--by-method-table", "--generation", g.DumpMiner, "--top", "0"))];
        // Threads allocate in generation 0.
        parts[0] = walkable.WithFillers(parts[0]);
        string[] outputs = Sos(sos, walkable.DumpPath, runtimeDirectory, [
            "dumpheap -stat", "dumpheap -stat -live", .. Generations.Select(g => $"dumpgen {g.Sos}"), "dumpheap -stat -dead", .. Generations.Select(g => $"dumpheap -stat -gen {g.Sos}")]);

        // dumpheap -stat: every object of every method table, and the free space as its Free row; the total adds both.
        AssertSameStatistics(all, outputs[0]);
        (long objects, long bytes) = SosTotal(outputs[0]);
        HeapTally tally = all.AllObjects!;
        Assert.Equal(objects, tally.Live.Count + tally.Dead.Count + tally.Free.Count);
        Assert.Equal(bytes, tally.Live.Bytes + tally.Dead.Bytes + tally.Free.Bytes);

        AssertLiveToBoth(all, outputs[1]);
        Assert.Equal(live.Types!.Items.Sum(t => t.Count), all.Types!.Items.Sum(t => t.Live!.Count));
        Assert.All(all.Types.Items, t => Assert.Equal(t.Count, t.Live!.Count + t.Dead!.Count));

        // dumpheap -stat -dead: the other side of the same difference. Every method table has at most as many dead
        // objects here, and SOS's live and dead add up to all of them.
        Dictionary<ulong, LiveType> allByTable = all.Types.Items.ToDictionary(t => Address(t.MethodTable!));
        (ulong Table, long Count, long Bytes, string Name)[] dead = [.. SosStatistics(outputs[2 + Generations.Length]).Where(r => r.Name != "Free")];
        foreach ((ulong table, long count, long size, string name) in dead)
        {
            LiveType type = allByTable[table];
            Assert.True(type.Dead!.Count <= count && type.Dead.Bytes <= size, $"{name}: SOS {count} dead objects of {size} bytes, DumpMiner {type.Dead.Count} of {type.Dead.Bytes}.");
        }

        Assert.All(allByTable.Values.Where(t => t.Dead!.Count > 0), t => Assert.Contains(dead, r => r.Table == Address(t.MethodTable!)));
        Assert.Equal(tally.Live.Count + tally.Dead.Count, SosStatistics(outputs[1]).Where(r => r.Name != "Free").Sum(r => r.Count) + dead.Sum(r => r.Count));

        // dumpgen and dumpheap -stat -gen: the objects and free space of one part of the heap.
        for (int i = 0; i < Generations.Length; i++)
        {
            AssertSameStatistics(parts[i], outputs[2 + i]);
            AssertSameStatistics(parts[i], outputs[3 + Generations.Length + i]);
            HeapTally part = parts[i].AllObjects!;
            Assert.Equal(SosObjectCount(outputs[2 + i]), part.Live.Count + part.Dead.Count + part.Free.Count);
            // dumpheap prints nothing at all for a part of the heap without objects; dumpgen prints a total of 0.
            string stat = outputs[3 + Generations.Length + i];
            Assert.Equal(TotalLine().IsMatch(stat) ? SosTotal(stat) : (0, 0), (part.Live.Count + part.Dead.Count + part.Free.Count, part.Live.Bytes + part.Dead.Bytes + part.Free.Bytes));
        }
    }

    [Theory]
    [MemberData(nameof(HeapCases))]
    public void Objects_of_a_method_table_are_those_dumpheap_lists(string id)
    {
        (string sos, string dump, _, string runtimeDirectory) = SosCase(id);
        using var walkable = new WalkableDump(dump);

        TypeReport all = Read(AnalysisJsonContext.Default.TypeReport, "types", dump, "--offline", "--liveness", "all", "--by-method-table", "--top", "0");
        string[] tables = [.. all.Types!.Items.OrderByDescending(t => t.Count).ThenBy(t => t.MethodTable, StringComparer.Ordinal).Take(MaxMethodTables).Select(t => t.MethodTable!)];
        ObjectListReport[] lists = [.. tables.Select(t => Read(AnalysisJsonContext.Default.ObjectListReport, "objects", dump, "--offline", "--method-table", t, "--liveness", "all", "--top", "0"))];
        // The part of the heap of each list's first object, to list that part alone.
        (string Sos, string DumpMiner)[] parts = [.. lists.Select(l => Generations.Single(g => g.DumpMiner == AnalysisJsonContext.Wire(l.Objects!.Items[0].Generation!.Value)))];
        ObjectListReport[] inPart = [.. tables.Select((t, i) => Read(AnalysisJsonContext.Default.ObjectListReport, "objects", dump, "--offline", "--method-table", t, "--liveness", "all", "--generation", parts[i].DumpMiner, "--top", "0"))];
        string[] outputs = Sos(sos, walkable.DumpPath, runtimeDirectory, [.. tables.SelectMany((t, i) => (string[])[$"dumpheap -mt {t}", $"dumpheap -mt {t} -live", $"dumpheap -mt {t} -dead", $"dumpheap -mt {t} -gen {parts[i].Sos}"])]);

        for (int i = 0; i < tables.Length; i++)
        {
            Assert.Equal(
                ObjectRows(outputs[4 * i]).Order(),
                lists[i].Objects!.Items.Select(o => (Address(o.Address), o.Size)).Order());
            // Live to SOS is live here, and dead here is dead to SOS; see Types_count_what_dumpheap_and_dumpgen_print.
            Assert.Subset(lists[i].Objects!.Items.Where(o => o.Live == true).Select(o => Address(o.Address)).ToHashSet(), ObjectRows(outputs[(4 * i) + 1]).Select(r => r.Address).ToHashSet());
            Assert.Subset(ObjectRows(outputs[(4 * i) + 2]).Select(r => r.Address).ToHashSet(), lists[i].Objects!.Items.Where(o => o.Live == false).Select(o => Address(o.Address)).ToHashSet());
            Assert.Equal(ObjectRows(outputs[(4 * i) + 3]).Order(), inPart[i].Objects!.Items.Select(o => (Address(o.Address), o.Size)).Order());
            Assert.NotEmpty(inPart[i].Objects!.Items);
        }
    }

    [Theory]
    [MemberData(nameof(HeapCases))]
    public void Duplicate_strings_are_those_dumpheap_strings_counts(string id)
    {
        (string sos, string dump, _, string runtimeDirectory) = SosCase(id);
        using var walkable = new WalkableDump(dump);

        StringReport report = Read(AnalysisJsonContext.Default.StringReport, "strings", dump, "--offline", "--liveness", "all", "--max-length", "4096", "--top", "0");
        string output = Assert.Single(Sos(sos, walkable.DumpPath, runtimeDirectory, ["dumpheap -strings"]));

        // SOS prints one row per value kept more than once, its text cut and with characters it does not print as '.'.
        (long Count, long Bytes, string Text)[] duplicates = [.. SosStrings(output).Where(r => r.Count > 1)];
        Assert.Equal(duplicates.Length, report.Values!.Total);
        foreach ((long count, long bytes, string text) in duplicates)
        {
            var pattern = new Regex("^" + string.Concat(text.Select(c => c == '.' ? "." : Regex.Escape(c.ToString()))), RegexOptions.Singleline);
            Assert.Contains(report.Values.Items, v => v.Count == count && v.Bytes == bytes && pattern.IsMatch(v.Value!));
        }

        Assert.Equal(SosStrings(output).Sum(r => r.Count), report.Strings!.Objects);

        // dumpheap -strings -live and -dead: SOS misses the strings only thread-static fields keep alive, so it counts at
        // most as many live strings and at least as many dead ones, and both add up to all of them.
        StringReport live = Read(AnalysisJsonContext.Default.StringReport, "strings", dump, "--offline", "--max-length", "0", "--top", "1");
        StringReport dead = Read(AnalysisJsonContext.Default.StringReport, "strings", dump, "--offline", "--liveness", "dead", "--max-length", "0", "--top", "1");
        string[] split = Sos(sos, walkable.DumpPath, runtimeDirectory, ["dumpheap -strings -live", "dumpheap -strings -dead"]);
        long sosLive = SosStrings(split[0]).Sum(r => r.Count);
        long sosDead = SosStrings(split[1]).Sum(r => r.Count);
        Assert.InRange(sosLive, 0, live.Strings!.Objects);
        Assert.InRange(sosDead, dead.Strings!.Objects, long.MaxValue);
        Assert.Equal(report.Strings.Objects, sosLive + sosDead);
        Assert.Equal(report.Strings.Objects, live.Strings.Objects + dead.Strings.Objects);
    }

    [Theory]
    [MemberData(nameof(SyncBlockCases))]
    public void Sync_blocks_are_those_syncblk_all_prints(string id)
    {
        (string sos, string dump, _, string runtimeDirectory) = SosCase(id);

        SyncBlockReport report = Read(AnalysisJsonContext.Default.SyncBlockReport, "sync-blocks", dump, "--offline", "--top", "0");
        string output = Assert.Single(Sos(sos, dump, runtimeDirectory, ["syncblk -all"]));

        Assert.Equal(SyncBlockSource.DataAccessLibrary, report.Source);
        Assert.Equal(int.Parse(SyncBlockTotal().Match(output).Groups[1].Value, CultureInfo.InvariantCulture), report.Total);
        Assert.Equal(int.Parse(SyncBlockFree().Match(output).Groups[1].Value, CultureInfo.InvariantCulture), report.Free);
        Match[] rows = [.. SyncBlockAllRow().Matches(output).Cast<Match>()];
        Assert.Equal(rows.Length, report.Entries!.Items.Count(e => !e.Free));
        foreach (Match row in rows)
        {
            SyncBlockEntry entry = Assert.Single(report.Entries.Items, e => e.Index == int.Parse(row.Groups["index"].Value, CultureInfo.InvariantCulture));
            Assert.Equal(Parse(row.Groups["block"].Value), Address(entry.SyncBlock!));
            Assert.Equal(int.Parse(row.Groups["held"].Value, CultureInfo.InvariantCulture), entry.MonitorHeld);
            // The .NET 11 DAC reports a free monitor's recursion as 1 (it adds one to the count even when no thread holds
            // it); DumpMiner says 0 for a monitor no thread holds.
            int recursion = int.Parse(row.Groups["recursion"].Value, CultureInfo.InvariantCulture);
            if (entry.Held)
            {
                Assert.Equal(recursion, entry.Recursion);
            }
            else
            {
                Assert.InRange(recursion, 0, 1);
                Assert.Equal(0, entry.Recursion);
            }

            Assert.Equal(Parse(row.Groups["object"].Value), Address(entry.Target!.Address));
            if (row.Groups["thread"].Success)
            {
                Assert.Equal(Parse(row.Groups["thread"].Value), Address(entry.Owner!.ThreadObject));
                Assert.Equal(Parse(row.Groups["os"].Value), entry.Owner.Thread!.OSThreadId);
            }
            else
            {
                Assert.Null(entry.Owner);
            }
        }
    }

    [Theory]
    [MemberData(nameof(HeapCases))]
    public void The_heap_checks_as_verifyheap_checks_it(string id)
    {
        (string sos, string dump, _, string runtimeDirectory) = SosCase(id);

        HeapVerificationReport report = Read(AnalysisJsonContext.Default.HeapVerificationReport, "verify-heap", dump, "--offline", "--top", "0");
        using var walkable = new WalkableDump(dump);
        string output = Assert.Single(Sos(sos, walkable.DumpPath, runtimeDirectory, ["verifyheap"]));

        Assert.Equal(SosVerified(output), (report.Objects + walkable.Fillers, report.Corruptions!.Total));
        Assert.Equal(0, report.Corruptions.Total);
    }

    [Theory]
    [MemberData(nameof(HeapCases))]
    public void Out_of_memory_records_are_those_analyzeoom_prints(string id)
    {
        (string sos, string dump, _, string runtimeDirectory) = SosCase(id);

        OutOfMemoryReport report = Read(AnalysisJsonContext.Default.OutOfMemoryReport, "out-of-memory", dump, "--offline");
        string output = Assert.Single(Sos(sos, dump, runtimeDirectory, ["analyzeoom"]));

        if (report.Records.Count == 0)
        {
            Assert.Contains("There was no managed OOM due to allocations on the GC heap", output, StringComparison.Ordinal);
            Assert.False(id.StartsWith("loh-fragmentation-oom", StringComparison.Ordinal), "The scenario fails an allocation for lack of memory.");
            return;
        }

        foreach (OutOfMemoryRecord record in report.Records)
        {
            Assert.Contains(SosReason[record.Reason], output, StringComparison.Ordinal);
            // SOS prints the commit space the GC saw only under a failure to get memory; the record keeps it either way.
            Assert.Equal(record.Failure == OomFailure.None, record.LargeObjectHeap is null);
            if (record.Failure != OomFailure.None)
            {
                Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"Details: {(record.LargeObjectHeap == true ? "LOH" : "SOH")} {SosMemoryFailure[record.Failure]} {record.FailureBytes:N0} bytes"), output, StringComparison.Ordinal);
                Assert.Equal(
                    record.AvailableCommitMegabytes != 0,
                    output.Contains(string.Create(CultureInfo.InvariantCulture, $"on GC entry available commit space was {record.AvailableCommitMegabytes:N0} MB"), StringComparison.Ordinal));
            }
        }

        Assert.Equal(report.Heaps > 1, output.Contains("---------Heap", StringComparison.Ordinal));
    }

    // A reference overwritten with the address of no object, a method table overwritten, and a header's sync block index
    // changed, cleared and zeroed: each found where verifyheap finds it, of the same kind and at the same offset.
    [Theory]
    [InlineData("deadlock.net10.0")]
    [InlineData("deadlock.net11.0")]
    public void Corruptions_are_those_verifyheap_finds(string id)
    {
        (string sos, string dump, _, string runtimeDirectory) = SosCase(id);
        SyncBlockReport table = Read(AnalysisJsonContext.Default.SyncBlockReport, "sync-blocks", dump, "--offline", "--top", "0");
        SyncBlockEntry entry = table.Entries!.Items.First(e => e is { Held: true, Target: not null });
        ulong target = Address(entry.Target!.Address);
        ObjectReport obj = Read(AnalysisJsonContext.Default.ObjectReport, "object", dump, entry.Target.Address, "--offline");
        ObjectField reference = obj.Fields!.First(f => f.ObjectType is not null && f.Offset > 0);
        ulong headerSlot = target - sizeof(ulong);
        uint header = (uint)entry.Index | 0x08000000;

        (string Name, ulong Address, ulong Value)[] damages =
        [
            ("a reference into the middle of an object", target + (ulong)reference.Offset, target + sizeof(ulong)),
            ("a method table of no type", target, Address(obj.MethodTable!) - 0x58),
            ("another sync block index", headerSlot, (ulong)(header + 1) << 32),
            ("no sync block index", headerSlot, 0),
            ("sync block index 0", headerSlot, (ulong)0x08000000 << 32),
        ];
        using var walkable = new WalkableDump(dump);
        string folder = Directory.CreateTempSubdirectory("dumpminer-corrupt-").FullName;
        try
        {
            foreach ((string name, ulong address, ulong value) in damages)
            {
                string copy = Path.Combine(folder, "dump.dmp");
                File.Copy(walkable.DumpPath, copy, overwrite: true);
                WriteToDump(copy, address, value);

                HeapVerificationReport report = Read(AnalysisJsonContext.Default.HeapVerificationReport, "verify-heap", copy, "--offline", "--top", "0");
                string output = Assert.Single(Sos(sos, copy, runtimeDirectory, ["verifyheap"]));

                Assert.Equal(SosVerified(output), (report.Objects + walkable.Fillers, report.Corruptions!.Total));
                Assert.True(report.Corruptions.Total > 0, name);
                Assert.Equal(
                    SosCorruptions(output).Order(),
                    report.Corruptions.Items.Select(c => (Address(c.Address), SosKind(c.Kind), AtOffset(c))).Order());
                Assert.True(address != target + (ulong)reference.Offset || report.Corruptions.Items.Any(c => Address(c.Address) == target && c.Offset == reference.Offset && Address(c.Value!) == value), name);
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static readonly Dictionary<OomReason, string> SosReason = new()
    {
        [OomReason.Budget] = "OOM was due to an internal .Net error, likely a bug in the GC",
        [OomReason.CantCommit] = "Didn't have enough memory to commit",
        [OomReason.CantReserve] = "OOM was due to an internal .Net error, likely a bug in the GC",
        [OomReason.LargeObjectSegment] = "Didn't have enough memory to allocate an LOH segment",
        [OomReason.LowMemory] = "Low on memory during GC",
        [OomReason.UnproductiveFullGC] = "Could not do a full GC",
    };

    private static readonly Dictionary<OomFailure, string> SosMemoryFailure = new()
    {
        [OomFailure.ReserveSegment] = "Failed to reserve memory",
        [OomFailure.CommitSegmentBegin] = "Didn't have enough memory to commit beginning of the segment",
        [OomFailure.CommitEphemeralSegment] = "Didn't have enough memory to commit the new ephemeral segment",
        [OomFailure.GrowTable] = "Didn't have enough memory to grow the internal GC data structures",
        [OomFailure.CommitTable] = "Didn't have enough memory to commit the internal GC data structures",
    };

    // dumpheap -stat and dumpgen: each method table SOS lists has the same count and bytes; Free is the free space.
    private static void AssertSameStatistics(TypeReport report, string output)
    {
        Dictionary<ulong, LiveType> byTable = report.Types!.Items.ToDictionary(t => Address(t.MethodTable!));
        (ulong Table, long Count, long Bytes, string Name)[] rows = [.. SosStatistics(output)];
        foreach ((ulong table, long count, long bytes, string name) in rows)
        {
            if (name == "Free")
            {
                Assert.Equal((count, bytes), (report.AllObjects!.Free.Count, report.AllObjects.Free.Bytes));
                continue;
            }

            Assert.True(byTable.TryGetValue(table, out LiveType? type), $"SOS lists {name} ({table:x}), DumpMiner does not.");
            Assert.Equal((count, bytes), (type.Count, type.Bytes));
        }

        Assert.Equal(rows.Count(r => r.Name != "Free"), byTable.Count);
    }

    // dumpheap -stat -live: SOS does not follow thread-static fields, so an object only one reaches is dead to it and live
    // here. Every method table has at least as many live objects here, and as many live and dead together.
    private static void AssertLiveToBoth(TypeReport report, string output)
    {
        Dictionary<ulong, LiveType> byTable = report.Types!.Items.ToDictionary(t => Address(t.MethodTable!));
        // The runtime keeps thread-static fields in arrays of Object, which SOS counts as live objects. Here each field is a
        // root of its own and such an array counts as dead, so this type can have a few less.
        string[] missed = [.. SosStatistics(output)
            .Where(r => r.Name is not ("Free" or "System.Object[]"))
            .Select(r => (Sos: r, Live: byTable[r.Table].Live!))
            .Where(static r => r.Live.Count < r.Sos.Count || r.Live.Bytes < r.Sos.Bytes)
            .Select(static r => $"{r.Sos.Name} ({r.Sos.Table:x}): SOS {r.Sos.Count} live objects of {r.Sos.Bytes} bytes, DumpMiner {r.Live.Count} of {r.Live.Bytes}.")];
        Assert.True(missed.Length == 0, string.Join('\n', missed));
    }

    private static IEnumerable<(ulong Table, long Count, long Bytes, string Name)> SosStatistics(string output) =>
        StatisticsRow().Matches(output).Select(m => (Parse(m.Groups["mt"].Value), Number(m.Groups["count"].Value), Number(m.Groups["bytes"].Value), m.Groups["name"].Value.Trim()));

    private static (long Objects, long Bytes) SosTotal(string output) =>
        TotalLine().Match(output) is { Success: true } total ? (Number(total.Groups[1].Value), Number(total.Groups[2].Value)) : throw new InvalidOperationException(output);

    private static long SosObjectCount(string output) => Number(ObjectTotalLine().Match(output).Groups[1].Value);

    // dumpheap -mt: one row per object, its address, method table and size, before the statistics.
    private static IEnumerable<(ulong Address, long Size)> ObjectRows(string output) =>
        ObjectRow().Matches(output).Select(m => (Parse(m.Groups["address"].Value), Number(m.Groups["size"].Value)));

    // dumpheap -strings: after "Statistics:", each value's count, total size and text.
    private static IEnumerable<(long Count, long Bytes, string Text)> SosStrings(string output) =>
        StringRow().Matches(output[output.IndexOf("Statistics:", StringComparison.Ordinal)..]).Select(m => (Number(m.Groups["count"].Value), Number(m.Groups["bytes"].Value), m.Groups["text"].Value.TrimEnd('\r')));

    private static (long Objects, int Errors) SosVerified(string output) =>
        VerifiedLine().Match(output) is { Success: true } line
            ? (Number(line.Groups[1].Value), (int)Number(line.Groups[2].Value))
            : throw new InvalidOperationException(output);

    // verifyheap's table of errors: the segment, the object, ClrMD's kind of corruption, and the reason, which names the
    // offset of a field or element in hexadecimal.
    private static IEnumerable<(ulong Object, string Kind, int? Offset)> SosCorruptions(string output) =>
        CorruptionRow().Matches(output).Select(m => (
            Parse(m.Groups["object"].Value),
            m.Groups["kind"].Value,
            m.Groups["offset"].Success ? (int?)int.Parse(m.Groups["offset"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture) : null));

    // The offset SOS names in a reason: that of a field or element.
    private static int? AtOffset(HeapCorruption corruption) => corruption.Kind is HeapCorruptionKind.InvalidObjectReference or HeapCorruptionKind.ObjectReferenceNotPointerAligned
        or HeapCorruptionKind.FreeObjectReference or HeapCorruptionKind.CouldNotReadObject
        ? corruption.Offset
        : null;

    private static string SosKind(HeapCorruptionKind kind) => kind switch
    {
        HeapCorruptionKind.InvalidThinLock => "InvalidThinlock",
        HeapCorruptionKind.CouldNotReadGCDesc => "CouldNotReadGCDesc",
        _ => kind.ToString(),
    };

    // Overwrites eight bytes of the process's memory in a dump: in a Linux core, the PT_LOAD segment that holds them; in
    // a Windows minidump, the range of its memory list (stream 5) or full memory list (stream 9) that does.
    private static void WriteToDump(string path, ulong address, ulong value)
    {
        using FileStream file = File.Open(path, FileMode.Open, FileAccess.ReadWrite);
        Span<byte> header = stackalloc byte[64];
        file.ReadExactly(header);
        long? at = BinaryPrimitives.ReadUInt32LittleEndian(header) == 0x504d444d ? MinidumpOffset(file, header, address) : CoreOffset(file, header, address);
        if (at is null)
        {
            throw new InvalidOperationException($"The dump holds no memory at 0x{address:x}.");
        }

        Span<byte> bytes = stackalloc byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        file.Position = at.Value;
        file.Write(bytes);
    }

    private static long? CoreOffset(FileStream file, ReadOnlySpan<byte> header, ulong address)
    {
        ulong programHeaders = BinaryPrimitives.ReadUInt64LittleEndian(header[32..]);
        int entrySize = BinaryPrimitives.ReadUInt16LittleEndian(header[54..]);
        int entries = BinaryPrimitives.ReadUInt16LittleEndian(header[56..]);
        Span<byte> entry = stackalloc byte[56];
        for (int i = 0; i < entries; i++)
        {
            file.Position = (long)programHeaders + (i * entrySize);
            file.ReadExactly(entry);
            ulong offset = BinaryPrimitives.ReadUInt64LittleEndian(entry[8..]);
            ulong start = BinaryPrimitives.ReadUInt64LittleEndian(entry[16..]);
            ulong size = BinaryPrimitives.ReadUInt64LittleEndian(entry[32..]);
            if (BinaryPrimitives.ReadUInt32LittleEndian(entry) == 1 && address >= start && address + sizeof(ulong) <= start + size)
            {
                return (long)(offset + (address - start));
            }
        }

        return null;
    }

    private static long? MinidumpOffset(FileStream file, ReadOnlySpan<byte> header, ulong address)
    {
        uint streams = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        uint directory = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
        Span<byte> entry = stackalloc byte[16];
        for (uint i = 0; i < streams; i++)
        {
            file.Position = directory + (i * 12);
            file.ReadExactly(entry[..12]);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(entry);
            uint rva = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
            if (type == 9)
            {
                file.Position = rva;
                file.ReadExactly(entry);
                ulong ranges = BinaryPrimitives.ReadUInt64LittleEndian(entry);
                ulong data = BinaryPrimitives.ReadUInt64LittleEndian(entry[8..]);
                for (ulong r = 0; r < ranges; r++)
                {
                    file.Position = (long)(rva + 16 + (r * 16));
                    file.ReadExactly(entry);
                    ulong start = BinaryPrimitives.ReadUInt64LittleEndian(entry);
                    ulong size = BinaryPrimitives.ReadUInt64LittleEndian(entry[8..]);
                    if (address >= start && address + sizeof(ulong) <= start + size)
                    {
                        return (long)(data + (address - start));
                    }

                    data += size;
                }
            }
            else if (type == 5)
            {
                file.Position = rva;
                file.ReadExactly(entry[..4]);
                uint ranges = BinaryPrimitives.ReadUInt32LittleEndian(entry);
                for (uint r = 0; r < ranges; r++)
                {
                    file.Position = rva + 4 + (r * 16);
                    file.ReadExactly(entry);
                    ulong start = BinaryPrimitives.ReadUInt64LittleEndian(entry);
                    uint size = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
                    if (address >= start && address + sizeof(ulong) <= start + size)
                    {
                        return BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]) + (long)(address - start);
                    }
                }
            }
        }

        return null;
    }

    private static long Number(string text) => long.Parse(text, NumberStyles.AllowThousands, CultureInfo.InvariantCulture);

    // dumpheap -stat, dumpgen: "    MT  Count  TotalSize Class Name", the count and size with thousands separators.
    [GeneratedRegex(@"^\s*(?<mt>[0-9a-fA-F]{8,16})\s+(?<count>[\d,]+)\s+(?<bytes>[\d,]+)\s+(?<name>\S.*)$", RegexOptions.Multiline)]
    private static partial Regex StatisticsRow();

    [GeneratedRegex(@"^Total ([\d,]+) objects, ([\d,]+) bytes", RegexOptions.Multiline)]
    private static partial Regex TotalLine();

    [GeneratedRegex(@"^Total ([\d,]+) objects", RegexOptions.Multiline)]
    private static partial Regex ObjectTotalLine();

    [GeneratedRegex(@"^\s*(?<address>[0-9a-fA-F]{12,16})\s+[0-9a-fA-F]{8,16}\s+(?<size>[\d,]+)\s*$", RegexOptions.Multiline)]
    private static partial Regex ObjectRow();

    [GeneratedRegex(@"^\s*(?<count>[\d,]+)\s+(?<bytes>[\d,]+)(?: (?<text>.*))?$", RegexOptions.Multiline)]
    private static partial Regex StringRow();

    [GeneratedRegex(@"^([\d,]+) objects verified, ([\d,]+) errors?\.", RegexOptions.Multiline)]
    private static partial Regex VerifiedLine();

    [GeneratedRegex(@"^(?<segment>[0-9a-fA-F]{8,16})\s+(?<object>[0-9a-fA-F]{8,16})\s+(?<kind>[A-Za-z]+)\s(?:.*? at offset (?<offset>[0-9a-fA-F]+))?", RegexOptions.Multiline)]
    private static partial Regex CorruptionRow();

    // syncblk -all: index, SyncBlock, MonitorHeld, recursion, the owner's Thread object, OS thread ID and debugger thread
    // number or "none", then the object and its type.
    [GeneratedRegex(@"^\s*(?<index>\d+)\s+(?<block>[0-9A-Fa-f]{16})\s+(?<held>\d+)\s+(?<recursion>\d+)\s+(?:(?<thread>[0-9A-Fa-f]{16})\s+(?<os>[0-9a-fA-F]+)\s+\d+|0{16}\s+none)\s+(?<object>[0-9a-fA-F]{16})\s", RegexOptions.Multiline)]
    private static partial Regex SyncBlockAllRow();

    [GeneratedRegex(@"^Free\s+(\d+)", RegexOptions.Multiline)]
    private static partial Regex SyncBlockFree();
}
