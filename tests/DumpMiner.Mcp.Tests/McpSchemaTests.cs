// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Mcp;

namespace DumpMiner.Tests.Mcp;

public sealed class McpSchemaTests
{
    public static TheoryData<string> Schemas => [.. McpSchemas.All.Select(s => s.Name)];

    [Theory]
    [MemberData(nameof(Schemas))]
    public void Published_schema_matches_the_contract_types(string name)
    {
        PublishedSchema schema = Find(name);

        string generated = JsonSchemaGenerator.Generate(McpJsonContext.Default.Options, schema.Root, schema.Id.ToString(), schema.Title, schema.Version);

        SchemaSnapshot.AssertMatches(generated, PublishedFile(schema));
    }

    [Theory]
    [MemberData(nameof(Schemas))]
    public void Embedded_schema_is_the_published_file(string name)
    {
        using var reader = new StreamReader(Find(name).Open());

        Assert.Equal(RepositoryFiles.ReadText(PublishedFile(Find(name))), reader.ReadToEnd().ReplaceLineEndings("\n"));
    }

    private static PublishedSchema Find(string name) => McpSchemas.All.Single(s => s.Name == name);

    private static string PublishedFile(PublishedSchema schema) => schema.RepositoryPath;
}
