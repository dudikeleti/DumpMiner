// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Memory;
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
    public void The_committed_total_matches_what_the_operating_system_reported(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipWhen(corpusCase.Labels["dump"]!["processMemory"] is not JsonObject, "The dump was written by the crashing process, which no counters were read for.");
        JsonObject before = corpusCase.Labels["dump"]!["processMemory"]!["before"]!.AsObject();
        JsonObject after = corpusCase.Labels["dump"]!["processMemory"]!["after"]!.AsObject();

        MemoryReport report = Measure(corpusCase.DumpPath, corpusCase.OpenOptions).Report;

        // Each platform's counter for the same memory: every accessible mapping on Linux, private commit on Windows,
        // the physical footprint (dirty private memory) on macOS. The process can change while it is dumped, so the
        // total must lie within the counters read before and after.
        (string counter, ulong measured) = OperatingSystem.IsLinux() ? ("mappedAccessibleBytes", report.Totals.CommittedBytes!.Value)
            : OperatingSystem.IsWindows() ? ("privateBytes", report.Totals.PrivateBytes!.Value)
            : ("physFootprintBytes", report.Totals.PrivateBytes!.Value);
        ulong low = Math.Min(before[counter]!.GetValue<ulong>(), after[counter]!.GetValue<ulong>());
        ulong high = Math.Max(before[counter]!.GetValue<ulong>(), after[counter]!.GetValue<ulong>());
        Assert.True(
            measured >= low * (1 - (TolerancePercent / 100)) && measured <= high * (1 + (TolerancePercent / 100)),
            string.Create(CultureInfo.InvariantCulture, $"measured {measured:N0}, the system reported {counter} {low:N0} to {high:N0}"));

        // The counters a Windows dump records itself are the system's own.
        if (report.ProcessCounters?.PrivateBytes is { } recorded)
        {
            Assert.InRange(recorded, (ulong)(low * 0.9), (ulong)(high * 1.1));
        }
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
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Leaked_native_buffers_are_native_memory_nothing_claims(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario == "native-memory-leak", "Only native-memory-leak leaks native memory.");

        (MemoryReport report, AddressRanges? unclaimed) = Measure(corpusCase.DumpPath, corpusCase.OpenOptions);

        long leaked = corpusCase.Facts["leakedBytes"]!.GetValue<long>();
        int bufferBytes = corpusCase.Facts["bufferBytes"]!.GetValue<int>();
        Assert.True(Category(report, MemoryCategory.NativeUnclaimed).Bytes >= (ulong)leaked);
        int cursor = 0;
        foreach (ulong buffer in corpusCase.Facts["leakedBuffers"]!.AsArray()
            .Select(b => ulong.Parse(b!.GetValue<string>().AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture))
            .Order())
        {
            Assert.Equal((ulong)bufferBytes, unclaimed!.Overlap(new(buffer, buffer + (ulong)bufferBytes), ref cursor));
        }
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

    private static (MemoryReport Report, AddressRanges? Unclaimed) Measure(string path, DumpOpenOptions options)
    {
        using var session = DumpSession.Open(path, options, TestContext.Current.CancellationToken);
        return MemoryComposition.Measure(session.Summary, session.MemoryMap, session.Target, session.Runtime, new MemoryOptions(), TestContext.Current.CancellationToken);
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
