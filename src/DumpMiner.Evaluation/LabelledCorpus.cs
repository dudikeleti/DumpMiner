// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace DumpMiner.Evaluation;

/// <summary>One case of a labelled corpus: a dump and its ground truth.</summary>
/// <param name="Directory">Folder of the case.</param>
/// <param name="Labels">The case's labels.</param>
public sealed record CorpusCase(string Directory, CaseLabels Labels)
{
    /// <summary>Full path of the dump.</summary>
    public string DumpPath => Path.Combine(Directory, Labels.Dump.File);
}

/// <summary>Reads a corpus written by the corpus generator, or labelled by hand in the same format.</summary>
public static class LabelledCorpus
{
    /// <summary>Name of the labels file in each case folder.</summary>
    public const string LabelsFileName = "labels.json";

    /// <summary>The labels format version this library reads.</summary>
    public const int SchemaVersion = 2;

    /// <summary>Name of the labels file in each series case folder.</summary>
    public const string SeriesLabelsFileName = "series.json";

    /// <summary>The series labels format version this library reads.</summary>
    public const int SeriesSchemaVersion = 1;

    /// <summary>Reads every case below <paramref name="directory"/>, ordered by case ID.</summary>
    /// <exception cref="CorpusFormatException">A labels file is malformed, has another format version, or repeats a case ID.</exception>
    public static IReadOnlyList<CorpusCase> Read(string directory) =>
        ReadAll(directory, LabelsFileName, path => new CorpusCase(Path.GetDirectoryName(path)!, ReadLabels(path)), c => c.Labels.Case);

    /// <summary>Reads every series case below <paramref name="directory"/>, ordered by case ID.</summary>
    /// <exception cref="CorpusFormatException">A series labels file is malformed, has another format version, or repeats a case ID.</exception>
    public static IReadOnlyList<SeriesCase> ReadSeries(string directory) =>
        ReadAll(directory, SeriesLabelsFileName, path => new SeriesCase(Path.GetDirectoryName(path)!, ReadSeriesLabels(path)), c => c.Labels.Case);

    /// <summary>Reads one labels file.</summary>
    /// <exception cref="CorpusFormatException">The file is malformed or has another format version.</exception>
    public static CaseLabels ReadLabels(string path)
    {
        CaseLabels labels = Deserialize(path, EvaluationJsonContext.Default.CaseLabels, "labels");
        return labels.SchemaVersion == SchemaVersion ? labels : throw WrongVersion(path, "labels", labels.SchemaVersion, SchemaVersion);
    }

    /// <summary>Reads one series labels file.</summary>
    /// <exception cref="CorpusFormatException">The file is malformed, has another format version, or lists fewer than two steps.</exception>
    public static SeriesLabels ReadSeriesLabels(string path)
    {
        SeriesLabels labels = Deserialize(path, EvaluationJsonContext.Default.SeriesLabels, "series labels");
        return labels switch
        {
            { SchemaVersion: not SeriesSchemaVersion } => throw WrongVersion(path, "series labels", labels.SchemaVersion, SeriesSchemaVersion),
            { Steps.Count: < 2 } => throw new CorpusFormatException($"{path} lists {labels.Steps.Count} steps; a series needs at least two."),
            _ => labels,
        };
    }

    private static List<TCase> ReadAll<TCase>(string directory, string fileName, Func<string, TCase> read, Func<TCase, string> caseId)
    {
        var cases = Directory.EnumerateFiles(directory, fileName, SearchOption.AllDirectories)
            .Select(read)
            .OrderBy(caseId, StringComparer.Ordinal)
            .ToList();

        var duplicate = cases.CountBy(caseId).FirstOrDefault(c => c.Value > 1);
        if (duplicate.Value > 1)
        {
            throw new CorpusFormatException($"Case ID {duplicate.Key} appears in more than one {fileName} below {directory}.");
        }

        return cases;
    }

    private static T Deserialize<T>(string path, JsonTypeInfo<T> typeInfo, string kind)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize(stream, typeInfo) ?? throw new CorpusFormatException($"{path} is not a valid {kind} file: it is null.");
        }
        catch (JsonException ex)
        {
            throw new CorpusFormatException($"{path} is not a valid {kind} file: {ex.Message}", ex);
        }
    }

    private static CorpusFormatException WrongVersion(string path, string kind, int version, int expected) =>
        new($"{path} has {kind} format version {version}, but this version of DumpMiner reads version {expected}. Regenerate the corpus.");
}

/// <summary>A corpus folder or labels file cannot be read.</summary>
public sealed class CorpusFormatException : Exception
{
    /// <summary>Creates the exception.</summary>
    public CorpusFormatException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public CorpusFormatException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and the error that caused it.</summary>
    public CorpusFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
