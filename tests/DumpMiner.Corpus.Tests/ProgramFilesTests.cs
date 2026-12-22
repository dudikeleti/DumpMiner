// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Dumps;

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
        string application = corpusCase.IsNetFramework ? "DumpMiner.Corpus.exe" : "DumpMiner.Corpus.dll";
        ProgramFiles without = Assert.IsType<ProgramFiles>(Analyze(corpusCase, moved.Path).Dump!.ProgramFiles);
        Assert.Equal((null, filesHere.Modules), (without.Folder, without.Modules));
        Assert.Contains(new ProgramFileNotFound(application, OtherBuildInFolder: false), without.NotFound);
        Assert.Equal(without.Modules - without.Readable, without.NotFound.Count);

        string folder = ProgramFolder(corpusCase);
        AnalysisReport with = Analyze(corpusCase, moved.Path, folder);

        Assert.Equal(filesHere with { Folder = folder, NotFound = with.Dump!.ProgramFiles!.NotFound }, with.Dump.ProgramFiles);
        Assert.Empty(with.Dump.ProgramFiles.NotFound);
        Assert.Equal(Comparable(here), Comparable(with));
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

            Assert.Equal(new ProgramFileNotFound("DumpMiner.Corpus.dll", OtherBuildInFolder: true), session.Summary.ProgramFiles!.NotFound[0]);
        }
        finally
        {
            Directory.Delete(other, recursive: true);
        }
    }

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
