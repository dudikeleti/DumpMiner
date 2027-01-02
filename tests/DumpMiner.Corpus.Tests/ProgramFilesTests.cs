// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using DumpMiner.Symbols;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// Dumps read on a computer that did not write them, which has none of the program's files where the dump records them:
/// what is missing is said, and with the folder that holds the files the analysis is the one of the computer that wrote
/// the dump.
/// </summary>
public sealed class ProgramFilesTests
{
    // The scenarios whose analysis reads the program's own code, such as which call releases a lock and what a thread sleeps
    // in, each with the rules that cannot say the same without that code: none where the rest of the dump tells enough.
    private static readonly Dictionary<string, string[]> Scenarios = new()
    {
        ["unhandled-exception"] = ["DM0001", "DM0002", "DM0015", "DM0016"],
        ["exceptions-being-handled"] = ["DM0001"],
        ["deadlock-through-signals"] = ["DM0003"],
        ["signals-in-progress"] = ["DM0003"],
        ["semaphore-lock-contention"] = ["DM0004"],
        ["semaphore-workers"] = ["DM0004"],
        ["finalizer-asleep"] = ["DM0005"],
        ["async-hang"] = [],
        ["timed-queries-in-progress"] = ["DM0011"],
        ["async-lock-leak"] = ["DM0010"],
        ["async-static-gate"] = ["DM0010"],
        ["async-waits"] = ["DM0010"],
        ["host-start-wait"] = ["DM0010"],
        ["sleeping-pool"] = [],
        ["dictionary-cache"] = ["DM0101"],
        ["replaced-tables"] = ["DM0101"],
        ["never-emptied-tables"] = ["DM0101"],
        ["emptied-tables"] = ["DM0101"],
        ["repeating-work-in-use"] = ["DM0105"],
        ["timer-leak-kinds"] = ["DM0105"],
        ["timer-leak-loops"] = ["DM0105"],
        ["assemblies-loaded-again"] = ["DM0201"],
    };

    private static readonly Regex NoName = new(@"\S*\.dll!0x[0-9a-f]{8}\S*");

    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static TheoryData<string> Cases => [.. Scenarios.Keys.SelectMany(CorpusCase.IdsOf)];

