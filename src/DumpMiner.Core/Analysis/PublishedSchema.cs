// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>
/// The JSON Schema (draft 2020-12) of a JSON document DumpMiner writes. The schemas are published in the
/// repository's <c>schemas</c> folder and embedded in the library that writes the document, so a consumer can read
/// the exact version it talks to.
/// </summary>
public sealed class PublishedSchema
{
    /// <summary>Describes a schema embedded in the assembly of <paramref name="root"/> as <c>DumpMiner.{name}.schema.json</c>.</summary>
    /// <param name="name">Short name, such as <c>analysis-report</c>.</param>
    /// <param name="title">The schema's title.</param>
    /// <param name="root">The type of the document.</param>
    public PublishedSchema(string name, string title, Type root)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentException.ThrowIfNullOrEmpty(title);
        ArgumentNullException.ThrowIfNull(root);
        Name = name;
        Title = title;
        Root = root;
    }

    /// <summary>The schema of <see cref="Analysis.AnalysisReport"/>.</summary>
    public static PublishedSchema AnalysisReport { get; } = new("analysis-report", "DumpMiner analysis report", typeof(AnalysisReport));

    /// <summary>The schema of <see cref="Analysis.RuleCatalog"/>.</summary>
    public static PublishedSchema RuleCatalog { get; } = new("rule-catalog", "DumpMiner rule catalog", typeof(RuleCatalog));

    /// <summary>The schema of <see cref="Analysis.DumpInfo"/>.</summary>
    public static PublishedSchema DumpInfo { get; } = new("dump-info", "DumpMiner dump information", typeof(DumpInfo));

    /// <summary>The schema of <see cref="Analysis.ErrorReport"/>.</summary>
    public static PublishedSchema ErrorReport { get; } = new("error-report", "DumpMiner error report", typeof(ErrorReport));

    /// <summary>The schema of <see cref="Modules.ModuleReport"/>.</summary>
    public static PublishedSchema ModuleReport { get; } = new("module-report", "DumpMiner module report", typeof(Modules.ModuleReport));

    /// <summary>The schema of <see cref="Analysis.Explanation"/>.</summary>
    public static PublishedSchema Explanation { get; } = new("explanation", "DumpMiner explanation", typeof(Explanation));

    /// <summary>The schemas of the documents this library writes.</summary>
    public static IReadOnlyList<PublishedSchema> All { get; } = [AnalysisReport, RuleCatalog, DumpInfo, ErrorReport, ModuleReport, Explanation];

    /// <summary>Short name, such as <c>analysis-report</c>; the file is <c>schemas/{Name}.schema.json</c>.</summary>
    public string Name { get; }

    /// <summary>The schema's <c>$id</c>, where the latest version is published.</summary>
    public Uri Id => new($"https://raw.githubusercontent.com/dudikeleti/DumpMiner/master/schemas/{Name}.schema.json");

    /// <summary>The schema's title.</summary>
    public string Title { get; }

    /// <summary>The type of the document.</summary>
    public Type Root { get; }

    /// <summary>Opens the schema of the version this library writes.</summary>
    public Stream Open() =>
        Root.Assembly.GetManifestResourceStream($"DumpMiner.{Name}.schema.json")
        ?? throw new InvalidOperationException($"The schema {Name} is missing from the build.");

    /// <inheritdoc/>
    public override string ToString() => Name;
}
