// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;

namespace DumpMiner.Diff;

/// <summary>
/// Writes and reads a <see cref="HeapCensus"/> between processes of one build, such as an engine and its host. Not a
/// published format: it has no schema and may change in any version.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(HeapCensus))]
internal sealed partial class CensusJsonContext : JsonSerializerContext;
