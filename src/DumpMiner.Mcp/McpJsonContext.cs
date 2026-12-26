// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Analysis;

namespace DumpMiner.Mcp;

/// <summary>Serializes the MCP tools' results in their published format.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    AllowOutOfOrderMetadataProperties = true)]
[JsonSerializable(typeof(OpenedDump))]
[JsonSerializable(typeof(ClosedDump))]
[JsonSerializable(typeof(AnalysisOverview))]
[JsonSerializable(typeof(FindingDetail))]
[JsonSerializable(typeof(EvidenceList))]
[JsonSerializable(typeof(ModuleList))]
[JsonSerializable(typeof(ExtractedModules))]
[JsonSerializable(typeof(SavedObjectView))]
[JsonSerializable(typeof(ThreadList))]
[JsonSerializable(typeof(LockList))]
[JsonSerializable(typeof(TypeList))]
[JsonSerializable(typeof(ObjectListView))]
[JsonSerializable(typeof(StringListView))]
[JsonSerializable(typeof(FieldListView))]
[JsonSerializable(typeof(HeapQueryView))]
[JsonSerializable(typeof(SyncBlockListView))]
[JsonSerializable(typeof(HeapVerificationView))]
[JsonSerializable(typeof(OutOfMemoryView))]
[JsonSerializable(typeof(HandleListView))]
[JsonSerializable(typeof(FinalizerQueueView))]
[JsonSerializable(typeof(SegmentListView))]
[JsonSerializable(typeof(RuntimeView))]
[JsonSerializable(typeof(WhatIsView))]
[JsonSerializable(typeof(MemoryReadView))]
[JsonSerializable(typeof(SavedMemoryView))]
[JsonSerializable(typeof(ExceptionListView))]
[JsonSerializable(typeof(ThreadPoolView))]
[JsonSerializable(typeof(TimerListView))]
[JsonSerializable(typeof(AsyncListView))]
[JsonSerializable(typeof(ObjectView))]
[JsonSerializable(typeof(ObjectComparisonView))]
[JsonSerializable(typeof(StackView))]
[JsonSerializable(typeof(MethodView))]
[JsonSerializable(typeof(DecompileView))]
[JsonSerializable(typeof(MetadataView))]
[JsonSerializable(typeof(UsageView))]
[JsonSerializable(typeof(RootPathView))]
[JsonSerializable(typeof(ReferrerView))]
[JsonSerializable(typeof(MemoryView))]
[JsonSerializable(typeof(ReproductionView))]
[JsonSerializable(typeof(RetainedView))]
[JsonSerializable(typeof(WhatIfView))]
[JsonSerializable(typeof(DiffView))]
[JsonSerializable(typeof(RuleCatalog))]
[JsonSerializable(typeof(QueryCatalog))]
[JsonSerializable(typeof(ErrorReport))]
public sealed partial class McpJsonContext : JsonSerializerContext;

/// <summary>Reads the MCP tools' arguments; unknown properties are rejected, so a misspelt argument is never ignored.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(OpenDumpArguments))]
[JsonSerializable(typeof(HandleArguments))]
[JsonSerializable(typeof(AnalyzeDumpArguments))]
[JsonSerializable(typeof(GetFindingArguments))]
[JsonSerializable(typeof(GetEvidenceArguments))]
[JsonSerializable(typeof(ListModulesArguments))]
[JsonSerializable(typeof(ExtractModulesArguments))]
[JsonSerializable(typeof(SaveObjectArguments))]
[JsonSerializable(typeof(ListThreadsArguments))]
[JsonSerializable(typeof(ListLocksArguments))]
[JsonSerializable(typeof(ListTypesArguments))]
[JsonSerializable(typeof(ListObjectsArguments))]
[JsonSerializable(typeof(ListStringsArguments))]
[JsonSerializable(typeof(ListFieldsArguments))]
[JsonSerializable(typeof(QueryHeapArguments))]
[JsonSerializable(typeof(ListSyncBlocksArguments))]
[JsonSerializable(typeof(VerifyHeapArguments))]
[JsonSerializable(typeof(ListHandlesArguments))]
[JsonSerializable(typeof(GetFinalizerQueueArguments))]
[JsonSerializable(typeof(ListSegmentsArguments))]
[JsonSerializable(typeof(GetRuntimeArguments))]
[JsonSerializable(typeof(WhatIsArguments))]
[JsonSerializable(typeof(ReadMemoryArguments))]
[JsonSerializable(typeof(SaveMemoryArguments))]
[JsonSerializable(typeof(ListExceptionsArguments))]
[JsonSerializable(typeof(GetThreadPoolArguments))]
[JsonSerializable(typeof(ListTimersArguments))]
[JsonSerializable(typeof(ListAsyncArguments))]
[JsonSerializable(typeof(GetObjectArguments))]
[JsonSerializable(typeof(CompareObjectsArguments))]
[JsonSerializable(typeof(GetStackArguments))]
[JsonSerializable(typeof(GetMethodArguments))]
[JsonSerializable(typeof(DecompileArguments))]
[JsonSerializable(typeof(GetMetadataArguments))]
[JsonSerializable(typeof(FindUsagesArguments))]
[JsonSerializable(typeof(FindRootsArguments))]
[JsonSerializable(typeof(FindReferrersArguments))]
[JsonSerializable(typeof(GetMemoryArguments))]
[JsonSerializable(typeof(ReproduceExceptionArguments))]
[JsonSerializable(typeof(GetRetainedArguments))]
[JsonSerializable(typeof(WhatIfArguments))]
[JsonSerializable(typeof(DiffDumpsArguments))]
[JsonSerializable(typeof(NoArguments))]
internal sealed partial class McpArgumentsContext : JsonSerializerContext;
