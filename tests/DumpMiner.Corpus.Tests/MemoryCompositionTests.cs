// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Memory;
using DumpMiner.Rules;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// Measures the memory of every corpus dump and checks it against the counters the operating system reported for the
/// scenario process when it was dumped, and DM0200 against the labels.
/// </summary>
public sealed class MemoryCompositionTests
{
    /// <summary>How far the committed total may be from what the operating system reported, in percent.</summary>
    private const double TolerancePercent = 5;

    public static TheoryData<string> Cases => CorpusCase.Ids();

    public static TheoryData<string> Variants => CorpusCase.VariantIds();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Categories_add_up_to_the_committed_total(string id)
    {
        var corpusCase = CorpusCase.Load(id);

        MemoryReport report = Measure(corpusCase.DumpPath, corpusCase.OpenOptions).Report;

        Assert.Equal((AnalysisStatus.Complete, null), (report.Status, report.ReasonCode));
        ulong committed = Assert.NotNull(report.Totals.CommittedBytes);
        Assert.True(report.Totals.PrivateBytes <= committed);
        Assert.Equal(committed, Sum(report.Categories));
        Assert.All(Flatten(report.Categories).Where(static c => c.Children.Count > 0), c => Assert.Equal(c.Bytes, Sum(c.Children)));
        Assert.All(Flatten(report.Categories), c => Assert.NotNull(c.Bytes));

        // The stack of every managed thread whose OS thread is in the dump is claimed.
        Assert.True(Category(report, MemoryCategory.Stacks).Count >= ManagedThreadsInDump(corpusCase), $"{Category(report, MemoryCategory.Stacks).Count} stacks");
        Assert.True(Category(report, MemoryCategory.ManagedImages).Count > 0);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Code_is_the_memory_of_the_JIT_compilers_heaps(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);

        long code = (long)Assert.NotNull(Category(MemoryComposition.Measure(session, cancellationToken: TestContext.Current.CancellationToken), MemoryCategory.Code).Bytes);

        // The heaps that SOS's eeheap lists. A Windows dump leaves out pages of theirs that the process had committed, and the
        // heap dumps that .NET 10 writes there hold no whole page of them.
        LoaderHeap[] heaps = [.. RuntimeReport.ReadDomains(session, TestContext.Current.CancellationToken).CodeManagers!.SelectMany(static m => m.Heaps)];
        long inDump = heaps.Sum(static h => Math.Min(h.Size, h.InDumpBytes));
        Assert.NotEqual(0, OperatingSystem.IsWindows() ? code : inDump);
        Assert.InRange(code, inDump, OperatingSystem.IsWindows() ? heaps.Sum(static h => h.Size) : inDump);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_committed_total_matches_what_the_operating_system_reported(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        JsonNode? memory = corpusCase.Labels["dump"]!["processMemory"];
        Assert.SkipWhen(memory is null, "The dump was written by the crashing process, which no counters were read for.");

        MemoryReport report = Measure(corpusCase.DumpPath, corpusCase.OpenOptions).Report;

        // The process can change while it is dumped, so a total must lie within the counter read before and after. The
        // generator leaves out a reading it could not complete.
        (ulong Low, ulong High) Counter(string name)
        {
            ulong[] readings = [.. new[] { memory?["before"]?[name], memory?["after"]?[name] }.OfType<JsonNode>().Select(static n => n.GetValue<ulong>())];
            Assert.SkipWhen(readings.Length == 0, $"The generator did not record {name}.");
            return (readings.Min(), readings.Max());
        }

        if (OperatingSystem.IsLinux())
        {
            // Every accessible mapping, as /proc/<pid>/maps lists them.
            AssertWithin(report.Totals.CommittedBytes, Counter("mappedAccessibleBytes"), "mappedAccessibleBytes");
        }
        else if (OperatingSystem.IsWindows())
        {
            // The regions VirtualQueryEx walks. Task Manager's commit size (private bytes) also counts the copy-on-write
            // pages of images, which are not private regions, so it is larger.
            AssertWithin(report.Totals.CommittedBytes, Counter("committedBytes"), "committedBytes");
            AssertWithin(report.Totals.PrivateBytes, Counter("committedPrivateBytes"), "committedPrivateBytes");
            if (report.ProcessCounters?.PrivateBytes is { } recorded)
            {
                AssertWithin(recorded, Counter("privateBytes"), "privateBytes");
            }
        }
        else
        {
            // A core holds every private writable region, but of the executable memory the runtime maps twice only the
            // code the runtime reports, so the private total lies between the private writable regions alone and
            // those with the aliased ones. macOS counts a mapped file that no other process maps as private.
            (ulong low, ulong high) = Counter("privateWritableBytes");
            AssertWithin(report.Totals.PrivateBytes + Category(report, MemoryCategory.MappedFiles).Bytes, (low, high + Counter("aliasedWritableBytes").High), "privateWritableBytes, up to it plus aliasedWritableBytes,");
        }
    }

    private static void AssertWithin(ulong? measured, (ulong Low, ulong High) reported, string counter)
    {
        Assert.NotNull(measured);
        Assert.True(
            measured >= reported.Low * (1 - (TolerancePercent / 100)) && measured <= reported.High * (1 + (TolerancePercent / 100)),
            string.Create(CultureInfo.InvariantCulture, $"measured {measured:N0}, the system reported {counter} {reported.Low:N0} to {reported.High:N0}"));
    }

    [Theory]
    [MemberData(nameof(Variants))]
    public void A_minidump_says_what_it_lacks(string id)
    {
        var (corpusCase, variant) = CorpusCase.LoadVariant(id);

        MemoryReport report = Measure(variant.Path, corpusCase.OpenOptions).Report;

        Assert.Equal(AnalysisStatus.Partial, report.Status);
        Assert.Contains(report.ReasonCode, (OutcomeReason?[])[OutcomeReason.MemoryMapNotInDump, OutcomeReason.MemoryNotInDump]);
        Assert.NotNull(report.Note);
        Assert.Null(report.Totals.CommittedBytes);
        Assert.Null(Category(report, MemoryCategory.NativeUnclaimed).Bytes);
        Assert.Null(report.NativeShare);

        // The GC's own records still give the generations.
        Assert.NotNull(Category(report, MemoryCategory.Gen0).Bytes);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void DM0200_reports_only_labelled_native_memory(string id)
    {
        var corpusCase = CorpusCase.Load(id);

        var report = AnalysisRunner.CreateDefault().Analyze(
            corpusCase.DumpPath,
            new AnalysisOptions { Dump = corpusCase.OpenOptions, RuleIds = new HashSet<string> { "DM0200" } },
            TestContext.Current.CancellationToken);

        RuleRun run = Assert.Single(report.Rules);
        bool labelled = corpusCase.Expected.Any(static f => f.Problem == "native-memory");
        Assert.Equal(labelled ? RuleOutcome.Found : RuleOutcome.RuledOut, run.Outcome);
        Assert.Equal(labelled ? 1 : 0, report.Findings.Count);

        // The memory report gives the finding's share, which differs from native memory's share of the committed memory.
        NativeShare share = Measure(corpusCase.DumpPath, corpusCase.OpenOptions).Report.NativeShare!;
        CounterEvidence[] counters = [.. report.Evidence.Values.OfType<CounterEvidence>()];
        if (labelled)
        {
            Assert.Equal(share.NativeBytes, (ulong)Assert.Single(counters, static c => c.Name == "unclaimed-native-bytes").Value);
            Assert.Equal(share.Percent, Assert.Single(counters, static c => c.Name == "share-of-private-memory").Value, 0);
            Assert.Contains(string.Create(CultureInfo.InvariantCulture, $", {share.Percent}% of the process's private memory, "), report.Findings[0].Message.Text, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains(string.Create(CultureInfo.InvariantCulture, $", {share.Percent}% of the "), run.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_file_that_the_program_or_a_library_maps_is_no_native_memory(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario is "mapped-file" or "mapped-database", "Only these two map a file of their own.");

        (MemoryReport report, IReadOnlyList<NativeBlock>? blocks) = Measure(corpusCase.DumpPath, corpusCase.OpenOptions);

        // A core names only the files of loaded modules, and marks the memory of any other file private.
        ulong mapped = corpusCase.Facts["mappedBytes"]!.GetValue<ulong>();
        Assert.True(Category(report, MemoryCategory.MappedFiles).Bytes >= mapped, $"{Category(report, MemoryCategory.MappedFiles).Bytes:N0} bytes of mapped files");
        Assert.True(report.Totals.CommittedBytes - report.Totals.PrivateBytes >= mapped, $"{report.Totals.PrivateBytes:N0} of {report.Totals.CommittedBytes:N0} bytes are private");
        Assert.All(blocks!, b => Assert.True(b.Range.Length < mapped, $"{b.Range.Length:N0} bytes at 0x{b.Range.Start:x}"));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Leaked_native_buffers_are_native_memory_nothing_claims(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario == "native-memory-leak", "Only native-memory-leak leaks native memory.");

        (MemoryReport report, IReadOnlyList<NativeBlock>? blocks) = Measure(corpusCase.DumpPath, corpusCase.OpenOptions);

        long leaked = corpusCase.Facts["leakedBytes"]!.GetValue<long>();
        int bufferBytes = corpusCase.Facts["bufferBytes"]!.GetValue<int>();
        MemoryCategoryNode native = Category(report, MemoryCategory.NativeUnclaimed);
        Assert.True(native.Bytes >= (ulong)leaked, $"{native.Bytes:N0} bytes of native memory");

        // The scenario fills every buffer, so every page of it holds data.
        Assert.True(native.WrittenBytes >= (ulong)leaked, $"{native.WrittenBytes:N0} bytes of written native memory, {native.MissingBytes:N0} in pages the dump lacks");
        AddressRanges unclaimed = AddressRanges.From(blocks!.Select(static b => b.Range));
        int cursor = 0;
        foreach (ulong buffer in corpusCase.Facts["leakedBuffers"]!.AsArray()
            .Select(b => ulong.Parse(b!.GetValue<string>().AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture))
            .Order())
        {
            Assert.Equal((ulong)bufferBytes, unclaimed.Overlap(new(buffer, buffer + (ulong)bufferBytes), ref cursor));
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Leaked_native_buffers_are_allocations_nothing_points_into(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario == "native-memory-leak", "Only native-memory-leak leaks native memory.");
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "macOS's malloc leaves no header that tells its allocations apart.");

        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;
        IReadOnlyList<NativeBlock> blocks = MemoryComposition.Measure(session.Summary, session.MemoryMap, session.Target, runtime, session.Dac, new MemoryOptions(), TestContext.Current.CancellationToken).Unclaimed!;
        var heap = new HeapGraph(runtime, TestContext.Current.CancellationToken, session: session);
        NativeAllocationScan scan = NativeMemoryRule.Allocations(runtime, session.MemoryMap!, blocks, o => heap.IsLive(o.Address), TestContext.Current.CancellationToken)!;

        // glibc maps each buffer by itself behind a 16-byte header; a Windows heap reserves each by itself behind a
        // 64-byte one. Either way each is an allocation of its own, all of one size.
        (NativeAllocationKind kind, ulong header) = OperatingSystem.IsWindows() ? (NativeAllocationKind.HeapBlock, 0x40UL) : (NativeAllocationKind.MallocMapped, 16UL);
        long bufferBytes = corpusCase.Facts["bufferBytes"]!.GetValue<long>();
        HashSet<ulong> buffers = [.. corpusCase.Facts["leakedBuffers"]!.AsArray().Select(b => ulong.Parse(b!.GetValue<string>().AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) - header)];
        NativeAllocation[] leaked = [.. scan.Allocations.Where(a => buffers.Contains(a.Range.Start))];
        Assert.Equal(buffers.Order(), leaked.Select(static a => a.Range.Start));
        Assert.All(leaked, a => Assert.Equal(kind, a.Kind));
        Assert.InRange(Assert.Single(leaked.Select(static a => a.Range.Length).Distinct()), (ulong)bufferBytes + header, (ulong)bufferBytes + header + 4096);
        Assert.True(scan.Complete);

        // Every allocation called lost is a leaked buffer, and a buffer is called lost unless a word the scan counts points
        // to its start. The scenario keeps no such word, but native memory can hold a value that falls there by chance,
        // which no scan can tell from a pointer: so the buffers kept are exactly those a search of the dump finds one for.
        ulong[] lost = [.. scan.Allocations.Where((a, i) => a.HandedOut && scan.References[i].Words == 0).Select(static a => a.Range.Start)];
        Assert.Subset(buffers, lost.ToHashSet());
        Assert.Equal(buffers.Except(PointedToTheirStart(session, leaked)).Order(), lost.Order());

        // The scenario keeps no live object that points into a buffer; the addresses it boxed to format are garbage.
        Assert.All(scan.Allocations.Index().Where(a => buffers.Contains(a.Item.Range.Start)), a => Assert.Empty(scan.References[a.Index].Holders));

        AnalysisReport report = AnalysisRunner.CreateDefault().Analyze(
            corpusCase.DumpPath,
            new AnalysisOptions { Dump = corpusCase.OpenOptions, RuleIds = new HashSet<string> { "DM0200" } },
            TestContext.Current.CancellationToken);
        Finding finding = Assert.Single(report.Findings);
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"{lost.Length} allocations of "), finding.Message.Text, StringComparison.Ordinal);

        // The evidence lists the first of them by address, each at the address the program got, past the header.
        CounterEvidence unreferenced = Assert.Single(finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<CounterEvidence>(), static c => c.Name == "unreferenced-native-bytes");
        IReadOnlyList<NativeAllocationRef> listed = Assert.IsAssignableFrom<IReadOnlyList<NativeAllocationRef>>(unreferenced.Allocations);
        Assert.Equal(
            lost.Order().Take(CounterEvidence.MaxAllocations).Select(start => (Hex.Address(start), Hex.Address(start + header), (long)leaked[0].Range.Length)),
            listed.Select(static a => (a.Start, a.Address, a.SizeBytes)));
        Assert.Subset(corpusCase.Facts["leakedBuffers"]!.AsArray().Select(static b => b!.GetValue<string>()).ToHashSet(), listed.Select(static a => a.Address).ToHashSet());
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Idle_connection_threads_are_claimed_as_stacks(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario == "parked-threads", "Only parked-threads parks threads.");

        MemoryReport report = Measure(corpusCase.DumpPath, corpusCase.OpenOptions).Report;

        MemoryCategoryNode stacks = Category(report, MemoryCategory.Stacks);
        int threads = corpusCase.Facts["connectionThreads"]!.GetValue<int>();
        Assert.True(stacks.Count > threads, $"{stacks.Count} stacks");

        // Linux cores hold each stack's whole mapping; other systems commit only the pages a thread touched.
        if (OperatingSystem.IsLinux())
        {
            long stackBytes = corpusCase.Facts["stackBytes"]!.GetValue<long>();
            Assert.True(stacks.Bytes >= (ulong)(threads * (stackBytes - 4096)), $"{stacks.Bytes:N0} bytes of stacks");
        }
    }

    // Where nothing else tells where a stack ends, the runtime's record does. On x64 Linux the thread's control block tells it too.
    [Theory]
    [MemberData(nameof(Cases))]
    public void The_runtimes_record_of_a_stacks_end_is_the_page_after_the_threads_control_block(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        DumpMemoryMap map = session.MemoryMap!;
        Assert.SkipUnless(map.ThreadPointers.Count > 0, $"{id} does not tell where the control blocks are.");
        byte[] context = new byte[ThreadRegisters.ContextSize];
        int compared = 0;

        foreach ((uint thread, StackBounds stack) in StackBounds.Read(session.Runtime!))
        {
            // The main thread's control block is not on its stack, and a thread that handles a signal is on another stack.
            ulong stackPointer = ThreadRegisters.Read(session.Target.DataReader, thread, context)!.Value.StackPointer;
            if (map.ThreadPointers[thread] is var controlBlock && controlBlock > stackPointer && controlBlock < map.RegionAt(stackPointer)?.Range.End)
            {
                Assert.Equal(stack.Base, (controlBlock | (map.PageSize - 1)) + 1);
                compared++;
            }
        }

        Assert.True(compared > 0, $"{id} has no thread to compare.");
    }

    /// <summary>
    /// The starts of the <paramref name="allocations"/> that a word of the dump outside them points to the start of, the
    /// memory the allocator handed out after its header or up to a page past it: a word outside the GC's memory (the
    /// scenario keeps no live object that points to one) and outside each thread's stack below its stack pointer, or a
    /// thread's register.
    /// </summary>
    private static HashSet<ulong> PointedToTheirStart(DumpSession session, NativeAllocation[] allocations)
    {
        ClrRuntime runtime = session.Runtime!;
        DumpMemoryMap map = session.MemoryMap!;
        IDataReader reader = runtime.DataTarget.DataReader;
        List<AddressRange> skipped = [.. MemoryComposition.GcMemory(runtime).Ranges];
        var registers = new List<ulong>();
        byte[] context = new byte[ThreadRegisters.ContextSize];
        foreach (uint id in ((IThreadReader)reader).EnumerateOSThreadIds())
        {
            if (ThreadRegisters.Read(reader, id, context) is var (stackPointer, values))
            {
                registers.AddRange(values);
                if (map.RegionAt(stackPointer) is { } stack)
                {
                    skipped.Add(new(stack.Range.Start, stackPointer));
                }
            }
        }

        AddressRanges notCounted = AddressRanges.From(skipped);
        NativeAllocation? Into(ulong value) => allocations.Cast<NativeAllocation?>().FirstOrDefault(a => value - (a!.Value.Range.Start + a.Value.HeaderBytes) <= NativeAllocations.MaxStartOffset);
        var pointed = new HashSet<ulong>();
        foreach (ulong value in registers)
        {
            if (Into(value) is { } allocation)
            {
                pointed.Add(allocation.Range.Start);
            }
        }

        ulong low = allocations.Min(static a => a.Range.Start), high = allocations.Max(static a => a.Range.End);
        byte[] chunk = new byte[1 << 20];
        foreach (AddressRange part in map.Held.Ranges)
        {
            for (ulong address = part.Start & ~7UL; address < part.End;)
            {
                int got = reader.Read(address, chunk.AsSpan(0, (int)Math.Min((ulong)chunk.Length, part.End - address)));
                if (got <= 0)
                {
                    break;
                }

                for (int offset = 0; offset + 8 <= got; offset += 8)
                {
                    ulong value = BitConverter.ToUInt64(chunk, offset), at = address + (ulong)offset;
                    if (value >= low && value < high && Into(value) is { } allocation && !allocation.Range.Contains(at) && !notCounted.Contains(at))
                    {
                        pointed.Add(allocation.Range.Start);
                    }
                }

                address += (ulong)Math.Max(8, got & ~7);
            }
        }

        return pointed;
    }

    private static (MemoryReport Report, IReadOnlyList<NativeBlock>? Unclaimed) Measure(string path, DumpOpenOptions options)
    {
        using var session = DumpSession.Open(path, options, TestContext.Current.CancellationToken);
        return MemoryComposition.Measure(session.Summary, session.MemoryMap, session.Target, session.Runtime, session.Dac, new MemoryOptions(), TestContext.Current.CancellationToken);
    }

    private static int ManagedThreadsInDump(CorpusCase corpusCase)
    {
        using OpenDump dump = corpusCase.Open();
        var inDump = Assert.IsAssignableFrom<IThreadReader>(dump.Runtime.DataTarget.DataReader).EnumerateOSThreadIds().ToHashSet();
        return dump.Runtime.Threads.Count(t => t.IsAlive && inDump.Contains(t.OSThreadId));
    }

    private static ulong? Sum(IEnumerable<MemoryCategoryNode> nodes) => nodes.Aggregate((ulong?)0, static (sum, n) => sum + n.Bytes);

    private static IEnumerable<MemoryCategoryNode> Flatten(IEnumerable<MemoryCategoryNode> nodes) =>
        nodes.SelectMany(static n => (IEnumerable<MemoryCategoryNode>)[n, .. Flatten(n.Children)]);

    private static MemoryCategoryNode Category(MemoryReport report, MemoryCategory category) =>
        Assert.Single(Flatten(report.Categories), c => c.Category == category);
}
