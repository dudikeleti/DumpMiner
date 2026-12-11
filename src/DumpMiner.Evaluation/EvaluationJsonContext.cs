// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;

namespace DumpMiner.Evaluation;

/// <summary>Reads corpus labels and writes evaluation reports of rules and of investigations, with the conventions of the analysis report.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(CaseLabels))]
[JsonSerializable(typeof(SeriesLabels))]
[JsonSerializable(typeof(EvaluationReport))]
[JsonSerializable(typeof(InvestigationEvaluation))]
public sealed partial class EvaluationJsonContext : JsonSerializerContext;
