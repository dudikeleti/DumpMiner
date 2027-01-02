// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Code;
using DumpMiner.Dumps;
using DumpMiner.Evaluation;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// What the analysis says was null or zero in the crash programs and the crash shapes, against their labels. The tests are in several
/// classes, which run at the same time.
/// </summary>
public abstract class FaultingValueChecks
{
    // The statements that use several values the same way, which the code tells apart less often, are measured on their own.
    private const string Mixed = "MixedShapes";

    // So are those whose value one method passes on to the next: optimized code takes a method that ends with a call off the
    // stack, and with it what the value was there.
    private const string PassedOn = "PassedOnShapes";

    // And those that crash after a loop which ran so long that the runtime replaced their code meanwhile: the new code holds less of
    // what was before the loop. They are 16, and each floor leaves one more of them out than the least of the measured dumps.
    private const string LongLoop = "LongLoopShapes";

    // And those that take a value back out of a task. Which value that was shows only in the code from where the method got it, so
    // a part of the code leaves hardly any. They are 17, and each floor leaves one more of them out than the least of the measured dumps.
    private const string Tasks = "TaskShapes";

    // And, in dumps with a part of the code, those that got the value from something the compiler left out: where that had it from shows
    // only in the rest of the code. Where the objects have moved too, so it is with those that reach the value by an address. They are 6 and 8.
    private const string HandedOn = "HandedOnShapes";
    private const string Refs = "RefShapes";

    /// <summary>The rule that says what was null: all that is asked of a dump without some of its parts, since the others take almost as long.</summary>
    private protected static readonly IReadOnlySet<string> OnlyWhatWasNull = new HashSet<string>(StringComparer.Ordinal) { "DM0001" };

    // A boxed number ends where its type says. Where the dump lacks that type, the object behind the number is not found.
    private protected const string BehindBoxedNumber = "MixedShapes.OutOfBoxInArray";

