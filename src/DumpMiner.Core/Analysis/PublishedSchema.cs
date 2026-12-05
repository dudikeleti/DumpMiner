// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>
/// The JSON Schema (draft 2020-12) of a JSON document DumpMiner writes. The schemas are published in the
/// repository's <c>schemas</c> folder and embedded in this library, so a consumer can read the exact version it
/// talks to.
/// </summary>
public sealed class PublishedSchema
{
    private PublishedSchema(string name, string title, Type root)
    {
        Name = name;
        Title = title;
        Root = root;
    }

    /// <summary>The schema of <see cref="Analysis.AnalysisReport"/>.</summary>
    public static PublishedSchema AnalysisReport { get; } = new("analysis-report", "DumpMiner analysis report", typeof(AnalysisReport));

    /// <summary>All published schemas.</summary>
    public static IReadOnlyList<PublishedSchema> All { get; } = [AnalysisReport];

    /// <summary>Short name, such as <c>analysis-report</c>; the file is <c>schemas/{Name}.schema.json</c>.</summary>
    public string Name { get; }

    /// <summary>The schema's <c>$id</c>, where the latest version is published.</summary>
    public Uri Id => new($"https://raw.githubusercontent.com/dudikeleti/DumpMiner/master/schemas/{Name}.schema.json");

    internal string Title { get; }

    internal Type Root { get; }

    /// <summary>Opens the schema of the version this library writes.</summary>
    public Stream Open() =>
        typeof(PublishedSchema).Assembly.GetManifestResourceStream($"DumpMiner.{Name}.schema.json")
        ?? throw new InvalidOperationException($"The schema {Name} is missing from the build.");

    /// <inheritdoc/>
    public override string ToString() => Name;
}
