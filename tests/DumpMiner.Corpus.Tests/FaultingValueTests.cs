// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Code;
using DumpMiner.Dumps;
using DumpMiner.Evaluation;
using Microsoft.Diagnostics.Runtime;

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
        ["crash-shapes-optimized"] = (0.88, 0.86),
        ["crash-shapes-hot"] = (0.83, 0.82),
    };

    /// <summary>
    /// The floors for hot code in the heap dumps that .NET 8 writes on Windows. They also lack which IL the machine code of a
    /// method that was compiled again is of, so only what the whole method leaves no doubt about is named.
    /// </summary>
    private static readonly Dictionary<string, (double Right, double Origin)> FloorsWithoutMaps = new(StringComparer.Ordinal)
    {
        ["crash-shapes-hot"] = (0.67, 0.63),
    };

    public static TheoryData<string> Cases => CorpusCase.CrashIds();

    public static TheoryData<string> Shapes => CorpusCase.CrashIds("crash-shapes-");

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
            bool partOfTheCode = OperatingSystem.IsWindows() && corpusCase.RuntimeMajorVersion is 8 or 10;
            (double right, double origin) = (partOfTheCode ? FloorWithPartOfTheCode(corpusCase) : null) ?? Floors.GetValueOrDefault(corpusCase.Scenario, (1, 1));
            AssertNamed(crashes, right, origin);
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

    // The same for the other dumps, with the code that .NET 10 leaves out of a heap dump on Windows, and every version out of a
    // minidump there, taken out of a copy.
    [Theory]
    [MemberData(nameof(Shapes))]
    public void What_was_null_is_never_named_wrong_from_a_part_of_the_code(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux core only.");
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Architecture == "x64", "Registers and arguments are read on x64 only.");
        (double right, double origin) = FloorWithPartOfTheCode(corpusCase)!.Value;
        foreach (string path in (string[])[corpusCase.DumpPath, .. corpusCase.Variants.Select(static v => v.Path)])
        {
            List<(ulong Start, ulong End)> away = AwayFromFrames(corpusCase, path);
            Assert.NotEmpty(away);
            string copy = Path.Combine(Path.GetTempPath(), $"dumpminer-{Guid.NewGuid():N}.dmp");
            try
            {
                File.Copy(path, copy);
                DumpMemory.Hide(copy, away);

                List<CrashResult> crashes = [.. Score(corpusCase, copy).Where(static c => !c.Trap)];

                if (path == corpusCase.DumpPath)
                {
                    AssertNamed(crashes, right, origin);
                }
            }
            finally
            {
                File.Delete(copy);
            }
        }
    }

    // The code of each method that a stack stopped in, but for the bytes next to where: as many as the runtime writes.
    private static List<(ulong Start, ulong End)> AwayFromFrames(CorpusCase corpusCase, string dump)
    {
        const ulong Kept = 15;
        using DumpSession session = DumpSession.Open(dump, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ulong[] stops = [.. session.Runtime!.Threads.SelectMany(static t => ThreadWalk.Frames(t)).Where(static f => f.Method is not null).Select(static f => f.InstructionPointer).Distinct().Order()];
        List<(ulong, ulong)> away = [];
        foreach ((ulong start, ulong size) in stops.SelectMany(s => NativeCode.Regions(session, s)).Distinct())
        {
            ulong from = start;
            foreach (ulong stop in stops.Where(s => s - start < size))
            {
                if (stop - Kept > from)
                {
                    away.Add((from, stop - Kept));
                }

                from = stop + Kept;
            }

            if (from < start + size)
            {
                away.Add((from, start + size));
            }
        }

        return [.. away, .. Maps(session, all: dump != corpusCase.DumpPath)];
    }

    // The maps from machine code to IL that .NET 8 leaves out of a heap dump of Windows, where it writes that of a method's first
    // code only. A minidump does not tell which code of a method was the first, so all maps are taken out of one.
    private static IEnumerable<(ulong Start, ulong End)> Maps(DumpSession session, bool all)
    {
        IDataReader memory = session.Target.DataReader;
        foreach (ClrStackFrame frame in session.Runtime!.Threads.SelectMany(static t => ThreadWalk.Frames(t)))
        {
            // The runtime's record of the code is right before it, and starts with where the map is.
            if (frame.Method is { } method
                && (all ? session.Dac?.CodeHeaderAt(frame.InstructionPointer)?.Start : CorpusCase.LaterCode(session, frame.InstructionPointer, method.MethodDesc)) is { } start
                && memory.ReadPointer(memory.ReadPointer(start - 8)) is var map and not 0)
            {
                yield return (map, map + 8);
            }
        }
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
        string wrong = string.Join("; ", result.Crashes.Where(static c => c.Verdict == CrashVerdict.Wrong).Select(static c => Shown(c, $"{c.Expression}, from {string.Join(", ", c.Named)}")));
        Assert.True(wrong.Length == 0, $"Named wrong: {wrong}");
        return result.Crashes;
    }

    private static (double Right, double Origin)? FloorWithPartOfTheCode(CorpusCase corpusCase) =>
        (corpusCase.RuntimeMajorVersion < 9 && FloorsWithoutMaps.TryGetValue(corpusCase.Scenario, out (double, double) floor)) || FloorsWithPartOfTheCode.TryGetValue(corpusCase.Scenario, out floor)
            ? floor
            : null;

    private static void AssertNamed(List<CrashResult> crashes, double right, double origin)
    {
        string missed = string.Join("; ", crashes.Where(static c => c is not { Verdict: CrashVerdict.Right, OriginFound: true }).Select(static c => Shown(c, $"{c.Verdict}: {c.Expression ?? "nothing"}")));
        Assert.True(crashes.Count(static c => c.Verdict == CrashVerdict.Right) >= right * crashes.Count, $"Too few of {crashes.Count} named right. {missed}");
        Assert.True(crashes.Count(static c => c.OriginFound) >= origin * crashes.Count, $"Too few of {crashes.Count} followed back. {missed}");
    }

    // A program that is held out measures the analysis only as long as nobody has read what the analysis says of it.
    private static string Shown(CrashResult crash, string found) => crash.HeldOut ? "a program held out" : $"{crash.Program} {found}";
}
