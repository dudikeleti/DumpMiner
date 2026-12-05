// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Evaluation;

namespace DumpMiner.Tests.Evaluation;

public sealed class EvaluationSchemaTests
{
    private const string PublishedFile = "schemas/evaluation-report.schema.json";

    [Fact]
    public void Published_schema_matches_the_report_types()
    {
        var schema = EvaluationReport.Schema;

        string generated = JsonSchemaGenerator.Generate(
            EvaluationJsonContext.Default.Options,
            schema.Root,
            schema.Id.ToString(),
            schema.Title,
            EvaluationReport.CurrentSchemaVersion);

        SchemaSnapshot.AssertMatches(generated, PublishedFile);
    }

    [Fact]
    public void Embedded_schema_is_the_published_file()
    {
        using var reader = new StreamReader(EvaluationReport.Schema.Open());

        Assert.Equal(RepositoryFiles.ReadText(PublishedFile), reader.ReadToEnd().ReplaceLineEndings("\n"));
    }
}
