// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Evaluation;

namespace DumpMiner.Tests.Corpus;

/// <summary>One generated series case: dumps of one process after each step, and their labels.</summary>
public sealed class SeriesCorpusCase
{
    public const string NoSeries = "(no series)";

    private SeriesCorpusCase(string directory, JsonObject labels, SeriesLabels parsed)
    {
        Directory = directory;
        Labels = labels;
        Parsed = parsed;
    }

    public string Directory { get; }

    public JsonObject Labels { get; }

    /// <summary>The labels as the evaluation reads them.</summary>
    public SeriesLabels Parsed { get; }

    public string Id => Parsed.Case;

    public string Name => Parsed.Series.Name;

    public bool IsTrap => Parsed.Series.Problem == "none";

    public bool IsMacOS => Parsed.Dump.Os == "macos";

    public bool IsWindows => Parsed.Dump.Os == "windows";

    public IReadOnlyList<string> StepPaths => new SeriesCase(Directory, Parsed).StepPaths;

    public string? AfterFixPath => new SeriesCase(Directory, Parsed).AfterFixPath;

    /// <summary>The facts the series reported after step <paramref name="step"/>, from 1.</summary>
    public JsonObject Facts(int step) => Labels["steps"]![step - 1]!["facts"]!.AsObject();

    /// <summary>The facts the series reported after its fix.</summary>
    public JsonObject AfterFixFacts => Labels["afterFix"]!["facts"]!.AsObject();

    public int RuntimeMajorVersion => Version.Parse(Labels["runtime"]!["version"]!.GetValue<string>()).Major;

    /// <summary>
    /// Series case IDs for xUnit theories, only those with a fix when <paramref name="withFix"/> and only those of the
    /// series named <paramref name="series"/> when given; a single placeholder when there are none, so the theory is
    /// skipped rather than empty.
    /// </summary>
    public static TheoryData<string> Ids(bool withFix = false, string? series = null)
    {
        var data = new TheoryData<string>();
        if (CorpusCase.CorpusDirectory is { } root)
        {
            foreach (string labels in System.IO.Directory.EnumerateFiles(root, LabelledCorpus.SeriesLabelsFileName, SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                JsonNode? node = JsonNode.Parse(File.ReadAllText(labels));
                if ((!withFix || node?["afterFix"] is not null) && (series is null || node?["series"]?["name"]?.GetValue<string>() == series))
                {
                    data.Add(Path.GetFileName(Path.GetDirectoryName(labels)!));
                }
            }
        }

        if (data.Count == 0)
        {
            data.Add(NoSeries);
        }

        return data;
    }

    public static SeriesCorpusCase Load(string id)
    {
        if (CorpusCase.CorpusDirectory is not { } root)
        {
            Assert.Skip($"No corpus: set {CorpusCase.EnvironmentVariable} to a folder created by 'DumpMiner.Corpus generate'.");
            throw new InvalidOperationException("unreachable");
        }

        if (id == NoSeries)
        {
            Assert.Skip($"The corpus in {root} has no series that this test applies to.");
            throw new InvalidOperationException("unreachable");
        }

        string directory = Path.Combine(root, id);
        string path = Path.Combine(directory, LabelledCorpus.SeriesLabelsFileName);
        return new SeriesCorpusCase(directory, JsonNode.Parse(File.ReadAllText(path))!.AsObject(), LabelledCorpus.ReadSeriesLabels(path));
    }

    /// <summary>Opens one of this case's dumps.</summary>
    public OpenDump Open(string path) => OpenDump.Load(path, isNetFramework: false, verifyDacSignature: true, RuntimeMajorVersion);

    public override string ToString() => Id;
}
