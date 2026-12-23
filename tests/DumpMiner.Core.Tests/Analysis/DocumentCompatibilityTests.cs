// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

/// <summary>
/// The golden documents of the other JSON outputs that share the analysis report's version: samples in the shape the
/// commands write, with neutral names, paths and addresses. The analysis report has its own sample in
/// <see cref="CompatibilityTests"/>, and the MCP results theirs in the MCP tests.
/// </summary>
public sealed class DocumentCompatibilityTests
{
    private const string Golden = "tests/golden";

    private static readonly Dictionary<string, JsonTypeInfo> Documents = new(StringComparer.Ordinal)
    {
        ["diff-report"] = AnalysisJsonContext.Default.DiffReport,
        ["decompile-report"] = AnalysisJsonContext.Default.DecompileReport,
        ["dump-info"] = AnalysisJsonContext.Default.DumpInfo,
        ["error-report"] = AnalysisJsonContext.Default.ErrorReport,
        ["exception-list-report"] = AnalysisJsonContext.Default.ExceptionListReport,
        ["explanation"] = AnalysisJsonContext.Default.Explanation,
        ["finalizer-queue-report"] = AnalysisJsonContext.Default.FinalizerQueueReport,
        ["handle-report"] = AnalysisJsonContext.Default.HandleReport,
        ["heap-verification-report"] = AnalysisJsonContext.Default.HeapVerificationReport,
        ["investigation"] = AnalysisJsonContext.Default.Investigation,
        ["lock-report"] = AnalysisJsonContext.Default.LockReport,
        ["member-usage-report"] = AnalysisJsonContext.Default.MemberUsageReport,
        ["memory-report"] = AnalysisJsonContext.Default.MemoryReport,
        ["metadata-report"] = AnalysisJsonContext.Default.MetadataReport,
        ["method-report"] = AnalysisJsonContext.Default.MethodReport,
        ["module-report"] = AnalysisJsonContext.Default.ModuleReport,
        ["object-comparison"] = AnalysisJsonContext.Default.ObjectComparison,
        ["object-list-report"] = AnalysisJsonContext.Default.ObjectListReport,
        ["object-report"] = AnalysisJsonContext.Default.ObjectReport,
        ["out-of-memory-report"] = AnalysisJsonContext.Default.OutOfMemoryReport,
        ["referrer-report"] = AnalysisJsonContext.Default.ReferrerReport,
        ["reproduce-report"] = AnalysisJsonContext.Default.ReproduceReport,
        ["retained-report"] = AnalysisJsonContext.Default.RetainedReport,
        ["root-path-report"] = AnalysisJsonContext.Default.RootPathReport,
        ["rule-catalog"] = AnalysisJsonContext.Default.RuleCatalog,
        ["runtime-report"] = AnalysisJsonContext.Default.RuntimeReport,
        ["whatis-report"] = AnalysisJsonContext.Default.WhatIsReport,
        ["memory-read-report"] = AnalysisJsonContext.Default.MemoryReadReport,
        ["threadpool-report"] = AnalysisJsonContext.Default.ThreadPoolReport,
        ["timer-report"] = AnalysisJsonContext.Default.TimerReport,
        ["async-report"] = AnalysisJsonContext.Default.AsyncReport,
        ["segment-report"] = AnalysisJsonContext.Default.SegmentReport,
        ["stack-report"] = AnalysisJsonContext.Default.StackReport,
        ["string-report"] = AnalysisJsonContext.Default.StringReport,
        ["sync-block-report"] = AnalysisJsonContext.Default.SyncBlockReport,
        ["thread-report"] = AnalysisJsonContext.Default.ThreadReport,
        ["type-report"] = AnalysisJsonContext.Default.TypeReport,
        ["whatif-report"] = AnalysisJsonContext.Default.WhatIfReport,
        ["heap-query-report"] = AnalysisJsonContext.Default.HeapQueryReport,
        ["field-list-report"] = AnalysisJsonContext.Default.FieldListReport,
        ["query-catalog"] = AnalysisJsonContext.Default.QueryCatalog,
    };