    public static TheoryData<string> AllCases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void With_the_programs_folder_the_analysis_is_that_of_the_computer_that_wrote_the_dump(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        AnalysisReport here = Analyze(corpusCase, corpusCase.DumpPath);
        ProgramFiles filesHere = Assert.IsType<ProgramFiles>(here.Dump!.ProgramFiles);

        // An assembly that the program loaded from memory is in no folder, and a heap dump of Windows lacks its code.
        Assert.All(filesHere.NotFound, static f => Assert.True(f.LoadedFromMemory == true && OperatingSystem.IsWindows(), f.Name));
        Assert.Equal((null, filesHere.Modules), (filesHere.Folder, filesHere.Readable + filesHere.NotFound.Sum(static f => f.Count)));

        using var moved = new MovedDump(corpusCase.DumpPath);
        string application = corpusCase.ProgramFile;
        AnalysisReport without = Analyze(corpusCase, moved.Path);
        ProgramFiles notHere = Assert.IsType<ProgramFiles>(without.Dump!.ProgramFiles);
        Assert.Equal((null, filesHere.Modules), (notHere.Folder, notHere.Modules));
        Assert.Contains(FromFile(application, otherBuild: false), notHere.NotFound);
        Assert.Equal(notHere.Modules - notHere.Readable, notHere.NotFound.Sum(static f => f.Count));
        HashSet<string> otherwise = SaidOtherwise(here, without);
        if (OperatingSystem.IsWindows() && !corpusCase.IsNetFramework)
        {
            // Other dumps hold the program's IL, or the pages of it that also hold what the runtime reads: which ones is up
            // to the build of the program.
            Assert.Superset(Scenarios[corpusCase.Scenario].ToHashSet(), otherwise);
        }

        string folder = ProgramFolder(corpusCase);
        AnalysisReport with = Analyze(corpusCase, moved.Path, folder);

        Assert.Equal(filesHere with { Folder = folder, NotFound = with.Dump!.ProgramFiles!.NotFound }, with.Dump.ProgramFiles);
        Assert.Equal(filesHere.NotFound, with.Dump.ProgramFiles.NotFound);
        Assert.Equal(Comparable(here), Comparable(with));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void What_only_the_programs_code_shows_is_not_ruled_out_without_it(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var without = new DumpWithoutCode(corpusCase);
        AnalysisReport here = Analyze(corpusCase, corpusCase.DumpPath);

        Assert.Equal(Scenarios[corpusCase.Scenario].ToHashSet(), SaidOtherwise(here, Analyze(corpusCase, without.Path)));

        // As a heap dump of Windows on such a computer, which has no names either.
        using var unnamed = new DumpWithoutCode(corpusCase, withNames: false);
        Assert.Superset(Scenarios[corpusCase.Scenario].ToHashSet(), SaidOtherwise(here, Analyze(corpusCase, unnamed.Path)));
    }

    /// <summary>A computer without the program's files often has none of the names in them either: a heap dump of Windows lacks those.</summary>
    [Theory]
    [MemberData(nameof(AllCases))]
    public void Without_the_names_of_the_program_no_problem_is_ruled_out_or_made_up_in_silence(string id)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "A dump of macOS has the program's files, so nothing is missing without them.");
        var corpusCase = CorpusCase.Load(id);
        using var without = new DumpWithoutCode(corpusCase, withNames: false);
        AnalysisReport here = Analyze(corpusCase, corpusCase.DumpPath);
        AnalysisReport there = Analyze(corpusCase, without.Path);

        Assert.All(here.Rules.Zip(there.Rules), rules =>
        {
            (RuleRun before, RuleRun after) = rules;
            int found = here.Findings.Count(f => f.RuleId == before.RuleId);
            Finding[] findings = [.. there.Findings.Where(f => f.RuleId == before.RuleId)];
            string what = $"{before.RuleId} was {before.Outcome} with {found} findings and is {after.Outcome} ({after.ReasonCode}) with {findings.Length}: {after.Message}";

            // The corpus's own program parses its command line with it, so it is on a stack; no check looks for its names.
            Assert.DoesNotContain("System.CommandLine.dll", after.Message ?? "", StringComparison.Ordinal);
            if (findings.Length == 0)
            {
                Assert.True(after.Outcome == before.Outcome || (after.Outcome, after.ReasonCode) is (RuleOutcome.Inconclusive, OutcomeReason.ImageNotFound), what);
                Assert.True(after.Outcome == before.Outcome || NamesMissingCode(after.Message), what);
            }
            else if (findings.Length < found)
            {
                // What a rule did find says nothing of what it cannot look for: the report lists each file that is missing.
                RuleDescriptor rule = AnalysisRunner.CreateDefault().Rules.Single(r => r.Id == before.RuleId);
                Assert.True(findings.All(f => NamesMissingCode(Said(there, f))) || there.Dump!.ProgramFiles!.NotFound.Any(f => KnownLibraries.Has(rule, f.Name)), what);
            }
            else if (findings.Length > found)
            {
                // A rule whose problem another rule's finding reports has one of its own once that rule cannot find it.
                Assert.True((found == 0 && before.Outcome == RuleOutcome.Found) || findings.Count(f => NamesMissingCode(Said(there, f))) >= findings.Length - found, what);
            }
        });

