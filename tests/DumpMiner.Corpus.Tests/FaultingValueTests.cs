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

/// <summary>What the analysis says was null or zero in the crash programs and the crash shapes, against their labels.</summary>
public sealed class FaultingValueTests
{
    // The statements that use several values the same way, which the code tells apart less often, are measured on their own.
    private const string Mixed = "MixedShapes";

    // So are those whose value one method passes on to the next: optimized code takes a method that ends with a call off the
    // stack, and with it what the value was there.
    private const string PassedOn = "PassedOnShapes";

    // And those that crash after a loop which ran so long that the runtime replaced their code meanwhile: the new code holds less of
    // what was before the loop. They are 15, and each floor leaves one more of them out than the least of the measured dumps.
    private const string LongLoop = "LongLoopShapes";

    // A boxed number ends where its type says. Where the dump lacks that type, the object behind the number is not found.
    private const string BehindBoxedNumber = "MixedShapes.OutOfBoxInArray";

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
    };

    /// <summary>
    /// The floors that are lower for the heap dumps that .NET 10 writes on Windows. They hold a method's machine code only
    /// next to where a frame stopped, so what an instruction before that did is not known.
    /// </summary>
    private static readonly Dictionary<string, (double Right, double Origin)> FloorsWithPartOfTheCode = new(StringComparer.Ordinal)
    {
        ["crash-programs-optimized"] = (0.85, 0.60),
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
        ["crash-shapes-release-moved"] = (0.93, 0.91),
        ["crash-shapes-optimized-moved"] = (0.85, 0.83),
        ["crash-shapes-hot-moved"] = (0.79, 0.78),
        ["crash-shapes-release-moved." + Mixed] = (0.60, 0.60),
        ["crash-shapes-optimized-moved." + Mixed] = (0.43, 0.43),
        ["crash-shapes-hot-moved." + Mixed] = (0.34, 0.34),
        ["crash-shapes-release-moved." + PassedOn] = (0.68, 0.42),
        ["crash-shapes-optimized-moved." + PassedOn] = (0.53, 0.10),
        ["crash-shapes-hot-moved." + PassedOn] = (0.39, 0.07),
        ["crash-shapes-release-moved." + LongLoop] = (0.64, 0.64),
        ["crash-shapes-optimized-moved." + LongLoop] = (0.14, 0.14),
        ["crash-shapes-hot-moved." + LongLoop] = (0.14, 0.14),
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
        ["crash-shapes-release." + LongLoop] = (0.57, 0.57),
        ["crash-shapes-hot." + LongLoop] = (0.14, 0.14),
        ["crash-shapes-hot-moved"] = (0.65, 0.61),
        ["crash-shapes-hot-moved." + Mixed] = (0.27, 0.27),
        ["crash-shapes-hot-moved." + PassedOn] = (0.21, 0),
        ["crash-shapes-release-moved." + LongLoop] = (0.57, 0.57),
    };

    /// <summary>
    /// The floors for the minidumps of Linux, which hold the stacks, the code and what the runtime keeps of some types, and no
    /// object of the heap. Of the other types they have what lies in a page of memory that is written for another reason. That
    /// is another part in each run of the same program: a type that many of the statements use can be missing. So each floor is a few
    /// points below the least of more than 200 dumps, made with .NET 8, 10 and 11.
    /// </summary>
    private static readonly Dictionary<string, (double Right, double Origin)> FloorsWithoutTheHeap = new(StringComparer.Ordinal)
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

    private static readonly ConcurrentDictionary<string, IReadOnlyList<CrashResult>> _whole = new(StringComparer.Ordinal);

    public static TheoryData<string> Cases => CorpusCase.CrashIds();

    public static TheoryData<string> Variants => CorpusCase.CrashVariantIds();

    [Theory]
    [MemberData(nameof(Cases))]
    public void An_error_in_the_search_costs_only_the_value_and_is_told(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;

        // Without source lines the search fails once it has found something.
        var values = new FaultingValues(session, runtime, null!);
        Assert.Contains(
            runtime.Threads.Select(static t => (Thread: t, Exception: t.CurrentException)).Where(static t => t.Exception is not null),
            t => values.Of(t.Exception!, t.Thread) is null && values.ErrorOf(Hex.Address(t.Exception!.Address)) == nameof(NullReferenceException));
    }

    // The search goes from a value to where the code stored it, and on from there. Where that leads back, as in a method that goes on
    // with the next node in the variable that had the first, it once ended with the stack, and the process with it.
    [Theory]
    [MemberData(nameof(Cases))]
    public void What_was_null_is_found_with_little_of_the_stack(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        List<string?> found = Expressions();
        List<string?> foundWithLess = [];
        Exception? error = null;
        var thread = new Thread(() => error = Record.Exception(() => foundWithLess = Expressions()), maxStackSize: 512 * 1024);
        thread.Start();
        thread.Join();

        Assert.Null(error);
        Assert.True(found.SequenceEqual(foundWithLess), "Another value is named with a small stack.");

        List<string?> Expressions()
        {
            using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, cancellationToken);
            ClrRuntime runtime = session.Runtime!;
            using var sources = new SourceLines(session);
            var values = new FaultingValues(session, runtime, sources);
            return [.. runtime.Threads.Where(static t => t.CurrentException is not null).Select(t => values.Of(t.CurrentException!, t)?.Expression)];
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void What_was_null_is_never_named_wrong_and_mostly_named_right(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);

        List<CrashResult> crashes = [.. Score(corpusCase, corpusCase.DumpPath).Where(static c => !c.Trap)];

        // Registers and arguments are read on x64 only, so elsewhere much of the code says too little to name a value.
        if (crashes.Count > 0 && corpusCase.Architecture == "x64")
        {
            AssertNamed(corpusCase, crashes, OperatingSystem.IsWindows() && corpusCase.RuntimeMajorVersion is 8 or 10 ? WithPartOfTheCode(corpusCase) : [Floors]);
        }
    }

    // Without the heap the dump shows fewer of the values, but what it does show is no other value. The code and what the runtime
    // keeps of the types are mostly there, so most crashes are named; Windows leaves more of both out.
    [Theory]
    [MemberData(nameof(Variants))]
    public void What_was_null_is_never_named_wrong_on_a_dump_without_the_heap(string id)
    {
        (CorpusCase corpusCase, DumpVariant variant) = CorpusCase.LoadVariant(id);

        IReadOnlyList<CrashResult> crashes = Score(corpusCase, variant.Path);

        AssertSame(corpusCase, crashes);
        if (OperatingSystem.IsLinux() && corpusCase.Architecture == "x64")
        {
            AssertNamed(corpusCase, [.. crashes.Where(static c => !c.Trap)], [FloorsWithoutTheHeap]);
        }
    }

    // The same for the other dumps, with the code that .NET 10 leaves out of a heap dump on Windows, and every version out of a
    // minidump there, taken out of a copy. The minidumps that .NET 8 and 10 write there have the maps, and lack the basic types.
    // None of Windows tells where the heap's segments are, and so not always whether there was a garbage collection since: the
    // finder then gives no name that would be wrong if there was one.
    [Theory]
    [MemberData(nameof(Cases))]
    public void What_was_null_is_never_named_wrong_from_a_part_of_the_code(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux core only.");
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Architecture == "x64", "Registers and arguments are read on x64 only.");
        IReadOnlyList<(ulong Start, ulong End)> basicTypes = LackingBasicTypesTests.Memory(corpusCase);
        Assert.NotEmpty(basicTypes);
        IReadOnlyList<(ulong Start, ulong End)> segments = Segments(corpusCase);
        Assert.NotEmpty(segments);
        IReadOnlyList<CrashResult> before = [];
        foreach ((string path, bool withMaps, bool withBasicTypes, bool withSegments) in ((string, bool, bool, bool)[])[(corpusCase.DumpPath, false, true, true),
            .. corpusCase.Variants.SelectMany(static v => ((string, bool, bool, bool)[])[(v.Path, false, true, true), (v.Path, true, true, true), (v.Path, true, false, true), (v.Path, true, false, false)])])
        {
            List<(ulong Start, ulong End)> away = AwayFromFrames(corpusCase, path, withMaps);
            Assert.NotEmpty(away);
            away.AddRange([.. withBasicTypes ? [] : basicTypes, .. withSegments ? [] : segments]);

            string copy = Path.Combine(Path.GetTempPath(), $"dumpminer-{Guid.NewGuid():N}.dmp");
            try
            {
                File.Copy(path, copy);
                DumpMemory.Hide(copy, away);

                IReadOnlyList<CrashResult> crashes = Score(corpusCase, copy);

                AssertSame(corpusCase, crashes);
                if (path == corpusCase.DumpPath)
                {
                    AssertNamed(corpusCase, [.. crashes.Where(static c => !c.Trap)], WithPartOfTheCode(corpusCase));
                }

                // A number is read without the runtime's table of the basic types as well as with it, but where the crash needs what is behind one.
                if (!withBasicTypes && withSegments)
                {
                    string other = string.Join("; ", crashes.Zip(before).Where(static c => c.First.Verdict != c.Second.Verdict && c.First is not { Program: BehindBoxedNumber, Verdict: CrashVerdict.Silent }).Select(static c => Shown(c.First, $"{c.First.Verdict}, and with the basic types {c.Second.Verdict}")));
                    Assert.True(other.Length == 0, other);
                }

                before = crashes;
            }
            finally
            {
                File.Delete(copy);
            }
        }
    }

    // The same with more of the code, or with less before the instruction and more after it, for each crash another part: the
    // ways that lead to the instruction can be there or not, and so can what gave the value and the call that it was for.
    [Theory]
    [MemberData(nameof(Cases))]
    public void What_was_null_is_never_named_wrong_from_any_part_of_the_code(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux core only.");
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Architecture == "x64", "Registers and arguments are read on x64 only.");
        ((int, int) Before, (int, int) After)[] parts = [((15, 200), (15, 200)), ((0, 8), (15, 60))];
        foreach ((string path, var part) in ((string[])[corpusCase.DumpPath, .. corpusCase.Variants.Select(static v => v.Path)]).SelectMany(p => parts.Select(part => (p, part))))
        {
            List<(ulong Start, ulong End)> away;
            using (DumpSession session = DumpSession.Open(path, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
            {
                away = CorpusCase.CodeAwayFromFrames(session, part.Before, part.After);
            }

            Assert.NotEmpty(away);
            string copy = Path.Combine(Path.GetTempPath(), $"dumpminer-{Guid.NewGuid():N}.dmp");
            try
            {
                File.Copy(path, copy);
                DumpMemory.Hide(copy, away);
                AssertSame(corpusCase, Score(corpusCase, copy));
            }
            finally
            {
                File.Delete(copy);
            }
        }
    }

    // The same where the program is gone, as on another machine: the dump then lacks the code of what the compiler put into a
    // caller, such as a getter, and the finder may not take what is left for all there is.
    [Theory]
    [MemberData(nameof(Cases))]
    public void What_was_null_is_never_named_wrong_without_the_file_of_the_program(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Architecture == "x64", "Registers and arguments are read on x64 only.");
        bool[] nativeCode = OperatingSystem.IsLinux() ? [true, false] : [true];
        string[] paths = [corpusCase.DumpPath, .. corpusCase.Variants.Select(static v => v.Path)];
        List<(ulong Start, ulong End)> away = [];
        if (OperatingSystem.IsLinux())
        {
            // A dump has some of the program's code in it too, and these methods are so many and so small that it has all of
            // theirs. A minidump does not tell where, and it is of the same process.
            using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
            away = CorpusCase.IntermediateCodeAwayFromFrames(session);
            Assert.NotEmpty(away);
        }

        foreach ((string path, bool withNativeCode) in paths.SelectMany(p => nativeCode.Select(n => (p, n))))
        {
            AssertSameWithout(corpusCase, path, withNativeCode ? away : [.. away, .. AwayFromFrames(corpusCase, path, withMaps: true)], withProgram: false);
        }
    }

    // The same for a minidump that lacks what some of the calls reach, as each does by chance: that the dump does not tell the
    // method which returned a value is no sign that the value is of another expression.
    [Theory]
    [MemberData(nameof(Variants))]
    public void What_was_null_is_never_named_wrong_without_what_some_of_the_calls_reach(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux core only.");
        (CorpusCase corpusCase, DumpVariant variant) = CorpusCase.LoadVariant(id);
        Assert.SkipUnless(corpusCase.Architecture == "x64", "Registers and arguments are read on x64 only.");
        ulong[] cells;
        List<(ulong Start, ulong End)> code;
        using (DumpSession session = DumpSession.Open(variant.Path, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
        {
            cells = [.. CorpusCase.CellsOfCalls(session)];
        }

        using (DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
        {
            code = CorpusCase.IntermediateCodeAwayFromFrames(session);
        }

        Assert.NotEmpty(cells);
        for (int half = 0; half < 2; half++)
        {
            List<(ulong Start, ulong End)> away = [.. cells.Where((_, i) => i % 2 == half).Select(static c => (c, c + sizeof(ulong)))];
            AssertSameWithout(corpusCase, variant.Path, away);
            AssertSameWithout(corpusCase, variant.Path, [.. away, .. code], withProgram: false);
        }
    }

    // The same without the metadata of the modules, whose files are there. The runtime's data access library then does not tell
    // the whole name of a type, such as what a list is of.
    [Theory]
    [MemberData(nameof(Cases))]
    public void What_was_null_is_never_named_wrong_without_the_metadata_of_the_modules(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux core only.");
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Architecture == "x64", "Registers and arguments are read on x64 only.");
        List<(ulong Start, ulong End)> metadata;
        using (DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
        {
            metadata = [.. session.Runtime!.EnumerateModules().Where(static m => m.MetadataAddress != 0).Select(static m => (m.MetadataAddress, m.MetadataAddress + m.MetadataLength))];
        }

        Assert.NotEmpty(metadata);
        foreach (string dump in (string[])[corpusCase.DumpPath, .. corpusCase.Variants.Select(static v => v.Path)])
        {
            AssertSameWithout(corpusCase, dump, metadata);
        }
    }

    // The same with all of the code, and without one of the other things that dumps of Windows lack: the maps, or the basic types.
    // The code then tells what a value is of, and not which statement needed it, or which method a frame is of.
    [Theory]
    [MemberData(nameof(Cases))]
    public void What_was_null_is_never_named_wrong_without_the_maps_or_the_basic_types(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux core only.");
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Architecture == "x64", "Registers and arguments are read on x64 only.");
        List<(ulong Start, ulong End)> maps;
        using (DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
        {
            maps = [.. Maps(session, all: true)];
        }

        List<(ulong Start, ulong End)> basicTypes = [.. LackingBasicTypesTests.Memory(corpusCase)];
        Assert.NotEmpty(maps);
        Assert.NotEmpty(basicTypes);
        foreach (string dump in (string[])[corpusCase.DumpPath, .. corpusCase.Variants.Select(static v => v.Path)])
        {
            AssertSameWithout(corpusCase, dump, maps);
            AssertSameWithout(corpusCase, dump, basicTypes);
        }
    }

    // The same without what the runtime keeps of the program's structs: the name of a method then does not have the struct that it
    // is of.
    [Theory]
    [MemberData(nameof(Cases))]
    public void What_was_null_is_never_named_wrong_without_the_types_of_the_structs(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux core only.");
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Architecture == "x64", "Registers and arguments are read on x64 only.");
        List<(ulong Start, ulong End)> structs;
        using (DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
        {
            structs = [.. session.Runtime!.EnumerateModules().Where(CodeReader.IsOfProgram).SelectMany(static m => m.EnumerateTypeDefToMethodTableMap()).Select(static t => t.MethodTable)
                .Where(t => session.Runtime.GetTypeByMethodTable(t) is { IsValueType: true }).Select(static t => (t, t + LackingBasicTypesTests.MethodTableSize))];
        }

        Assert.NotEmpty(structs);
        foreach (string dump in (string[])[corpusCase.DumpPath, .. corpusCase.Variants.Select(static v => v.Path)])
        {
            AssertSameWithout(corpusCase, dump, structs);
        }
    }

    // The same with the first character alone of each text that is written in the code, and without the length of the program's
    // arrays: the rest of an object can be on a page that the dump lacks, and what is there is not all of the text.
    [Theory]
    [MemberData(nameof(Cases))]
    public void What_was_null_is_never_named_wrong_from_the_start_of_the_texts_and_arrays(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux core only.");
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Architecture == "x64", "Registers and arguments are read on x64 only.");
        List<(ulong Start, ulong End)> texts = [];
        List<(ulong Start, ulong End)> lengths = [];
        using (DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
        {
            foreach (ClrObject text in session.Runtime!.Heap.Segments.Where(static s => s.Kind is GCSegmentKind.Frozen or GCSegmentKind.Pinned).SelectMany(static s => s.EnumerateObjects()))
            {
                // A string is its method table, its length, then its characters.
                ulong characters = text.Address + sizeof(ulong) + sizeof(int);
                if (text.Type?.IsString == true && session.Runtime.DataTarget.DataReader.Read(text.Address + sizeof(ulong), out int length) && length > 1)
                {
                    texts.Add((characters + sizeof(char), characters + ((ulong)length * sizeof(char))));
                }
            }

            foreach (ClrObject array in session.Runtime.Heap.EnumerateObjects().Where(static o => o.IsArray && (o.Type!.Name == "System.Int32[]" || (o.Type.ComponentType is { } type && CodeReader.IsOfProgram(type.Module)))))
            {
                lengths.Add((array.Address + sizeof(ulong), array.Address + sizeof(ulong) + sizeof(int)));
            }
        }

        Assert.NotEmpty(texts);
        Assert.NotEmpty(lengths);
        foreach (string dump in (string[])[corpusCase.DumpPath, .. corpusCase.Variants.Select(static v => v.Path)])
        {
            // A core with more than 10,000 parts is not opened, and each place that is gone makes one more.
            foreach ((ulong, ulong)[] part in texts.Concat(lengths).Chunk(6_000))
            {
                AssertSameWithout(corpusCase, dump, [.. part]);
            }
        }
    }

    private static void AssertSameWithout(CorpusCase corpusCase, string dump, List<(ulong Start, ulong End)> away, bool withProgram = true)
    {
        string copy = Path.Combine(Path.GetTempPath(), $"dumpminer-{Guid.NewGuid():N}.dmp");
        try
        {
            File.Copy(dump, copy);
            if (away.Count > 0)
            {
                DumpMemory.Hide(copy, away);
            }

            foreach (string program in withProgram ? [] : (string[])["DumpMiner.CrashPrograms", "DumpMiner.CrashPrograms.Debug"])
            {
                DumpMemory.Rename(copy, $"{program}.dll", $"{program}.old");
            }

            AssertSame(corpusCase, Score(corpusCase, copy));
        }
        finally
        {
            File.Delete(copy);
        }
    }

    private static List<(ulong Start, ulong End)> AwayFromFrames(CorpusCase corpusCase, string dump, bool withMaps)
    {
        using DumpSession session = DumpSession.Open(dump, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        return [.. CorpusCase.CodeAwayFromFrames(session), .. withMaps ? [] : Maps(session, all: dump != corpusCase.DumpPath)];
    }

    // The runtime's records of the heap's segments, which are not read when any of one is not there.
    private static List<(ulong Start, ulong End)> Segments(CorpusCase corpusCase)
    {
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        return [.. session.Runtime!.Heap.Segments.Select(static s => (s.Address, s.Address + sizeof(ulong)))];
    }

    // The maps from machine code to IL that .NET 8 leaves out of a heap dump of Windows, where it writes that of a method's first
    // code only. A minidump does not tell which code of a method was the first, so either all maps are taken out of one or none.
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
        Assert.Equal(0, result.FailedSearches);
        string wrong = string.Join("; ", result.Crashes.Where(static c => c.Verdict == CrashVerdict.Wrong).Select(static c => Shown(c, $"{c.Expression}, from {string.Join(", ", c.Named)}")));
        Assert.True(wrong.Length == 0, $"Named wrong: {wrong}");
        return result.Crashes;
    }

    // A label tells which field was null, but not of which object. The whole dump tells that, where the value can be read. An
    // answer that starts at another place, such as the argument that the field was passed as, says it in other words. One that
    // leaves open what the dump does not name says less, and no other thing.
    private static void AssertSame(CorpusCase corpusCase, IReadOnlyList<CrashResult> crashes)
    {
        IReadOnlyList<CrashResult> whole = _whole.GetOrAdd(corpusCase.Id, _ => Score(corpusCase, corpusCase.DumpPath));
        string other = string.Join("; ", crashes.Join(whole, static c => c.Program, static c => c.Program, static (Less, All) => (Less, All))
            .Where(static c => c is { Less.Named: [var less, ..], All.Named: [var all, ..] } && less == all && !Fits(c.Less.Expression!, c.All.Expression!)).Select(static c => Shown(c.Less, $"{c.Less.Expression}, and in the whole dump {c.All.Expression}")));
        Assert.True(other.Length == 0, $"Named otherwise: {other}");

        static bool Fits(string less, string all) =>
            Regex.IsMatch(all, $"^{Regex.Escape(less).Replace(ExpressionText.Unnamed, ".*", StringComparison.Ordinal).Replace(Regex.Escape(ExpressionText.Nameless), ".*", StringComparison.Ordinal)}$", RegexOptions.CultureInvariant);
    }

    // The first of the tables that has a kind gives its floor; where none does, all must be named.
    private static void AssertNamed(CorpusCase corpusCase, List<CrashResult> crashes, Dictionary<string, (double Right, double Origin)>[] floors)
    {
        foreach (IGrouping<string, CrashResult> kind in crashes.GroupBy(c => c.Program.Split('.')[0] is (Mixed or PassedOn or LongLoop) and var set ? $"{corpusCase.Scenario}.{set}" : corpusCase.Scenario))
        {
            int count = kind.Count();
            string name = kind.Key.Replace("debug-moved", "debug", StringComparison.Ordinal);
            (double right, double origin) = floors.FirstOrDefault(f => f.ContainsKey(name))?[name] ?? (1, 1);
            lock (_whole)
            {
                File.AppendAllText(Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP") ?? Path.GetTempPath(), "floors.txt"), $"{(ReferenceEquals(floors[0], Floors) ? "heap" : ReferenceEquals(floors[^1], FloorsWithoutTheHeap) ? "mini" : "part")}\t{corpusCase.Id}\t{name}\t{count}\t{(double)kind.Count(static c => c.Verdict == CrashVerdict.Right) / count:0.000}\t{(double)kind.Count(static c => c.OriginFound) / count:0.000}\t{right}\t{origin}\n");
            }
        }

        foreach (IGrouping<string, CrashResult> kind in crashes.GroupBy(c => c.Program.Split('.')[0] is (Mixed or PassedOn or LongLoop) and var set ? $"{corpusCase.Scenario}.{set}" : corpusCase.Scenario))
        {
            int count = kind.Count();
            // A garbage collection brings what the code of a debug build holds up to date, so that it costs nothing there.
            string name = kind.Key.Replace("debug-moved", "debug", StringComparison.Ordinal);
            (double right, double origin) = floors.FirstOrDefault(f => f.ContainsKey(name))?[name] ?? (1, 1);
            string missed = string.Join("; ", kind.Where(static c => c is not { Verdict: CrashVerdict.Right, OriginFound: true }).Select(static c => Shown(c, $"{c.Verdict}: {c.Expression ?? "nothing"}")));
            Assert.True(kind.Count(static c => c.Verdict == CrashVerdict.Right) >= right * count, $"Too few of {count} named right. {missed}");
            Assert.True(kind.Count(static c => c.OriginFound) >= origin * count, $"Too few of {count} followed back. {missed}");
        }
    }

    private static Dictionary<string, (double Right, double Origin)>[] WithPartOfTheCode(CorpusCase corpusCase) =>
        corpusCase.RuntimeMajorVersion < 9 ? [FloorsWithoutMaps, FloorsWithPartOfTheCode, Floors] : [FloorsWithPartOfTheCode, Floors];

    // A program that is held out measures the analysis only as long as nobody has read what the analysis says of it.
    private static string Shown(CrashResult crash, string found) => crash.HeldOut ? "a program held out" : $"{crash.Program} {found}";
}
