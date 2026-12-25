// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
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
    // The scenarios whose analysis reads the program's own code: which call releases a lock, and what a thread sleeps in.
    private static readonly string[] Scenarios = ["async-lock-leak", "async-hang", "sleeping-pool", "unhandled-exception"];

    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static TheoryData<string> Cases
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (string id in Scenarios.SelectMany(CorpusCase.IdsOf).DefaultIfEmpty(CorpusCase.NoCorpus))
            {
                data.Add(id);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void With_the_programs_folder_the_analysis_is_that_of_the_computer_that_wrote_the_dump(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        AnalysisReport here = Analyze(corpusCase, corpusCase.DumpPath);
        ProgramFiles filesHere = Assert.IsType<ProgramFiles>(here.Dump!.ProgramFiles);
        Assert.Equal((null, filesHere.Modules), (filesHere.Folder, filesHere.Readable));

        using var moved = new MovedDump(corpusCase.DumpPath);
        string application = corpusCase.ProgramFile;
        ProgramFiles without = Assert.IsType<ProgramFiles>(Analyze(corpusCase, moved.Path).Dump!.ProgramFiles);
        Assert.Equal((null, filesHere.Modules), (without.Folder, without.Modules));
        Assert.Contains(FromFile(application, otherBuild: false), without.NotFound);
        Assert.Equal(without.Modules - without.Readable, without.NotFound.Sum(static f => f.Count));

        string folder = ProgramFolder(corpusCase);
        AnalysisReport with = Analyze(corpusCase, moved.Path, folder);

        Assert.Equal(filesHere with { Folder = folder, NotFound = with.Dump!.ProgramFiles!.NotFound }, with.Dump.ProgramFiles);
        Assert.Empty(with.Dump.ProgramFiles.NotFound);
        Assert.Equal(Comparable(here), Comparable(with));
    }

    [Fact]
    public void An_assembly_loaded_from_memory_that_the_dump_lacks_is_told_from_a_missing_file()
    {
        var corpusCase = CorpusCase.Load(CorpusCase.IdsOf("assemblies-in-use").FirstOrDefault() ?? CorpusCase.NoCorpus);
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
        var corpusCase = CorpusCase.Load(CorpusCase.IdsOf("async-lock-leak").FirstOrDefault() ?? CorpusCase.NoCorpus);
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
