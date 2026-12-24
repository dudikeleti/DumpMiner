// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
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
            schema.IsInput ? HeapQuery.Strict.Options : AnalysisJsonContext.Default.Options,
            schema.Root,
            schema.Id.ToString(),
            schema.Title,
            schema.Version);

        SchemaSnapshot.AssertMatches(generated, schema.RepositoryPath);
    }

    [Fact]
    public void Open_enums_are_marked_and_their_unknown_member_is_not_a_published_value()
    {
        JsonNode schema = JsonNode.Parse(RepositoryFiles.ReadText(Find("analysis-report").RepositoryPath))!;
        JsonNode finding = schema["properties"]!["findings"]!["items"]!["properties"]!;

        Assert.True((bool?)finding["subjects"]!["items"]!["properties"]!["kind"]!["x-dumpminer-open"]);
        Assert.Null(finding["role"]!["x-dumpminer-open"]);
        Assert.All(PublishedSchema.All, published => Assert.DoesNotContain(
            "\"const\": \"unknown\"",
            RepositoryFiles.ReadText(published.RepositoryPath),
            StringComparison.Ordinal));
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

        Assert.Equal(RepositoryFiles.ReadText(schema.RepositoryPath), reader.ReadToEnd().ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Every_published_file_is_identified_by_its_own_version_and_name()
    {
        string folder = RepositoryFiles.PathOf("schemas");
        string[] files = [.. Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(RepositoryFiles.Root, f).Replace('\\', '/'))];

        Assert.NotEmpty(files);
        Assert.All(files, file =>
        {
            string[] parts = file.Split('/');
            Assert.True(parts is ["schemas", _, _] && parts[2].EndsWith(".schema.json", StringComparison.Ordinal), $"{file} is not schemas/<version>/<name>.schema.json");
            var schema = JsonNode.Parse(RepositoryFiles.ReadText(file))!.AsObject();
            Assert.Equal($"https://raw.githubusercontent.com/dudikeleti/DumpMiner/master/{file}", (string?)schema["$id"]);
            if (PublishedSchema.All.FirstOrDefault(s => s.RepositoryPath.EndsWith($"/{parts[2]}", StringComparison.Ordinal)) is not { IsInput: true })
            {
                Assert.Equal(parts[1], (string?)schema["properties"]!["schemaVersion"]!["const"]);
            }
        });
    }

    private static PublishedSchema Find(string name) => PublishedSchema.All.Single(s => s.Name == name);
}
