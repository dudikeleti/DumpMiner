// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Evaluation;

namespace DumpMiner.Tests.Evaluation;

/// <summary>A corpus folder on disk with placeholder dumps, deleted on dispose.</summary>
internal sealed class TempCorpus : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("dumpminer-eval-").FullName;

    public CorpusCase Add(CaseLabels labels)
    {
        string directory = Directory.CreateDirectory(Path.Combine(Root, labels.Case)).FullName;
        File.WriteAllBytes(Path.Combine(directory, labels.Dump.File), new byte[16]);
        File.WriteAllText(Path.Combine(directory, LabelledCorpus.LabelsFileName), JsonSerializer.Serialize(labels, EvaluationJsonContext.Default.CaseLabels));
        return new CorpusCase(directory, labels);
    }

    public void WriteLabels(string caseFolder, string json)
    {
        string directory = Directory.CreateDirectory(Path.Combine(Root, caseFolder)).FullName;
        File.WriteAllText(Path.Combine(directory, LabelledCorpus.LabelsFileName), json);
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);
}
