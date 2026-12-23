// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>
/// The JSON Schema (draft 2020-12) of a JSON document DumpMiner writes or reads. Each version of a schema is published in the
/// repository as <c>schemas/{version}/{name}.schema.json</c> and the version a library writes is embedded in it, so a
/// document's <c>schemaVersion</c> names the exact schema that describes it.
/// </summary>
public sealed class PublishedSchema
{
    /// <summary>Describes a schema embedded in the assembly of <paramref name="root"/> as <c>DumpMiner.{version}/{name}.schema.json</c>.</summary>
    /// <param name="name">Short name, such as <c>analysis-report</c>.</param>
    /// <param name="version">The <c>schemaVersion</c> of the documents it describes, such as <c>1.0</c>.</param>
    /// <param name="title">The schema's title.</param>
    /// <param name="root">The type of the document.</param>
    public PublishedSchema(string name, string version, string title, Type root)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentException.ThrowIfNullOrEmpty(version);
        ArgumentException.ThrowIfNullOrEmpty(title);
        ArgumentNullException.ThrowIfNull(root);
        Name = name;
        Version = version;
        Title = title;
        Root = root;
    }

    /// <summary>The schema of <see cref="Analysis.AnalysisReport"/>.</summary>
    public static PublishedSchema AnalysisReport { get; } = new("analysis-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner analysis report", typeof(AnalysisReport));

    /// <summary>The schema of <see cref="Analysis.RuleCatalog"/>.</summary>
    public static PublishedSchema RuleCatalog { get; } = new("rule-catalog", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner rule catalog", typeof(RuleCatalog));

    /// <summary>The schema of <see cref="Analysis.DumpInfo"/>.</summary>
    public static PublishedSchema DumpInfo { get; } = new("dump-info", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner dump information", typeof(DumpInfo));

    /// <summary>The schema of <see cref="Analysis.ErrorReport"/>.</summary>
    public static PublishedSchema ErrorReport { get; } = new("error-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner error report", typeof(ErrorReport));

    /// <summary>The schema of <see cref="Modules.ModuleReport"/>.</summary>
    public static PublishedSchema ModuleReport { get; } = new("module-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner module report", typeof(Modules.ModuleReport));

    /// <summary>The schema of <see cref="Analysis.Explanation"/>.</summary>
    public static PublishedSchema Explanation { get; } = new("explanation", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner explanation", typeof(Explanation));

    /// <summary>The schema of <see cref="Memory.MemoryReport"/>.</summary>
    public static PublishedSchema MemoryReport { get; } = new("memory-report", Memory.MemoryReport.CurrentSchemaVersion, "DumpMiner memory report", typeof(Memory.MemoryReport));

    /// <summary>The schema of <see cref="Diff.DiffReport"/>.</summary>
    public static PublishedSchema DiffReport { get; } = new("diff-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner diff report", typeof(Diff.DiffReport));

    /// <summary>The schema of <see cref="Analysis.RetainedReport"/>.</summary>
    public static PublishedSchema RetainedReport { get; } = new("retained-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner retained report", typeof(RetainedReport));

    /// <summary>The schema of <see cref="Analysis.WhatIfReport"/>.</summary>
    public static PublishedSchema WhatIfReport { get; } = new("whatif-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner what-if report", typeof(WhatIfReport));

    /// <summary>The schema of <see cref="Analysis.ThreadReport"/>.</summary>
    public static PublishedSchema ThreadReport { get; } = new("thread-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner thread report", typeof(ThreadReport));

    /// <summary>The schema of <see cref="Analysis.ReproduceReport"/>.</summary>
    public static PublishedSchema ReproduceReport { get; } = new("reproduce-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner reproduce report", typeof(ReproduceReport));

    /// <summary>The schema of <see cref="Analysis.LockReport"/>.</summary>
    public static PublishedSchema LockReport { get; } = new("lock-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner lock report", typeof(LockReport));

    /// <summary>The schema of <see cref="Analysis.TypeReport"/>.</summary>
    public static PublishedSchema TypeReport { get; } = new("type-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner type report", typeof(TypeReport));

    /// <summary>The schema of <see cref="Analysis.HeapQuery"/>, the format of a saved query.</summary>
    public static PublishedSchema HeapQuery { get; } = new("heap-query", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner heap query", typeof(HeapQuery)) { IsInput = true };

    /// <summary>The schema of <see cref="Analysis.HeapQueryReport"/>.</summary>
    public static PublishedSchema HeapQueryReport { get; } = new("heap-query-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner heap query report", typeof(HeapQueryReport));

    /// <summary>The schema of <see cref="Analysis.FieldListReport"/>.</summary>
    public static PublishedSchema FieldListReport { get; } = new("field-list-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner field list", typeof(FieldListReport));

    /// <summary>The schema of <see cref="Analysis.QueryCatalog"/>.</summary>
    public static PublishedSchema QueryCatalog { get; } = new("query-catalog", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner query catalog", typeof(QueryCatalog));

    /// <summary>The schema of <see cref="Analysis.ObjectListReport"/>.</summary>
    public static PublishedSchema ObjectListReport { get; } = new("object-list-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner object list", typeof(ObjectListReport));

    /// <summary>The schema of <see cref="Analysis.ObjectReport"/>.</summary>
    public static PublishedSchema ObjectReport { get; } = new("object-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner object report", typeof(ObjectReport));

    /// <summary>The schema of <see cref="Analysis.ObjectComparison"/>.</summary>
    public static PublishedSchema ObjectComparison { get; } = new("object-comparison", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner object comparison", typeof(ObjectComparison));

    /// <summary>The schema of <see cref="Analysis.StackReport"/>.</summary>
    public static PublishedSchema StackReport { get; } = new("stack-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner thread stack report", typeof(StackReport));

    /// <summary>The schema of <see cref="Analysis.MethodReport"/>.</summary>
    public static PublishedSchema MethodReport { get; } = new("method-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner method report", typeof(MethodReport));

    /// <summary>The schema of <see cref="Analysis.DecompileReport"/>.</summary>
    public static PublishedSchema DecompileReport { get; } = new("decompile-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner decompile report", typeof(DecompileReport));

    /// <summary>The schema of <see cref="Analysis.MetadataReport"/>.</summary>
    public static PublishedSchema MetadataReport { get; } = new("metadata-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner metadata report", typeof(MetadataReport));

    /// <summary>The schema of <see cref="Analysis.MemberUsageReport"/>.</summary>
    public static PublishedSchema MemberUsageReport { get; } = new("member-usage-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner member usage report", typeof(MemberUsageReport));

    /// <summary>The schema of <see cref="Analysis.RootPathReport"/>.</summary>
    public static PublishedSchema RootPathReport { get; } = new("root-path-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner root path report", typeof(RootPathReport));

    /// <summary>The schema of <see cref="Analysis.ReferrerReport"/>.</summary>
    public static PublishedSchema ReferrerReport { get; } = new("referrer-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner referrer report", typeof(ReferrerReport));

    /// <summary>The schema of <see cref="Analysis.HandleReport"/>.</summary>
    public static PublishedSchema HandleReport { get; } = new("handle-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner GC handle report", typeof(HandleReport));

    /// <summary>The schema of <see cref="Analysis.FinalizerQueueReport"/>.</summary>
    public static PublishedSchema FinalizerQueueReport { get; } = new("finalizer-queue-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner finalizer queue report", typeof(FinalizerQueueReport));

    /// <summary>The schema of <see cref="Analysis.RuntimeReport"/>.</summary>
    public static PublishedSchema RuntimeReport { get; } = new("runtime-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner runtime report", typeof(RuntimeReport));

    /// <summary>The schema of <see cref="Analysis.WhatIsReport"/>.</summary>
    public static PublishedSchema WhatIsReport { get; } = new("whatis-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner whatis report", typeof(WhatIsReport));

    /// <summary>The schema of <see cref="Analysis.MemoryReadReport"/>.</summary>
    public static PublishedSchema MemoryReadReport { get; } = new("memory-read-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner memory read", typeof(MemoryReadReport));

    /// <summary>The schema of <see cref="Analysis.ThreadPoolReport"/>.</summary>
    public static PublishedSchema ThreadPoolReport { get; } = new("threadpool-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner thread pool report", typeof(ThreadPoolReport));

    /// <summary>The schema of <see cref="Analysis.TimerReport"/>.</summary>
    public static PublishedSchema TimerReport { get; } = new("timer-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner timer report", typeof(TimerReport));

    /// <summary>The schema of <see cref="Analysis.AsyncReport"/>.</summary>
    public static PublishedSchema AsyncReport { get; } = new("async-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner async call report", typeof(AsyncReport));

    /// <summary>The schema of <see cref="Analysis.StringReport"/>.</summary>
    public static PublishedSchema StringReport { get; } = new("string-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner string report", typeof(StringReport));

    /// <summary>The schema of <see cref="Analysis.SyncBlockReport"/>.</summary>
    public static PublishedSchema SyncBlockReport { get; } = new("sync-block-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner sync block report", typeof(SyncBlockReport));

    /// <summary>The schema of <see cref="Analysis.HeapVerificationReport"/>.</summary>
    public static PublishedSchema HeapVerificationReport { get; } = new("heap-verification-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner heap verification report", typeof(HeapVerificationReport));

    /// <summary>The schema of <see cref="Analysis.OutOfMemoryReport"/>.</summary>
    public static PublishedSchema OutOfMemoryReport { get; } = new("out-of-memory-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner out-of-memory report", typeof(OutOfMemoryReport));

    /// <summary>The schema of <see cref="Analysis.SegmentReport"/>.</summary>
    public static PublishedSchema SegmentReport { get; } = new("segment-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner heap segment report", typeof(SegmentReport));

    /// <summary>The schema of <see cref="Analysis.ExceptionListReport"/>.</summary>
    public static PublishedSchema ExceptionListReport { get; } = new("exception-list-report", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner exception list", typeof(ExceptionListReport));

    /// <summary>The schema of <see cref="Analysis.Investigation"/>.</summary>
    public static PublishedSchema Investigation { get; } = new("investigation", Analysis.AnalysisReport.CurrentSchemaVersion, "DumpMiner investigation", typeof(Investigation));

    /// <summary>The schemas of the documents this library writes.</summary>
    public static IReadOnlyList<PublishedSchema> All { get; } = [AnalysisReport, RuleCatalog, DumpInfo, ErrorReport, ModuleReport, Explanation, MemoryReport, DiffReport, RetainedReport, WhatIfReport, ThreadReport, LockReport, TypeReport, ObjectListReport, HeapQuery, HeapQueryReport, FieldListReport, QueryCatalog, ObjectReport, ObjectComparison, StackReport, MethodReport, DecompileReport, MetadataReport, MemberUsageReport, RootPathReport, ReferrerReport, HandleReport, FinalizerQueueReport, SegmentReport, StringReport, SyncBlockReport, HeapVerificationReport, OutOfMemoryReport, RuntimeReport, WhatIsReport, MemoryReadReport, ExceptionListReport, ThreadPoolReport, TimerReport, AsyncReport, ReproduceReport, Investigation];

    /// <summary>Short name, such as <c>analysis-report</c>.</summary>
    public string Name { get; }

    /// <summary>The <c>schemaVersion</c> of the documents this schema describes.</summary>
    public string Version { get; }

    /// <summary>Where the schema is published in the repository: <c>schemas/{Version}/{Name}.schema.json</c>.</summary>
    public string RepositoryPath => $"schemas/{Version}/{Name}.schema.json";

    /// <summary>The schema's <c>$id</c>: the published file of this version, which never changes once the version is released.</summary>
    public Uri Id => new($"https://raw.githubusercontent.com/dudikeleti/DumpMiner/master/{RepositoryPath}");

    /// <summary>The schema's title.</summary>
    public string Title { get; }

    /// <summary>The type of the document.</summary>
    public Type Root { get; }

    /// <summary>
    /// Whether the document is one people and programs write for DumpMiner to read. Such a document has only the
    /// properties its author needs, no other and no <c>schemaVersion</c>; one that DumpMiner writes has every property.
    /// </summary>
    public bool IsInput { get; init; }

    /// <summary>Opens the schema of the version this library writes.</summary>
    public Stream Open() =>
        Root.Assembly.GetManifestResourceStream($"DumpMiner.{Version}/{Name}.schema.json")
        ?? throw new InvalidOperationException($"The schema {Name} {Version} is missing from the build.");

    /// <inheritdoc/>
    public override string ToString() => Name;
}
