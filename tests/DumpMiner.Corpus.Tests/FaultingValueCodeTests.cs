// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using DumpMiner.Evaluation;

namespace DumpMiner.Tests.Corpus;

/// <summary>What was null or zero, in dumps that hold only a part of the code that ran.</summary>
public sealed class FaultingValueCodeTests : FaultingValueChecks
{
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

                IReadOnlyList<CrashResult> crashes = Score(corpusCase, copy, OnlyWhatWasNull);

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

        // In the small dumps also with the few instructions that gave the value, and not the other ways which lead to them.
        ((int, int) Before, (int, int) After) few = ((20, 60), (15, 60));
        foreach ((string path, var part) in ((string[])[corpusCase.DumpPath, .. corpusCase.Variants.Select(static v => v.Path)]).SelectMany(p => parts.Select(part => (p, part)))
            .Concat(corpusCase.Variants.Select(v => (v.Path, few))))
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
                AssertSame(corpusCase, Score(corpusCase, copy, OnlyWhatWasNull));
            }
            finally
            {
                File.Delete(copy);
            }
        }
    }
}
