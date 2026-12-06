// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Evaluation;
using static DumpMiner.Tests.Evaluation.Build;

namespace DumpMiner.Tests.Evaluation;

public sealed class LabelledCorpusTests
{
    private const string GeneratedLabels = """
        {
          "schemaVersion": 2,
          "case": "deadlock.net11.0",
          "scenario": { "name": "deadlock", "title": "t", "description": "d", "problem": "deadlock" },
          "expected": [
            { "problem": "deadlock", "subjects": [ { "kind": "thread", "id": "4" }, { "kind": "type", "id": "Shop.Account" } ] }
          ],
          "tolerated": [ { "problem": "lock-contention", "subjects": [] } ],
          "dump": { "file": "dump.dmp", "trigger": "live", "type": "heap", "os": "linux", "architecture": "x64" },
          "runtime": { "targetFramework": "net11.0", "version": "11.0.0" },
          "facts": { "anything": [1, 2, 3] },
          "generator": { "version": "2.0.0-dev" }
        }
        """;

    [Fact]
    public void Reads_the_generator_format_and_ignores_facts()
    {
        using var corpus = new TempCorpus();
        corpus.WriteLabels("deadlock.net11.0", GeneratedLabels);

        var corpusCase = Assert.Single(LabelledCorpus.Read(corpus.Root));

        Assert.Equal("deadlock.net11.0", corpusCase.Labels.Case);
        Assert.Equal([Subject.Thread(4), Subject.Type("Shop.Account")], Assert.Single(corpusCase.Labels.Expected).Subjects);
        Assert.Equal("lock-contention", Assert.Single(corpusCase.Labels.Tolerated).Problem);
        Assert.Equal(Path.Combine(corpus.Root, "deadlock.net11.0", "dump.dmp"), corpusCase.DumpPath);
    }

    [Fact]
    public void Cases_are_ordered_by_case_id()
    {
        using var corpus = new TempCorpus();
        corpus.Add(Labels("b.net11.0", []));
        corpus.Add(Labels("a.net11.0", []));

        Assert.Equal(["a.net11.0", "b.net11.0"], LabelledCorpus.Read(corpus.Root).Select(c => c.Labels.Case));
    }

    [Fact]
    public void Older_labels_format_asks_to_regenerate()
    {
        using var corpus = new TempCorpus();
        corpus.WriteLabels("deadlock.net11.0", GeneratedLabels.Replace("\"schemaVersion\": 2", "\"schemaVersion\": 1", StringComparison.Ordinal));

        var error = Assert.Throws<CorpusFormatException>(() => LabelledCorpus.Read(corpus.Root));

        Assert.Contains("Regenerate the corpus", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"expected\"")]
    [InlineData("\"dump\"")]
    public void Missing_required_section_is_rejected(string section)
    {
        using var corpus = new TempCorpus();
        corpus.WriteLabels("deadlock.net11.0", GeneratedLabels.Replace(section, "\"ignored\"", StringComparison.Ordinal));

        Assert.Throws<CorpusFormatException>(() => LabelledCorpus.Read(corpus.Root));
    }

    [Fact]
    public void Unknown_subject_kind_is_rejected()
    {
        using var corpus = new TempCorpus();
        corpus.WriteLabels("deadlock.net11.0", GeneratedLabels.Replace("\"kind\": \"thread\"", "\"kind\": \"fiber\"", StringComparison.Ordinal));

        Assert.Throws<CorpusFormatException>(() => LabelledCorpus.Read(corpus.Root));
    }

    [Fact]
    public void Repeated_case_id_is_rejected()
    {
        using var corpus = new TempCorpus();
        corpus.WriteLabels("one", GeneratedLabels);
        corpus.WriteLabels("two", GeneratedLabels);

        var error = Assert.Throws<CorpusFormatException>(() => LabelledCorpus.Read(corpus.Root));

        Assert.Contains("deadlock.net11.0", error.Message, StringComparison.Ordinal);
    }
}
