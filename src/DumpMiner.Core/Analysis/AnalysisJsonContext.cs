// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Dumps;

namespace DumpMiner.Analysis;

/// <summary>Serializes reports and dump summaries in the published JSON format.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    AllowOutOfOrderMetadataProperties = true)]
[JsonSerializable(typeof(AnalysisReport))]
[JsonSerializable(typeof(DumpSummary))]
public sealed partial class AnalysisJsonContext : JsonSerializerContext;