        static bool NamesMissingCode(string? text) => text?.Contains("either the dump nor this machine has the code of ", StringComparison.Ordinal) == true;
    }

    /// <summary>
    /// The fields of types without names are read from the runtime's records. For a runtime whose records are not known, such as
    /// a newer one, those types have no fields, and any rule can miss its problem.
    /// </summary>
    [Fact]
    public void Without_the_fields_of_the_program_either_no_problem_is_ruled_out()
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "A dump of macOS has the program's files, so nothing is missing without them.");
        var corpusCase = CorpusCase.Load(CorpusCase.IdsOf("async-hang")[0]);
        using var without = new DumpWithoutCode(corpusCase, withNames: false);
        using var session = DumpSession.Open(without.Path, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        using var state = new AnalysisState(session.Summary, session.Runtime!, TestContext.Current.CancellationToken) { Session = session };
        RuleDescriptor[] rules = [.. AnalysisRunner.CreateDefault().Rules.Where(static r => r.HeapAccess != HeapAccess.None)];
        Assert.False(session.LacksFields);
        Assert.All(rules, r => Assert.Null(state.Shortfall(r)));

        session.LacksFields = true;

        Assert.All(rules, r =>
        {
            (OutcomeReason code, string why) = Assert.NotNull(state.Shortfall(r));
            Assert.Equal(OutcomeReason.ImageNotFound, code);
            Assert.Contains(corpusCase.ProgramFile, why, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void An_assembly_loaded_from_memory_that_the_dump_lacks_is_told_from_a_missing_file()
    {
        var corpusCase = CorpusCase.Load(CorpusCase.IdsOf("assemblies-in-use")[0]);
        using var dump = new DumpWithoutImages(corpusCase);
        string extracted = Directory.CreateTempSubdirectory("dumpminer-extract-").FullName;
        try
        {
            using var session = DumpSession.Open(dump.Path, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
            ProgramFiles files = session.Summary.ProgramFiles!;
            ProgramFileNotFound assembly = Assert.Single(files.NotFound);
            Assert.True(assembly is { LoadedFromMemory: true, OtherBuildInFolder: false, Count: > 100 }, assembly.ToString());
            Assert.Equal(files.Modules - files.Readable, assembly.Count);

            var extractor = new ModuleExtractor(session);
            ModuleExtraction[] missing = [.. extractor.Extract(extractor.Modules, extracted, TestContext.Current.CancellationToken).Where(static e => !e.IsComplete)];
            Assert.Equal(assembly.Count, missing.Length);
            Assert.All(missing, static e => Assert.Contains(e.Notes, static n => n.StartsWith("The process loaded the module from memory", StringComparison.Ordinal)));
        }
        finally
        {
            Directory.Delete(extracted, recursive: true);
        }
    }

    [Fact]
    public void A_folder_with_another_build_of_the_program_is_said_to_hold_one()
    {
        var corpusCase = CorpusCase.Load(CorpusCase.IdsOf("async-lock-leak")[0]);
        using var moved = new MovedDump(corpusCase.DumpPath);
        string other = Directory.CreateTempSubdirectory("dumpminer-other-").FullName;
        try
        {
            // An assembly under the program's name.
            File.Copy(typeof(ProgramFilesTests).Assembly.Location, Path.Combine(other, "DumpMiner.Corpus.dll"));

            using var session = DumpSession.Open(moved.Path, corpusCase.OpenOptions with { ProgramFolder = other }, TestContext.Current.CancellationToken);

            Assert.Equal(FromFile("DumpMiner.Corpus.dll", otherBuild: true), session.Summary.ProgramFiles!.NotFound[0]);
        }
        finally
        {
            Directory.Delete(other, recursive: true);
        }
    }

    // Copies of one build differ in their signature, and so in the CheckSum that covers it.
    [Theory]
    [MemberData(nameof(Cases))]
    public void Another_copy_of_the_same_build_is_said_to_be_one_and_gives_no_headers_the_process_did_not_have(string id)
    {
        const int CheckSumInHeader = 64;
        var corpusCase = CorpusCase.Load(id);
        string application = corpusCase.ProgramFile;
        using var moved = new MovedDump(corpusCase.DumpPath);
        string folder = Directory.CreateTempSubdirectory("dumpminer-copy-").FullName;
        try
        {
            byte[] copy = File.ReadAllBytes(Path.Combine(ProgramFolder(corpusCase), application));
            PEHeaders headers = new(new MemoryStream(copy));
            uint checkSum = headers.PEHeader!.CheckSum;
            BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(headers.PEHeaderStartOffset + CheckSumInHeader), checkSum + 1);
            File.WriteAllBytes(Path.Combine(folder, application), copy);
            string sums = $"its header's CheckSum is 0x{checkSum + 1:x8}, not 0x{checkSum:x8}.";

            (ModuleImageInfo without, _) = ReadApplication(null);
            (ModuleImageInfo with, ModuleExtraction extraction) = ReadApplication(folder);

            Assert.Empty(with.Missing);
            Assert.Equal(ModuleFileSource.ProgramFolder, extraction.Source);
            bool read = without.Missing.Count > 0;
            Assert.Equal(read ? ModuleFileSource.ProgramFolder : ModuleFileSource.Dump, with.Source);

            // A heap dump the runtime writes on Windows has no headers to compare with the file's.
            bool compared = without.Headers is not null;
            Assert.Equal($"0x{(compared ? checkSum : checkSum + 1):x8}", with.Headers!.CheckSum);
            Assert.Equal(read && compared, with.Notes.Any(n => n.Contains(sums, StringComparison.Ordinal)));
            Assert.Equal(compared, extraction.Notes.Any(n => n.Contains(sums, StringComparison.Ordinal)));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        (ModuleImageInfo Image, ModuleExtraction Extraction) ReadApplication(string? programFolder)
        {
            using var session = DumpSession.Open(moved.Path, corpusCase.OpenOptions with { ProgramFolder = programFolder }, TestContext.Current.CancellationToken);
            var extractor = new ModuleExtractor(session);
            DumpModule module = extractor.Modules.First(m => m.Name == application);
            return (extractor.ReadImage(module), extractor.Extract(module, Path.Combine(folder, "extracted")));
        }
    }

    // Microsoft's symbol server keeps one file where the builds of a .NET file for two systems have the same key. A macOS
    // dump does not list its assemblies, whose headers tell which of the two the process loaded.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_file_of_the_same_build_for_another_system_is_told_apart_on_every_system(string id)
    {
        const ushort LinuxInMachine = 0x7B79;
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipWhen(corpusCase.IsNetFramework, ".NET Framework runs on one system.");
        string cache = Directory.CreateTempSubdirectory("dumpminer-system-").FullName;
        try
        {
            var symbols = new SymbolStoreOptions { Offline = true, CacheDirectory = cache };
            using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions with { Symbols = symbols }, TestContext.Current.CancellationToken);
            ClrModule library = session.Runtime!.BaseClassLibrary;
            Assert.SkipWhen(PeImageRebuilder.ReadMachine(session.Target.DataReader.Read, library.ImageBase) is null, $"{id} lacks the header of {library.Name}.");

            byte[] file = File.ReadAllBytes(library.Name!);
            PEHeaders headers = new(new MemoryStream(file));
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(headers.CoffHeaderStartOffset), (ushort)((ushort)headers.CoffHeader.Machine ^ LinuxInMachine));
            (string name, int timeStamp, int size) = (Path.GetFileName(library.Name!), headers.CoffHeader.TimeDateStamp, headers.PEHeader!.SizeOfImage);
            using var store = new SymbolStore(symbols);
            string cached = store.CachePath(SymbolKey.ForPE(name, timeStamp, size));
            Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
            File.WriteAllBytes(cached, file);

            // Asked for by its name alone, so that the file the process loaded is not found on this machine.
            Assert.NotNull(session.Files.FindImage(name, timeStamp, size)?.OtherSystem);
            Assert.Null(session.Files.FindPEImage(name, timeStamp, size, checkProperties: true));
        }
        finally
        {
            Directory.Delete(cache, recursive: true);
        }
    }

    // The rules that do not say the same without the program's files. Each names the file whose code it lacks: where it now
    // decides nothing, where it reports what it did not report before, and where it reports less than before.
    private static HashSet<string> SaidOtherwise(AnalysisReport here, AnalysisReport without)
    {
        HashSet<string> rules = [];
        string[] lacking = [.. without.Dump!.ProgramFiles!.NotFound.Select(static f => f.Name)];
        foreach ((RuleRun before, RuleRun after) in here.Rules.Zip(without.Rules))
        {
            string[] saidBefore = [.. here.Findings.Where(f => f.RuleId == before.RuleId).Select(f => Said(here, f))];
            Finding[] findings = [.. without.Findings.Where(f => f.RuleId == before.RuleId)];
            if (before.Outcome == after.Outcome && saidBefore.Length == findings.Length && findings.All(f => IsAmong(saidBefore, Said(without, f))))
            {
                continue;
            }

            // What it found is in another rule's finding, which the loop looks at too: without that one it reports its own.
            if ((before.Outcome, after.Outcome, saidBefore.Length) == (RuleOutcome.Found, RuleOutcome.Found, 0))
            {
                continue;
            }

            rules.Add(after.RuleId);
            if (findings.Length == 0)
            {
                Assert.Equal((RuleOutcome.Inconclusive, OutcomeReason.ImageNotFound), (after.Outcome, after.ReasonCode));
                AssertNames(after.Message);
            }

            Assert.All(
                findings.Where(f => findings.Length < saidBefore.Length || !IsAmong(saidBefore, Said(without, f))),
                f => AssertNames(Said(without, f)));
        }

        return rules;

        // Without its name a type or a method is shown by its file and its token.
        static bool IsAmong(string[] texts, string text) =>
            texts.Contains(text) || (NoName.IsMatch(text) && texts.Any(t => Regex.IsMatch(t, $"^{string.Join(".+?", NoName.Split(text).Select(Regex.Escape))}$", RegexOptions.Singleline)));

        void AssertNames(string? text)
        {
            Assert.Contains("either the dump nor this machine has the code of ", text, StringComparison.Ordinal);
            Assert.Contains(lacking, f => text!.Contains(f, StringComparison.Ordinal));
        }
    }

    private static string Said(AnalysisReport report, Finding finding) => string.Join(
        Environment.NewLine,
        [finding.Message.Text, finding.Doubt, .. finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<CounterEvidence>().Select(static c => c.Title)]);

    private static ProgramFileNotFound FromFile(string name, bool otherBuild) => new(name, otherBuild) { LoadedFromMemory = false, Count = 1 };

    // The folder of the program's file on this computer, which wrote the dump.
    private static string ProgramFolder(CorpusCase corpusCase)
    {
        using OpenDump dump = corpusCase.Open();
        return Path.GetDirectoryName(dump.Runtime.EnumerateModules().Select(static m => m.Name).First(static name => Path.GetFileNameWithoutExtension(name) == "DumpMiner.Corpus"))!;
    }

    private static AnalysisReport Analyze(CorpusCase corpusCase, string dump, string? programFolder = null) =>
        AnalysisRunner.CreateDefault().Analyze(dump, new AnalysisOptions { Dump = corpusCase.OpenOptions with { ProgramFolder = programFolder } }, TestContext.Current.CancellationToken);

    // The report without where the files were and how long the rules took.
    private static string Comparable(AnalysisReport report)
    {
        JsonObject json = JsonSerializer.SerializeToNode(report with { Dump = report.Dump! with { Path = string.Empty, ProgramFiles = null } }, AnalysisJsonContext.Default.AnalysisReport)!.AsObject();
        json.Remove("timing");
        foreach (JsonNode? rule in json["rules"]!.AsArray())
        {
            rule!.AsObject().Remove("durationMs");
        }

        return json.ToJsonString(Readable).Replace("in the program's folder", "on this machine", StringComparison.Ordinal);
    }
}
