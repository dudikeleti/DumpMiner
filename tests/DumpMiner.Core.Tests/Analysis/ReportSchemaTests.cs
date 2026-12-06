// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class ReportSchemaTests
{
    public static TheoryData<string> Schemas => [.. PublishedSchema.All.Select(s => s.Name)];

    [Theory]
    [MemberData(nameof(Schemas))]
    public void Published_schema_matches_the_contract_types(string name)
    {
        PublishedSchema schema = Find(name);

        string generated = JsonSchemaGenerator.Generate(
            AnalysisJsonContext.Default.Options,
            schema.Root,
            schema.Id.ToString(),
            schema.Title,
            AnalysisReport.CurrentSchemaVersion);

        SchemaSnapshot.AssertMatches(generated, PublishedFile(schema));
    }

    [Fact]
    public void A_heap_reason_is_spelled_the_same_for_a_finding_and_a_rule()
    {
        Assert.Equal(AnalysisJsonContext.Wire(OutcomeReason.HeapNotInDump), AnalysisJsonContext.Wire(NotCheckedReason.HeapNotInDump));
    }

    [Theory]
    [MemberData(nameof(Schemas))]
    public void Embedded_schema_is_the_published_file(string name)
    {
        PublishedSchema schema = Find(name);

        using var reader = new StreamReader(schema.Open());

        Assert.Equal(RepositoryFiles.ReadText(PublishedFile(schema)), reader.ReadToEnd().ReplaceLineEndings("\n"));
    }

    private static PublishedSchema Find(string name) => PublishedSchema.All.Single(s => s.Name == name);

    private static string PublishedFile(PublishedSchema schema) => $"schemas/{schema.Name}.schema.json";
}
