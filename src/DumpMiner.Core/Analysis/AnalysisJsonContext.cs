// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;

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
public sealed partial class AnalysisJsonContext : JsonSerializerContext;
