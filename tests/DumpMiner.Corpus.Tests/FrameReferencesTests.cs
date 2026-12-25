// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Rules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>What frames hold in a dump that lacks the GC information of code compiled at run time, as those that .NET 10 writes on Windows do.</summary>
public sealed class FrameReferencesTests
{
    public static TheoryData<string> ReportedCases => Cases("journal-in-main", "colliding-hash-methods", "colliding-struct-keys");

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static TheoryData<string> Cases(params string[] scenarios) => scenarios.SelectMany(CorpusCase.IdsOf).ToList() is [_, ..] ids ? [.. ids] : [CorpusCase.NoCorpus];

    [Theory]
    [MemberData(nameof(ReportedCases))]
    public void The_rules_find_the_same_where_the_runtime_cannot_tell_what_a_frame_holds(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux core only.");
        CorpusCase corpusCase = CorpusCase.Load(id);
        string copy = Path.Combine(Path.GetTempPath(), $"dumpminer-{Guid.NewGuid():N}.dmp");
        try
        {
            File.Copy(corpusCase.DumpPath, copy);
            DumpMemory.Hide(copy, GCInformation(corpusCase));
            using (var session = DumpSession.Open(copy, corpusCase.OpenOptions, Cancellation))
            {
                Assert.Contains(session.Runtime!.Threads.SelectMany(static t => ThreadWalk.Frames(t)), f => f.Method is not null && session.Dac!.CodeHeaderAt(f.InstructionPointer) is null);
            }

            string[] expected = Findings(corpusCase, corpusCase.DumpPath);
            Assert.NotEmpty(expected);
            Assert.Equal(expected, Findings(corpusCase, copy));
        }
        finally
        {
            File.Delete(copy);
        }
    }

    private static string[] Findings(CorpusCase corpusCase, string dump) =>
    [
        .. AnalysisRunner.CreateDefault().Analyze(dump, new AnalysisOptions { Dump = corpusCase.OpenOptions, RuleIds = new HashSet<string> { "DM0101", "DM0109" } }, Cancellation)
            .Findings.Select(static f => $"{f.RuleId} {f.Severity} {f.Confidence} {f.Message.Text}"),
    ];

    // The first byte of the GC information of each method compiled at run time that a stack shows. Without it the runtime's
    // library reads none of it, and does not tell where the method's code starts either.
    private static List<(ulong Start, ulong End)> GCInformation(CorpusCase corpusCase)
    {
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation);
        return
        [
            .. session.Runtime!.Threads.SelectMany(static t => ThreadWalk.Frames(t)).Where(static f => f.Method is not null)
                .Select(f => session.Dac!.CodeHeaderAt(f.InstructionPointer)).OfType<DacCodeHeader>()
                .Where(static h => h.Kind == DacJitKind.Jit).Select(static h => h.GCInfo).Distinct().Select(static at => (at, at + 1)),
        ];
    }
}