    /// <summary>
    /// The least share of a dump's crashes, by how their code was compiled, whose value must be named right and followed
    /// back to where it came from. Naming a wrong one is never allowed.
    /// </summary>
    private protected static readonly Dictionary<string, (double Right, double Origin)> Floors = new(StringComparer.Ordinal)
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
        ["crash-shapes-debug." + Mixed] = (0.97, 0.93),
        ["crash-shapes-release." + Mixed] = (0.93, 0.89),
        ["crash-shapes-optimized." + Mixed] = (0.80, 0.77),
        ["crash-shapes-hot." + Mixed] = (0.72, 0.69),
        ["crash-shapes-debug." + PassedOn] = (0.94, 0.80),
        ["crash-shapes-release." + PassedOn] = (0.94, 0.80),
        ["crash-shapes-optimized." + PassedOn] = (0.82, 0.36),
        ["crash-shapes-hot." + PassedOn] = (0.82, 0.39),
        ["crash-shapes-debug." + LongLoop] = (0.85, 0.85),
        ["crash-shapes-release." + LongLoop] = (0.85, 0.85),
        ["crash-shapes-optimized." + LongLoop] = (0.64, 0.64),
        ["crash-shapes-hot." + LongLoop] = (0.64, 0.64),
        ["crash-shapes-release-moved"] = (0.96, 0.94),
        ["crash-shapes-optimized-moved"] = (0.92, 0.90),
        ["crash-shapes-hot-moved"] = (0.86, 0.85),
        ["crash-shapes-release-moved." + Mixed] = (0.93, 0.89),
        ["crash-shapes-optimized-moved." + Mixed] = (0.75, 0.72),
        ["crash-shapes-hot-moved." + Mixed] = (0.66, 0.63),
        ["crash-shapes-release-moved." + PassedOn] = (0.94, 0.80),
        ["crash-shapes-optimized-moved." + PassedOn] = (0.82, 0.31),
        ["crash-shapes-hot-moved." + PassedOn] = (0.67, 0.32),
        ["crash-shapes-release-moved." + LongLoop] = (0.71, 0.71),
        ["crash-shapes-optimized-moved." + LongLoop] = (0.50, 0.50),
        ["crash-shapes-hot-moved." + LongLoop] = (0.50, 0.50),
        ["crash-shapes-optimized-moved." + Tasks] = (0.41, 0.35),
        ["crash-shapes-hot-moved." + Tasks] = (0.52, 0.47),
    };

    /// <summary>
    /// The floors that are lower for the heap dumps that .NET 10 writes on Windows. They hold a method's machine code only
    /// next to where a frame stopped, so what an instruction before that did is not known.
    /// </summary>
    private static readonly Dictionary<string, (double Right, double Origin)> FloorsWithPartOfTheCode = new(StringComparer.Ordinal)
    {
        ["crash-programs-optimized"] = (0.85, 0.60),
        // Most dumps name 40 of the 46, and about one in 15 names 39: what the JIT compiles again is not the same in each run.
        ["crash-programs-hot"] = (0.82, 0.60),
        // A copy of the Linux dump names one of the 35 less.
        ["crash-usages-optimized"] = (OperatingSystem.IsWindows() ? 0.90 : 0.88, 0.60),
        ["crash-shapes-debug"] = (0.96, 0.94),
        ["crash-shapes-release"] = (0.94, 0.92),
        ["crash-shapes-optimized"] = (0.88, 0.86),
        ["crash-shapes-hot"] = (0.83, 0.82),
        ["crash-shapes-debug." + Mixed] = (0.85, 0.85),
        ["crash-shapes-release." + Mixed] = (0.60, 0.60),
        ["crash-shapes-optimized." + Mixed] = (0.45, 0.45),
        ["crash-shapes-hot." + Mixed] = (0.40, 0.40),
        ["crash-shapes-debug." + PassedOn] = (0.84, 0.63),
        ["crash-shapes-release." + PassedOn] = (0.68, 0.42),
        ["crash-shapes-optimized." + PassedOn] = (0.53, 0.15),
        ["crash-shapes-hot." + PassedOn] = (0.46, 0.15),
        ["crash-shapes-debug." + LongLoop] = (0.85, 0.85),
        ["crash-shapes-release." + LongLoop] = (0.64, 0.64),
        ["crash-shapes-optimized." + LongLoop] = (0.64, 0.64),
        ["crash-shapes-hot." + LongLoop] = (0.64, 0.64),
        ["crash-shapes-optimized." + Tasks] = (0.29, 0.23),
        ["crash-shapes-hot." + Tasks] = (0, 0),
        ["crash-shapes-optimized." + HandedOn] = (0, 0),
        ["crash-shapes-hot." + HandedOn] = (0, 0),
        ["crash-shapes-release-moved"] = (0.93, 0.91),
        ["crash-shapes-optimized-moved"] = (0.85, 0.83),
        // Of the 226, 173 are named in each of 17 dumps, and 14 more in some of them: the more of the framework's code the JIT puts in
        // place, the longer a method's start, which is then not in the part that is there.
        ["crash-shapes-hot-moved"] = (0.76, 0.75),
        ["crash-shapes-release-moved." + Mixed] = (0.60, 0.60),
        ["crash-shapes-optimized-moved." + Mixed] = (0.43, 0.43),
        ["crash-shapes-hot-moved." + Mixed] = (0.34, 0.34),
        ["crash-shapes-release-moved." + PassedOn] = (0.68, 0.42),
        ["crash-shapes-optimized-moved." + PassedOn] = (0.53, 0.10),
        ["crash-shapes-hot-moved." + PassedOn] = (0.39, 0.07),
        ["crash-shapes-release-moved." + LongLoop] = (0.64, 0.64),
        ["crash-shapes-optimized-moved." + LongLoop] = (0.14, 0.14),
        ["crash-shapes-hot-moved." + LongLoop] = (0.14, 0.14),
        ["crash-shapes-optimized-moved." + Tasks] = (0.23, 0.17),
        ["crash-shapes-hot-moved." + Tasks] = (0, 0),
        ["crash-shapes-optimized-moved." + HandedOn] = (0, 0),
        ["crash-shapes-hot-moved." + HandedOn] = (0, 0),
        ["crash-shapes-optimized-moved." + Refs] = (0, 0),
        ["crash-shapes-hot-moved." + Refs] = (0, 0),
    };

    /// <summary>
    /// The floors that are lower still for the heap dumps that .NET 8 writes on Windows. They also lack which IL the machine
    /// code of a method that was compiled again is of, so only what the whole method leaves no doubt about is named.
    /// </summary>
    private static readonly Dictionary<string, (double Right, double Origin)> FloorsWithoutMaps = new(StringComparer.Ordinal)
    {
        ["crash-programs-hot"] = (0.40, 0.36),
        ["crash-usages-optimized"] = (0.85, 0.60),
        ["crash-usages-hot"] = (0.65, 0.60),
        ["crash-shapes-debug"] = (0.94, 0.92),
        ["crash-shapes-hot"] = (0.67, 0.63),
        ["crash-shapes-hot." + Mixed] = (0.28, 0.28),
        // The method that passed the value on was compiled again too, so what it got it from is known of hardly any.
        ["crash-shapes-hot." + PassedOn] = (0.21, 0),
        ["crash-shapes-release." + LongLoop] = (0.53, 0.53),
        ["crash-shapes-hot." + LongLoop] = (0.14, 0.14),
        ["crash-shapes-hot-moved"] = (0.65, 0.61),
        ["crash-shapes-hot-moved." + Mixed] = (0.27, 0.27),
        ["crash-shapes-hot-moved." + PassedOn] = (0.21, 0),
        ["crash-shapes-release-moved." + LongLoop] = (0.53, 0.53),
    };

    /// <summary>
    /// The floors for the minidumps of Linux, which hold the stacks, the code and what the runtime keeps of some types, and no
    /// object of the heap. Of the other types they have what lies in a page of memory that is written for another reason. That
    /// is another part in each run of the same program: a type that many of the statements use can be missing. So each floor is a few
    /// points below the least of more than 200 dumps, made with .NET 8, 10 and 11.
    /// </summary>
    private protected static readonly Dictionary<string, (double Right, double Origin)> FloorsWithoutTheHeap = new(StringComparer.Ordinal)
    {
        ["crash-programs-debug"] = (0.78, 0.78),
        ["crash-programs-release"] = (0.58, 0.58),
        ["crash-programs-optimized"] = (0.73, 0.73),
        ["crash-programs-hot"] = (0.70, 0.70),
        ["crash-comparisons-debug"] = (0.90, 0.90),
        ["crash-comparisons-release"] = (0.90, 0.90),
        ["crash-comparisons-optimized"] = (0.90, 0.90),
        ["crash-comparisons-hot"] = (0.90, 0.90),
        ["crash-usages-debug"] = (0.88, 0.88),
        ["crash-usages-release"] = (0.85, 0.85),
        ["crash-usages-optimized"] = (0.88, 0.88),
        ["crash-usages-hot"] = (0.85, 0.85),
        ["crash-shapes-debug"] = (0.83, 0.81),
        ["crash-shapes-release"] = (0.60, 0.58),
        ["crash-shapes-optimized"] = (0.80, 0.79),
        ["crash-shapes-hot"] = (0.35, 0.35),
        ["crash-shapes-debug." + Mixed] = (0.88, 0.84),
        ["crash-shapes-release." + Mixed] = (0.43, 0.42),
        ["crash-shapes-optimized." + Mixed] = (0.58, 0.56),
        ["crash-shapes-hot." + Mixed] = (0.22, 0.22),
        ["crash-shapes-debug." + PassedOn] = (0.74, 0.57),
        ["crash-shapes-release." + PassedOn] = (0.64, 0.32),
        ["crash-shapes-optimized." + PassedOn] = (0.70, 0.28),
        ["crash-shapes-hot." + PassedOn] = (0.64, 0.28),
        ["crash-shapes-debug." + LongLoop] = (0.78, 0.78),
        ["crash-shapes-release." + LongLoop] = (0.42, 0.42),
        ["crash-shapes-optimized." + LongLoop] = (0.50, 0.50),
        ["crash-shapes-hot." + LongLoop] = (0.21, 0.21),
        ["crash-shapes-release-moved"] = (0.60, 0.58),
        ["crash-shapes-optimized-moved"] = (0.79, 0.78),
        ["crash-shapes-hot-moved"] = (0.35, 0.35),
        ["crash-shapes-release-moved." + Mixed] = (0.43, 0.42),
        ["crash-shapes-optimized-moved." + Mixed] = (0.58, 0.56),
        ["crash-shapes-hot-moved." + Mixed] = (0.22, 0.22),
        ["crash-shapes-release-moved." + PassedOn] = (0.64, 0.32),
        ["crash-shapes-optimized-moved." + PassedOn] = (0.70, 0.28),
        ["crash-shapes-hot-moved." + PassedOn] = (0.64, 0.28),
        ["crash-shapes-release-moved." + LongLoop] = (0.07, 0.07),
        ["crash-shapes-optimized-moved." + LongLoop] = (0.50, 0.50),
        ["crash-shapes-hot-moved." + LongLoop] = (0.21, 0.21),
    };

    // What is named in each whole dump, which all of the classes compare with.
    private static readonly ConcurrentDictionary<string, Lazy<IReadOnlyList<CrashResult>>> _whole = new(StringComparer.Ordinal);

    public static TheoryData<string> Cases => CorpusCase.CrashIds();

    public static TheoryData<string> Variants => CorpusCase.CrashVariantIds();

    public static TheoryData<string> ReleaseShapes => CorpusCase.CrashIds("crash-shapes-release.");

    /// <summary>The program's files, and that of a library which it calls, as a machine can lack them.</summary>
    private protected static readonly string[] Program = ["DumpMiner.CrashPrograms", "DumpMiner.CrashPrograms.Debug"];

    /// <inheritdoc cref="Program"/>
    private protected static readonly string[] Library = ["DumpMiner.CrashContract"];

    private protected static void AssertSameWithout(CorpusCase corpusCase, string dump, List<(ulong Start, ulong End)> away, params string[] files)
    {
        string copy = Path.Combine(Path.GetTempPath(), $"dumpminer-{Guid.NewGuid():N}.dmp");
        try
        {
            File.Copy(dump, copy);
            if (away.Count > 0)
            {
                DumpMemory.Hide(copy, away);
            }

            foreach (string file in files)
            {
                DumpMemory.Rename(copy, $"{file}.dll", $"{file}.old");
            }

            AssertSame(corpusCase, Score(corpusCase, copy, OnlyWhatWasNull));
        }
        finally
        {
            File.Delete(copy);
        }
    }

    private protected static List<(ulong Start, ulong End)> AwayFromFrames(CorpusCase corpusCase, string dump, bool withMaps)
    {
        using DumpSession session = DumpSession.Open(dump, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        return [.. CorpusCase.CodeAwayFromFrames(session), .. withMaps ? [] : Maps(session, all: dump != corpusCase.DumpPath)];
    }

    // The runtime's records of the heap's segments, which are not read when any of one is not there.
    private protected static List<(ulong Start, ulong End)> Segments(CorpusCase corpusCase)
    {
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        return [.. session.Runtime!.Heap.Segments.Select(static s => (s.Address, s.Address + sizeof(ulong)))];
    }

    // The maps from machine code to IL that .NET 8 leaves out of a heap dump of Windows, where it writes that of a method's first
    // code only. A minidump does not tell which code of a method was the first, so either all maps are taken out of one or none.
    private protected static IEnumerable<(ulong Start, ulong End)> Maps(DumpSession session, bool all)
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

    private protected static IReadOnlyList<CrashResult> Score(CorpusCase corpusCase, string dump, IReadOnlySet<string>? rules = null)
    {
        EvaluationReport evaluation = Evaluator.Evaluate(
            [new Evaluation.CorpusCase(corpusCase.Directory, corpusCase.Parsed)],
            (_, cancellationToken) => AnalysisRunner.CreateDefault().Analyze(dump, new AnalysisOptions { Dump = corpusCase.OpenOptions, RuleIds = rules }, cancellationToken),
            ToolInfo.Current,
            TestContext.Current.CancellationToken);

        CaseResult result = Assert.Single(evaluation.Cases);
        Assert.Null(result.Error);
        Assert.Equal(0, result.FailedSearches);
        string wrong = string.Join("; ", result.Crashes.Where(static c => c.Verdict == CrashVerdict.Wrong).Select(static c => Shown(c, $"{c.Expression}, from {string.Join(", ", c.Named)}")));
        Assert.True(wrong.Length == 0, $"Named wrong: {wrong}");
        return result.Crashes;
    }

    // A label tells which field was null, but not of which object. The whole dump tells that, where the value can be read. An
    // answer that starts at another place, such as the argument that the field was passed as, says it in other words. One that
    // leaves open what the dump does not name says less, and no other thing.
    private protected static void AssertSame(CorpusCase corpusCase, IReadOnlyList<CrashResult> crashes)
    {
        IReadOnlyList<CrashResult> whole = _whole.GetOrAdd(corpusCase.Id, _ => new(() => Score(corpusCase, corpusCase.DumpPath))).Value;
        string other = string.Join("; ", crashes.Join(whole, static c => c.Program, static c => c.Program, static (Less, All) => (Less, All))
            .Where(static c => c is { Less.Named: [var less, ..], All.Named: [var all, ..] } && less == all && !Fits(c.Less.Expression!, c.All.Expression!)).Select(static c => Shown(c.Less, $"{c.Less.Expression}, and in the whole dump {c.All.Expression}")));
        Assert.True(other.Length == 0, $"Named otherwise: {other}");

        static bool Fits(string less, string all) =>
            Regex.IsMatch(all, $"^{Regex.Escape(less).Replace(ExpressionText.Unnamed, ".*", StringComparison.Ordinal).Replace(Regex.Escape(ExpressionText.Nameless), ".*", StringComparison.Ordinal)}$", RegexOptions.CultureInvariant);
    }

    // The first of the tables that has a kind gives its floor; where none does, all must be named. A set of statements is a kind of
    // its own where a table has a floor for it.
    private protected static void AssertNamed(CorpusCase corpusCase, List<CrashResult> crashes, Dictionary<string, (double Right, double Origin)>[] floors)
    {
        // A garbage collection brings what the code of a debug build holds up to date, so that it costs nothing there.
        string scenario = corpusCase.Scenario.Replace("debug-moved", "debug", StringComparison.Ordinal);
        foreach (IGrouping<string, CrashResult> kind in crashes.GroupBy(c => $"{scenario}.{c.Program.Split('.')[0]}" is var set && floors.Any(f => f.ContainsKey(set)) ? set : scenario))
        {
            int count = kind.Count();
            (double right, double origin) = floors.FirstOrDefault(f => f.ContainsKey(kind.Key))?[kind.Key] ?? (1, 1);
            string missed = string.Join("; ", kind.Where(static c => c is not { Verdict: CrashVerdict.Right, OriginFound: true }).Select(static c => Shown(c, $"{c.Verdict}: {c.Expression ?? "nothing"}")));
            Assert.True(kind.Count(static c => c.Verdict == CrashVerdict.Right) >= right * count, $"Too few of {count} named right. {missed}");
            Assert.True(kind.Count(static c => c.OriginFound) >= origin * count, $"Too few of {count} followed back. {missed}");
        }
    }

    private protected static Dictionary<string, (double Right, double Origin)>[] WithPartOfTheCode(CorpusCase corpusCase) =>
        corpusCase.RuntimeMajorVersion < 9 ? [FloorsWithoutMaps, FloorsWithPartOfTheCode, Floors] : [FloorsWithPartOfTheCode, Floors];

    // A program that is held out measures the analysis only as long as nobody has read what the analysis says of it.
    private protected static string Shown(CrashResult crash, string found) => crash.HeldOut ? "a program held out" : $"{crash.Program} {found}";
}