    public static TheoryData<string> Names => [.. Documents.Keys];

    [Fact]
    public void Every_published_document_but_the_evaluation_reports_has_a_golden_document()
    {
        string[] schemas = [.. Directory.EnumerateFiles(RepositoryFiles.PathOf($"schemas/{AnalysisReport.CurrentSchemaVersion}"), "*.schema.json")
            .Select(f => Path.GetFileName(f)[..^".schema.json".Length])
            .Where(name => name is not ("evaluation-report" or "investigation-evaluation"))];
        string[] goldens = [.. Directory.EnumerateFiles(RepositoryFiles.PathOf($"{Golden}/{AnalysisReport.CurrentSchemaVersion}"), "*.json")
            .Select(f => Path.GetFileNameWithoutExtension(f))];

        Assert.Empty(schemas.Except(goldens, StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void The_golden_document_of_this_version_reads_strictly_and_writes_back_unchanged(string name)
    {
        string path = $"{Golden}/{AnalysisReport.CurrentSchemaVersion}/{name}.json";
        JsonTypeInfo type = Documents[name];

        // A strict read fails on a property the golden lacks: add it to the golden by hand, or replace the golden with
        // the command's new output, then run with DUMPMINER_UPDATE_SCHEMA=1 to format it as the types write it.
        object document = JsonSerializer.Deserialize(RepositoryFiles.ReadText(path), type)!;

        SchemaSnapshot.AssertMatches(Serialize(document, type), path);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Every_golden_document_of_this_major_version_reads_with_the_tolerant_options(string name)
    {
        string[] paths = [.. Directory.EnumerateFiles(RepositoryFiles.PathOf(Golden), $"{name}.json", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(RepositoryFiles.Root, f).Replace('\\', '/'))
            .Where(p => Major(VersionOf(p)) == Major(AnalysisReport.CurrentSchemaVersion))];
        Assert.Contains($"{Golden}/{AnalysisReport.CurrentSchemaVersion}/{name}.json", paths);

        Assert.All(paths, path =>
        {
            string json = RepositoryFiles.ReadText(path);

            Assert.Equal(VersionOf(path), JsonNode.Parse(json)!["schemaVersion"]!.GetValue<string>());
            Assert.NotNull(JsonSerializer.Deserialize(json, Documents[name].Type, AnalysisJsonContext.Tolerant));
        });
    }

    /// <summary>A query someone saved keeps working, and is written as it was: the only document people write and DumpMiner reads.</summary>
    [Fact]
    public void Every_golden_query_of_this_major_version_is_read_and_written_back_unchanged()
    {
        string[] paths = [.. Directory.EnumerateFiles(RepositoryFiles.PathOf(Golden), "heap-query.json", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(RepositoryFiles.Root, f).Replace('\\', '/'))
            .Where(p => Major(VersionOf(p)) == Major(AnalysisReport.CurrentSchemaVersion))];
        Assert.Contains($"{Golden}/{AnalysisReport.CurrentSchemaVersion}/heap-query.json", paths);

        Assert.All(paths, static path => Assert.Equal(
            RepositoryFiles.ReadText(path).Replace($"schemas/{VersionOf(path)}/", $"schemas/{AnalysisReport.CurrentSchemaVersion}/", StringComparison.Ordinal),
            HeapQuery.Parse(RepositoryFiles.ReadText(path)).ToFile().ReplaceLineEndings("\n") + "\n"));
    }

    // Indented JSON uses the platform's line ending; golden files use LF on every platform.
    private static string Serialize(object document, JsonTypeInfo type) =>
        JsonSerializer.Serialize(document, type).ReplaceLineEndings("\n") + "\n";

    private static string VersionOf(string path) => path.Split('/')[^2];

    private static int Major(string version) => Version.Parse(version).Major;
}
