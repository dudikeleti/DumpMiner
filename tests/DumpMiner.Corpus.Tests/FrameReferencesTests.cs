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
    private static readonly string[] Scenarios = ["journal-in-main", "colliding-hash-methods", "colliding-struct-keys"];

    public static TheoryData<string, bool> ReportedCases => Scenarios.SelectMany(CorpusCase.IdsOf).ToList() is [_, ..] ids
        ? [.. ids.Select(static id => (id, true)), .. ids.Select(static id => (id, false))]
        : new() { { CorpusCase.NoCorpus, true } };

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <param name="id">The case.</param>
    /// <param name="start">Whether the dump still has the first bytes of the information, which say how large the code is.</param>
    [Theory]
    [MemberData(nameof(ReportedCases))]
    public void The_rules_find_the_same_where_the_runtime_cannot_tell_what_a_frame_holds(string id, bool start)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux core only.");
        CorpusCase corpusCase = CorpusCase.Load(id);
        string copy = Path.Combine(Path.GetTempPath(), $"dumpminer-{Guid.NewGuid():N}.dmp");
        try
        {
            File.Copy(corpusCase.DumpPath, copy);
            DumpMemory.Hide(copy, GCInformation(corpusCase, start));
            using (var session = DumpSession.Open(copy, corpusCase.OpenOptions, Cancellation))
            {
                Assert.Contains(
                    session.Runtime!.Threads.SelectMany(static t => ThreadWalk.Frames(t)).Where(static f => f.Method is not null),
                    f => start
                        ? GcInfoHeader.Of(session, session.Runtime!, f.InstructionPointer) is { Reading.Missing: true }
                        : session.Dac!.CodeHeaderAt(f.InstructionPointer) is null);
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

    // A byte of the GC information of each method compiled at run time that a stack shows. Without the first one the
    // runtime's library reads none of it, and does not tell where the method's code starts either. It reads words of eight
    // bytes, and with the first of them alone it knows the size of the code, but not where the code keeps references.
    private static List<(ulong Start, ulong End)> GCInformation(CorpusCase corpusCase, bool start)
    {
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation);
        return
        [
            .. session.Runtime!.Threads.SelectMany(static t => ThreadWalk.Frames(t)).Where(static f => f.Method is not null)
                .Select(f => session.Dac!.CodeHeaderAt(f.InstructionPointer)).OfType<DacCodeHeader>()
                .Where(static h => h.Kind == DacJitKind.Jit).Select(h => start ? (h.GCInfo & ~7UL) + 8 : h.GCInfo).Distinct().Select(static at => (at, at + 1)),
        ];
    }
}
