// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization;
using DumpMiner.Diff;
using DumpMiner.Memory;
using DumpMiner.Modules;
using DumpMiner.Serialization;

namespace DumpMiner.Analysis;

/// <summary>Serializes DumpMiner's JSON documents in their published format.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    AllowOutOfOrderMetadataProperties = true)]
[JsonSerializable(typeof(AnalysisReport))]
[JsonSerializable(typeof(DumpInfo))]
[JsonSerializable(typeof(RuleCatalog))]
[JsonSerializable(typeof(ErrorReport))]
[JsonSerializable(typeof(ModuleReport))]
[JsonSerializable(typeof(Explanation))]
[JsonSerializable(typeof(MemoryReport))]
[JsonSerializable(typeof(DiffReport))]
[JsonSerializable(typeof(RetainedReport))]
[JsonSerializable(typeof(WhatIfReport))]
[JsonSerializable(typeof(ThreadReport))]
[JsonSerializable(typeof(LockReport))]
[JsonSerializable(typeof(ReproduceReport))]
[JsonSerializable(typeof(TypeReport))]
[JsonSerializable(typeof(ObjectListReport))]
[JsonSerializable(typeof(HeapQuery))]
[JsonSerializable(typeof(HeapQueryReport))]
[JsonSerializable(typeof(FieldListReport))]
[JsonSerializable(typeof(QueryCatalog))]
[JsonSerializable(typeof(ObjectReport))]
[JsonSerializable(typeof(ObjectComparison))]
[JsonSerializable(typeof(StackReport))]
[JsonSerializable(typeof(MethodReport))]
[JsonSerializable(typeof(DecompileReport))]
[JsonSerializable(typeof(MetadataReport))]
[JsonSerializable(typeof(MemberUsageReport))]
[JsonSerializable(typeof(RootPathReport))]
[JsonSerializable(typeof(ReferrerReport))]
[JsonSerializable(typeof(HandleReport))]
[JsonSerializable(typeof(FinalizerQueueReport))]
[JsonSerializable(typeof(SegmentReport))]
[JsonSerializable(typeof(StringReport))]
[JsonSerializable(typeof(SyncBlockReport))]
[JsonSerializable(typeof(HeapVerificationReport))]
[JsonSerializable(typeof(OutOfMemoryReport))]
[JsonSerializable(typeof(RuntimeReport))]
[JsonSerializable(typeof(WhatIsReport))]
[JsonSerializable(typeof(MemoryReadReport))]
[JsonSerializable(typeof(ExceptionListReport))]
[JsonSerializable(typeof(ThreadPoolReport))]
[JsonSerializable(typeof(TimerReport))]
[JsonSerializable(typeof(AsyncReport))]
[JsonSerializable(typeof(Investigation))]
public sealed partial class AnalysisJsonContext : JsonSerializerContext
{
    /// <summary>Reads these documents when written by another minor version of their format; see <see cref="TolerantJson"/>.</summary>
    public static JsonSerializerOptions Tolerant => field ??= TolerantJson.For(Default);

    /// <summary>Writes like <see cref="Default"/> but fails on the Unknown member of an open enum.</summary>
    internal static JsonSerializerOptions Checked => field ??= TolerantJson.Checked(Default);

    /// <summary>The spelling of <paramref name="value"/> in DumpMiner's JSON documents.</summary>
    public static string Wire<T>(T value)
        where T : struct, Enum => JsonSerializer.SerializeToElement(value, typeof(T), Default).GetString()!;
}
