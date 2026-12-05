// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;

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

    /// <summary>Reads every case below <paramref name="directory"/>, ordered by case ID.</summary>
    /// <exception cref="CorpusFormatException">A labels file is malformed, has another format version, or repeats a case ID.</exception>
    public static IReadOnlyList<CorpusCase> Read(string directory)
    {
        var cases = Directory.EnumerateFiles(directory, LabelsFileName, SearchOption.AllDirectories)
            .Select(path => new CorpusCase(Path.GetDirectoryName(path)!, ReadLabels(path)))
            .OrderBy(c => c.Labels.Case, StringComparer.Ordinal)
            .ToList();

        var duplicate = cases.CountBy(c => c.Labels.Case).FirstOrDefault(c => c.Value > 1);
        if (duplicate.Value > 1)
        {
            throw new CorpusFormatException($"Case ID {duplicate.Key} appears in more than one labels file below {directory}.");
        }

        return cases;
    }

    /// <summary>Reads one labels file.</summary>
    /// <exception cref="CorpusFormatException">The file is malformed or has another format version.</exception>
    public static CaseLabels ReadLabels(string path)
    {
        CaseLabels? labels;
        try
        {
            using var stream = File.OpenRead(path);
            labels = JsonSerializer.Deserialize(stream, EvaluationJsonContext.Default.CaseLabels);
        }
        catch (JsonException ex)
        {
            throw new CorpusFormatException($"{path} is not a valid labels file: {ex.Message}", ex);
        }

        return labels switch
        {
            null => throw new CorpusFormatException($"{path} is not a valid labels file: it is null."),
            { SchemaVersion: not SchemaVersion } => throw new CorpusFormatException(
                $"{path} has labels format version {labels.SchemaVersion}, but this version of DumpMiner reads version {SchemaVersion}. Regenerate the corpus."),
            _ => labels,
        };
    }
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
