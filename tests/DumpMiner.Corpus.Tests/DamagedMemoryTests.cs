// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// What the analysis says of a dump that opens although a part of the process's memory is lost: that it is damaged, and never
/// that a problem is there, or is not, because of what the lost part held. That no whole dump is called damaged is what
/// <see cref="AnalysisTests"/> shows on every dump of the corpus: every check of those decides.
/// </summary>
public sealed class DamagedMemoryTests
{
    private const ulong PageSize = 0x1000;

    public static TheoryData<string> SubscribersInUse => Cases("event-subscribers-in-use");

    public static TheoryData<string> Crashes => Cases("fail-fast");

    public static TheoryData<string> Deadlocks => Cases("deadlock");

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static TheoryData<string> Cases(string scenario) => CorpusCase.IdsOf(scenario).ToList() is [_, ..] ids ? [.. ids] : [CorpusCase.NoCorpus];

    /// <summary>
    /// 1,000 lines are in a static list, and the objects that color them listen to a static event as well. Without the pages of
    /// the list the event alone leads to these, which is what a leak looks like.
    /// </summary>
    [Theory]
    [MemberData(nameof(SubscribersInUse))]
    public void What_a_lost_part_of_the_heap_held_is_no_leak(string id)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "Memory is changed in a Linux or a Windows dump only.");
        var corpusCase = CorpusCase.Load(id);
        (ulong Start, ulong End) pages;
        using (OpenDump dump = corpusCase.Open())
        {
            ClrObject lines = dump.StaticObject(corpusCase.Facts["lines"]!.GetValue<string>()).ReadObjectField("_items");
            pages = PagesOf(lines.Address, lines.Address + lines.Size);
        }

        AnalysisReport report = Analyze(corpusCase, copy => DumpMemory.Zero(copy, pages.Start, pages.End));

        Assert.Equal((AnalysisStatus.Partial, VerdictKind.Inconclusive), (report.Status, report.Verdict.Kind));
        Assert.Empty(report.Findings);
        RuleRun[] heap = [.. report.Rules.Where(static r => r.Cost == RuleCost.Heap && r.ReasonCode != OutcomeReason.RuntimeNotSupported)];
        Assert.Contains(heap, static r => r.RuleId == "DM0100");
        Assert.All(heap, static r => Assert.Equal((r.RuleId, RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (r.RuleId, r.Outcome, r.ReasonCode)));
        Assert.Contains(" because part of the dump is damaged. ", report.Verdict.Text, StringComparison.Ordinal);
        Assert.Contains("copy the dump file again", report.Verdict.Text, StringComparison.Ordinal);
    }

    /// <summary>
    /// The runtime's list of managed threads ends where one of them cannot be read. The thread that ended the process is then not
    /// said to run no managed code, and no check is decided from the threads that are left.
    /// </summary>
    [Theory]
    [MemberData(nameof(Crashes))]
    public void A_crash_on_a_lost_thread_is_not_called_native(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        ClrThread thread;
        int threads;
        using (OpenDump dump = corpusCase.Open())
        {
            thread = dump.Thread(corpusCase.Facts["thread"]!["managedThreadId"]!.GetValue<int>());
            threads = dump.Runtime.Threads.Length;
        }

        AnalysisReport report = Analyze(corpusCase, copy => DumpMemory.Hide(copy, [PagesOf(thread.Address, thread.Address + sizeof(ulong))]));

        Finding crash = Assert.Single(report.Findings, static f => f.RuleId == "DM0013");
        Assert.StartsWith($"OS thread 0x{thread.OSThreadId:x}, which is not among the managed threads that this damaged dump still lists, ended the process with ", crash.Message.Text, StringComparison.Ordinal);
        Assert.Equal(Confidence.Medium, crash.Confidence);
        Assert.DoesNotContain(report.Rules, static r => r.Outcome is RuleOutcome.RuledOut or RuleOutcome.Failed);
        RuleRun exceptions = Assert.Single(report.Rules, static r => r.RuleId == "DM0001");
        Assert.Equal((RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (exceptions.Outcome, exceptions.ReasonCode));
        Assert.Matches(string.Create(CultureInfo.InvariantCulture, $"the dump is damaged: it lacks [1-{threads}] of the managed threads that the runtime counts"), exceptions.Message);
    }

    /// <summary>
    /// A method whose module's metadata is lost has no name, only a token. No check that knows methods by their names can then
    /// rule its problem out.
    /// </summary>
    [Theory]
    [MemberData(nameof(Deadlocks))]
    public void A_method_without_a_name_is_shown_by_its_token(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        (ulong Start, ulong End) metadata;
        using (OpenDump dump = corpusCase.Open())
        {
            ClrModule program = dump.Runtime.EnumerateModules().Single(m => Path.GetFileName(m.Name) == corpusCase.ProgramFile);
            metadata = PagesOf(program.MetadataAddress, program.MetadataAddress + program.MetadataLength);
        }

        AnalysisReport report = Analyze(corpusCase, copy => DumpMemory.Hide(copy, [metadata]));

        RuleRun exceptions = Assert.Single(report.Rules, static r => r.RuleId == "DM0001");
        Assert.Equal((RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (exceptions.Outcome, exceptions.ReasonCode));
        Assert.EndsWith(" methods on its threads' stacks.", exceptions.Message, StringComparison.Ordinal);
        Frame[] frames = [.. report.Evidence.Values.OfType<ThreadGroupEvidence>().SelectMany(static g => g.Frames).Where(f => f.Module == corpusCase.ProgramFile)];
        Assert.NotEmpty(frames);
        Assert.All(frames, f => Assert.Matches($"^{Regex.Escape(corpusCase.ProgramFile)}!0x06[0-9a-f]{{6}}$", f.Name));
    }

    /// <summary>
    /// A dump opens without the page in which the runtime keeps the record of its first assembly, although no module can be listed
    /// then, and no field of a type of the runtime's library read.
    /// </summary>
    [Theory]
    [MemberData(nameof(Deadlocks))]
    public void A_dump_without_the_record_of_an_assembly_opens(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        ulong assembly;
        using (OpenDump dump = corpusCase.Open())
        {
            assembly = dump.Runtime.BaseClassLibrary.AssemblyAddress;
        }

        AnalysisReport report = Analyze(corpusCase, copy => DumpMemory.Hide(copy, [PagesOf(assembly, assembly + sizeof(ulong))]));

        Assert.All(report.Rules, static r => Assert.Equal((r.RuleId, RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (r.RuleId, r.Outcome, r.ReasonCode)));
    }

    private static (ulong Start, ulong End) PagesOf(ulong start, ulong end) => (start & ~(PageSize - 1), (end + PageSize - 1) & ~(PageSize - 1));

    private static AnalysisReport Analyze(CorpusCase corpusCase, Action<string> damage)
    {
        string copy = Path.Combine(Directory.CreateTempSubdirectory("dumpminer-damaged-").FullName, "dump.dmp");
        try
        {
            File.Copy(corpusCase.DumpPath, copy);
            damage(copy);
            return Assert.IsType<AnalysisCompleted>(AnalysisRunner.CreateDefault().Run(copy, new AnalysisOptions { Dump = corpusCase.OpenOptions }, Cancellation).Last().Value).Report;
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(copy)!, recursive: true);
        }
    }
}
