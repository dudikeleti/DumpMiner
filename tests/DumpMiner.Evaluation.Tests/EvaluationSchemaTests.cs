// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Evaluation;

namespace DumpMiner.Tests.Evaluation;

public sealed class EvaluationSchemaTests
{
    private static readonly Dictionary<string, PublishedSchema> Schemas = new()
    {
        [EvaluationReport.Schema.Name] = EvaluationReport.Schema,
        [InvestigationEvaluation.Schema.Name] = InvestigationEvaluation.Schema,
    };

    public static TheoryData<string> Names => [.. Schemas.Keys];

    [Theory]
    [MemberData(nameof(Names))]
    public void Published_schema_matches_the_report_types(string name)
    {
        var schema = Schemas[name];

        string generated = JsonSchemaGenerator.Generate(
            EvaluationJsonContext.Default.Options,
            schema.Root,
            schema.Id.ToString(),
            schema.Title,
            schema.Version);

        SchemaSnapshot.AssertMatches(generated, schema.RepositoryPath);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Embedded_schema_is_the_published_file(string name)
    {
        using var reader = new StreamReader(Schemas[name].Open());

        Assert.Equal(RepositoryFiles.ReadText(Schemas[name].RepositoryPath), reader.ReadToEnd().ReplaceLineEndings("\n"));
    }
}
