// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Mcp;

/// <summary>The output schemas of the MCP tools, published in the repository as <c>schemas/{version}/mcp-*.schema.json</c>.</summary>
public static class McpSchemas
{
    /// <summary>The schema of <see cref="Mcp.OpenedDump"/>, the result of <c>open_dump</c>.</summary>
    public static PublishedSchema OpenedDump { get; } = new("mcp-opened-dump", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP open_dump result", typeof(OpenedDump));

    /// <summary>The schema of <see cref="Mcp.ClosedDump"/>, the result of <c>close_dump</c>.</summary>
    public static PublishedSchema ClosedDump { get; } = new("mcp-closed-dump", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP close_dump result", typeof(ClosedDump));

    /// <summary>The schema of <see cref="Mcp.AnalysisOverview"/>, the result of <c>analyze_dump</c>.</summary>
    public static PublishedSchema AnalysisOverview { get; } = new("mcp-analysis-overview", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP analyze_dump result", typeof(AnalysisOverview));

    /// <summary>The schema of <see cref="Mcp.FindingDetail"/>, the result of <c>get_finding</c>.</summary>
    public static PublishedSchema FindingDetail { get; } = new("mcp-finding-detail", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP get_finding result", typeof(FindingDetail));

    /// <summary>The schema of <see cref="Mcp.EvidenceList"/>, the result of <c>get_evidence</c>.</summary>
    public static PublishedSchema EvidenceList { get; } = new("mcp-evidence-list", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP get_evidence result", typeof(EvidenceList));

    /// <summary>The schema of <see cref="Mcp.ModuleList"/>, the result of <c>list_modules</c>.</summary>
    public static PublishedSchema ModuleList { get; } = new("mcp-module-list", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP list_modules result", typeof(ModuleList));

    /// <summary>The schema of <see cref="Mcp.SavedObjectView"/>, the result of <c>save_object</c>.</summary>
    public static PublishedSchema SavedObjectView { get; } = new("mcp-saved-object", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP save_object result", typeof(SavedObjectView));

    /// <summary>The schema of <see cref="Mcp.ExtractedModules"/>, the result of <c>extract_modules</c>.</summary>
    public static PublishedSchema ExtractedModules { get; } = new("mcp-extracted-modules", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP extract_modules result", typeof(ExtractedModules));

    /// <summary>The schema of <see cref="Mcp.ThreadList"/>, the result of <c>list_threads</c>.</summary>
    public static PublishedSchema ThreadList { get; } = new("mcp-thread-list", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP list_threads result", typeof(ThreadList));

    /// <summary>The schema of <see cref="Mcp.LockList"/>, the result of <c>list_locks</c>.</summary>
    public static PublishedSchema LockList { get; } = new("mcp-lock-list", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP list_locks result", typeof(LockList));

    /// <summary>The schema of <see cref="Mcp.TypeList"/>, the result of <c>list_types</c>.</summary>
    public static PublishedSchema TypeList { get; } = new("mcp-type-list", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP list_types result", typeof(TypeList));

    /// <summary>The schema of <see cref="Mcp.ObjectListView"/>, the result of <c>list_objects</c>.</summary>
    public static PublishedSchema ObjectListView { get; } = new("mcp-object-list", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP list_objects result", typeof(ObjectListView));

    /// <summary>The schema of <see cref="Mcp.MethodView"/>, the result of <c>get_method</c>.</summary>
    public static PublishedSchema MethodView { get; } = new("mcp-method-view", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP get_method result", typeof(MethodView));

    /// <summary>The schema of <see cref="Mcp.DecompileView"/>, the result of <c>decompile</c>.</summary>
    public static PublishedSchema DecompileView { get; } = new("mcp-decompile-view", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP decompile result", typeof(DecompileView));

    /// <summary>The schema of <see cref="Mcp.MetadataView"/>, the result of <c>get_metadata</c>.</summary>
    public static PublishedSchema MetadataView { get; } = new("mcp-metadata-view", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP get_metadata result", typeof(MetadataView));

    /// <summary>The schema of <see cref="Mcp.UsageView"/>, the result of <c>find_usages</c>.</summary>
    public static PublishedSchema UsageView { get; } = new("mcp-usage-view", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP find_usages result", typeof(UsageView));

    /// <summary>The schema of <see cref="Mcp.HandleListView"/>, the result of <c>list_handles</c>.</summary>
    public static PublishedSchema HandleListView { get; } = new("mcp-handle-list", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP list_handles result", typeof(HandleListView));

    /// <summary>The schema of <see cref="Mcp.FinalizerQueueView"/>, the result of <c>get_finalizer_queue</c>.</summary>
    public static PublishedSchema FinalizerQueueView { get; } = new("mcp-finalizer-queue", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP get_finalizer_queue result", typeof(FinalizerQueueView));

    /// <summary>The schema of <see cref="Mcp.RuntimeView"/>, the result of <c>get_runtime</c>.</summary>
    public static PublishedSchema RuntimeView { get; } = new("mcp-runtime-view", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP get_runtime result", typeof(RuntimeView));

    /// <summary>The schema of <see cref="Mcp.WhatIsView"/>, the result of <c>what_is</c>.</summary>
    public static PublishedSchema WhatIsView { get; } = new("mcp-whatis-view", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP what_is result", typeof(WhatIsView));

    /// <summary>The schema of <see cref="Mcp.MemoryReadView"/>, the result of <c>read_memory</c>.</summary>
    public static PublishedSchema MemoryReadView { get; } = new("mcp-memory-read-view", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP read_memory result", typeof(MemoryReadView));

    /// <summary>The schema of <see cref="Mcp.SavedMemoryView"/>, the result of <c>save_memory</c>.</summary>
    public static PublishedSchema SavedMemoryView { get; } = new("mcp-saved-memory", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP save_memory result", typeof(SavedMemoryView));

    /// <summary>The schema of <see cref="Mcp.StringListView"/>, the result of <c>list_strings</c>.</summary>
    public static PublishedSchema StringListView { get; } = new("mcp-string-list", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP list_strings result", typeof(StringListView));

    /// <summary>The schema of <see cref="Mcp.FieldListView"/>, the result of <c>list_fields</c>.</summary>
    public static PublishedSchema FieldListView { get; } = new("mcp-field-list", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP list_fields result", typeof(FieldListView));

    /// <summary>The schema of <see cref="Mcp.HeapQueryView"/>, the result of <c>query_heap</c>.</summary>
    public static PublishedSchema HeapQueryView { get; } = new("mcp-heap-query", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP query_heap result", typeof(HeapQueryView));

    /// <summary>The schema of <see cref="Mcp.SyncBlockListView"/>, the result of <c>list_sync_blocks</c>.</summary>
    public static PublishedSchema SyncBlockListView { get; } = new("mcp-sync-block-list", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP list_sync_blocks result", typeof(SyncBlockListView));

    /// <summary>The schema of <see cref="Mcp.HeapVerificationView"/>, the result of <c>verify_heap</c>.</summary>
    public static PublishedSchema HeapVerificationView { get; } = new("mcp-heap-verification", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP verify_heap result", typeof(HeapVerificationView));

    /// <summary>The schema of <see cref="Mcp.OutOfMemoryView"/>, the result of <c>get_out_of_memory</c>.</summary>
    public static PublishedSchema OutOfMemoryView { get; } = new("mcp-out-of-memory", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP get_out_of_memory result", typeof(OutOfMemoryView));

    /// <summary>The schema of <see cref="Mcp.SegmentListView"/>, the result of <c>list_segments</c>.</summary>
    public static PublishedSchema SegmentListView { get; } = new("mcp-segment-list", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP list_segments result", typeof(SegmentListView));

    /// <summary>The schema of <see cref="Mcp.ThreadPoolView"/>, the result of <c>get_threadpool</c>.</summary>
    public static PublishedSchema ThreadPoolView { get; } = new("mcp-threadpool-view", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP get_threadpool result", typeof(ThreadPoolView));

    /// <summary>The schema of <see cref="Mcp.TimerListView"/>, the result of <c>list_timers</c>.</summary>
    public static PublishedSchema TimerListView { get; } = new("mcp-timer-list", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP list_timers result", typeof(TimerListView));

    /// <summary>The schema of <see cref="Mcp.AsyncListView"/>, the result of <c>list_async</c>.</summary>
    public static PublishedSchema AsyncListView { get; } = new("mcp-async-list", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP list_async result", typeof(AsyncListView));

    /// <summary>The schema of <see cref="Mcp.ExceptionListView"/>, the result of <c>list_exceptions</c>.</summary>
    public static PublishedSchema ExceptionListView { get; } = new("mcp-exception-list", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP list_exceptions result", typeof(ExceptionListView));

    /// <summary>The schema of <see cref="Mcp.ObjectView"/>, the result of <c>get_object</c>.</summary>
    public static PublishedSchema ObjectView { get; } = new("mcp-object-view", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP get_object result", typeof(ObjectView));

    /// <summary>The schema of <see cref="Mcp.ObjectComparisonView"/>, the result of <c>compare_objects</c>.</summary>
    public static PublishedSchema ObjectComparisonView { get; } = new("mcp-object-comparison", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP compare_objects result", typeof(ObjectComparisonView));

    /// <summary>The schema of <see cref="Mcp.StackView"/>, the result of <c>get_stack</c>.</summary>
    public static PublishedSchema StackView { get; } = new("mcp-stack", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP get_stack result", typeof(StackView));

    /// <summary>The schema of <see cref="Mcp.RootPathView"/>, the result of <c>find_roots</c>.</summary>
    public static PublishedSchema RootPathView { get; } = new("mcp-root-path-view", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP find_roots result", typeof(RootPathView));

    /// <summary>The schema of <see cref="Mcp.ReferrerView"/>, the result of <c>find_referrers</c>.</summary>
    public static PublishedSchema ReferrerView { get; } = new("mcp-referrer-view", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP find_referrers result", typeof(ReferrerView));

    /// <summary>The schema of <see cref="Mcp.ReproductionView"/>, the result of <c>reproduce_exception</c>.</summary>
    public static PublishedSchema ReproductionView { get; } = new("mcp-reproduction", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP reproduce_exception result", typeof(ReproductionView));

    /// <summary>The schema of <see cref="Mcp.MemoryView"/>, the result of <c>get_memory</c>.</summary>
    public static PublishedSchema MemoryView { get; } = new("mcp-memory-view", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP get_memory result", typeof(MemoryView));

    /// <summary>The schema of <see cref="Mcp.RetainedView"/>, the result of <c>get_retained</c>.</summary>
    public static PublishedSchema RetainedView { get; } = new("mcp-retained-view", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP get_retained result", typeof(RetainedView));

    /// <summary>The schema of <see cref="Mcp.WhatIfView"/>, the result of <c>what_if</c>.</summary>
    public static PublishedSchema WhatIfView { get; } = new("mcp-whatif-view", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP what_if result", typeof(WhatIfView));

    /// <summary>The schema of <see cref="Mcp.DiffView"/>, the result of <c>diff_dumps</c>.</summary>
    public static PublishedSchema DiffView { get; } = new("mcp-diff-view", AnalysisReport.CurrentSchemaVersion, "DumpMiner MCP diff_dumps result", typeof(DiffView));

    /// <summary>The schemas of the documents the MCP server writes besides those of the Core library.</summary>
    public static IReadOnlyList<PublishedSchema> All { get; } = [OpenedDump, ClosedDump, AnalysisOverview, FindingDetail, EvidenceList, ModuleList, ExtractedModules, ThreadList, LockList, TypeList, ObjectListView, HandleListView, FinalizerQueueView, SegmentListView, StringListView, FieldListView, HeapQueryView, SyncBlockListView, HeapVerificationView, OutOfMemoryView, RuntimeView, WhatIsView, MemoryReadView, ExceptionListView, ThreadPoolView, TimerListView, AsyncListView, ObjectView, SavedObjectView, SavedMemoryView, ObjectComparisonView, StackView, MethodView, DecompileView, MetadataView, UsageView, RootPathView, ReferrerView, MemoryView, RetainedView, WhatIfView, DiffView, ReproductionView];
}
