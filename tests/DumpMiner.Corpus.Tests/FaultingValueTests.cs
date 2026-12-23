// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Evaluation;

namespace DumpMiner.Tests.Corpus;

/// <summary>What the analysis says was null or zero in the crash programs and the crash shapes, against their labels.</summary>
public sealed class FaultingValueTests
{
    /// <summary>
    /// The least share of a dump's crashes, by how their code was compiled, whose value must be named right and followed
    /// back to where it came from. Naming a wrong one is never allowed.
    /// </summary>
    private static readonly Dictionary<string, (double Right, double Origin)> Floors = new(StringComparer.Ordinal)
    {
        ["crash-programs-debug"] = (0.95, 0.80),
        ["crash-programs-release"] = (0.95, 0.80),
        ["crash-programs-optimized"] = (0.90, 0.60),
        ["crash-programs-hot"] = (0.85, 0.60),
        ["crash-comparisons-debug"] = (0.95, 0.80),
        ["crash-comparisons-release"] = (0.95, 0.80),
        ["crash-comparisons-optimized"] = (0.90, 0.60),
        ["crash-comparisons-hot"] = (0.85, 0.60),
        ["crash-usages-debug"] = (0.95, 0.80),
        ["crash-usages-release"] = (0.95, 0.80),
        ["crash-usages-optimized"] = (0.90, 0.60),
        ["crash-usages-hot"] = (0.85, 0.60),
        ["crash-shapes-debug"] = (0.98, 0.95),
        ["crash-shapes-release"] = (0.98, 0.95),
        ["crash-shapes-optimized"] = (0.95, 0.94),
        ["crash-shapes-hot"] = (0.88, 0.87),
    };

    /// <summary>
    /// The floors that are lower for the heap dumps that .NET 10 writes on Windows. They hold a method's machine code only
    /// next to where a frame stopped, so what an instruction before that did is not known.
    /// </summary>
    private static readonly Dictionary<string, (double Right, double Origin)> FloorsWithPartOfTheCode = new(StringComparer.Ordinal)
    {
        ["crash-shapes-debug"] = (0.96, 0.94),
        ["crash-shapes-release"] = (0.96, 0.94),
        ["crash-shapes-optimized"] = (0.88, 0.87),
        ["crash-shapes-hot"] = (0.83, 0.82),
    };

    public static TheoryData<string> Cases => CorpusCase.CrashIds();

    public static TheoryData<string> Variants => CorpusCase.CrashVariantIds();

    [Theory]
    [MemberData(nameof(Cases))]
    public void What_was_null_is_never_named_wrong_and_mostly_named_right(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);

        List<CrashResult> crashes = [.. Score(corpusCase, corpusCase.DumpPath).Where(static c => !c.Trap)];

        // Registers and arguments are read on x64 only, so elsewhere much of the code says too little to name a value.
        if (crashes.Count > 0 && corpusCase.Architecture == "x64")
        {
            bool partOfTheCode = OperatingSystem.IsWindows() && corpusCase.RuntimeMajorVersion == 10;
            (double right, double origin) = partOfTheCode && FloorsWithPartOfTheCode.TryGetValue(corpusCase.Scenario, out (double Right, double Origin) lower)
                ? lower
                : Floors.GetValueOrDefault(corpusCase.Scenario, (1, 1));
            string missed = string.Join("; ", crashes.Where(static c => c is not { Verdict: CrashVerdict.Right, OriginFound: true }).Select(static c => Shown(c, $"{c.Verdict}: {c.Expression ?? "nothing"}")));
            Assert.True(crashes.Count(static c => c.Verdict == CrashVerdict.Right) >= right * crashes.Count, $"Too few of {crashes.Count} named right. {missed}");
            Assert.True(crashes.Count(static c => c.OriginFound) >= origin * crashes.Count, $"Too few of {crashes.Count} followed back. {missed}");
        }
    }

    // Without the heap the dump shows fewer of the values, but what it does show is no other value.
    [Theory]
    [MemberData(nameof(Variants))]
    public void What_was_null_is_never_named_wrong_on_a_dump_without_the_heap(string id)
    {
        (CorpusCase corpusCase, DumpVariant variant) = CorpusCase.LoadVariant(id);

        Score(corpusCase, variant.Path);
    }

    private static IReadOnlyList<CrashResult> Score(CorpusCase corpusCase, string dump)
    {
        EvaluationReport evaluation = Evaluator.Evaluate(
            [new Evaluation.CorpusCase(corpusCase.Directory, corpusCase.Parsed)],
            (_, cancellationToken) => AnalysisRunner.CreateDefault().Analyze(dump, new AnalysisOptions { Dump = corpusCase.OpenOptions }, cancellationToken),
            ToolInfo.Current,
            TestContext.Current.CancellationToken);

        CaseResult result = Assert.Single(evaluation.Cases);
        Assert.Null(result.Error);
        Assert.Empty(result.Crashes.Where(static c => c.Verdict == CrashVerdict.Wrong).Select(static c => Shown(c, $"{c.Expression}, from {string.Join(", ", c.Named)}")));
        return result.Crashes;
    }

    // A program that is held out measures the analysis only as long as nobody has read what the analysis says of it.
    private static string Shown(CrashResult crash, string found) => crash.HeldOut ? "a program held out" : $"{crash.Program} {found}";
}
