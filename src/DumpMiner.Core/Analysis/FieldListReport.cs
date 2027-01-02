// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// What a <see cref="HeapQuery"/> can read of the objects of a type, as <c>dumpminer fields --json</c> writes it: the
/// fields, by the names queries use, what each holds, and the computed values that apply. A page or an agent offers it as
/// a list to choose from, so that nobody has to guess a field's name.
/// </summary>
public sealed record FieldListReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the heap was measured and every runtime in the dump was opened; partial when the heap was measured
    /// but another runtime could not be opened, or a damaged dump lost part of the heap, so the numbers are too low; failed
    /// when the heap was not measured. <see cref="ReasonCode"/> says why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the heap was not measured, or <c>dump-damaged</c> when a damaged dump lost part of it; null when all of it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The full name of the type asked about.</summary>
    public required string Type { get; init; }

    /// <summary>Whether the fields of the types that derive from it are listed too.</summary>
    public required bool Derived { get; init; }

    /// <summary>The field whose object's fields are listed, as <c>Customer</c>; null for the fields of the type itself.</summary>
    public required string? Path { get; init; }

    /// <summary>
    /// The types whose fields are listed, by name: the type and, when asked, those that derive from it and have live
    /// objects; with a <see cref="Path"/>, those of the objects it leads to from the first objects of the type. Empty when
    /// there are none, and null when the heap was not measured.
    /// </summary>
    public required IReadOnlyList<string>? Types { get; init; }

    /// <summary>
    /// When the dump has no such type: types of its live objects whose names resemble the one asked for, closest first.
    /// Null when there are none.
    /// </summary>
    public required IReadOnlyList<string>? SimilarTypes { get; init; }

    /// <summary>The fields, those of the most derived type last, in the order types declare them; null when the heap was not measured.</summary>
    public required IReadOnlyList<QueryField>? Fields { get; init; }

    /// <summary>The computed values that apply to an object of these types, by name, as the query catalog describes them; null when the heap was not measured.</summary>
    public required IReadOnlyList<string>? ComputedValues { get; init; }

    /// <summary>How long it took. Not deterministic: ignore it when comparing reports.</summary>
    public required FieldListTiming Timing { get; init; }

    /// <summary>Lists what a query can read of the objects of a type of an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="options">The type, and which of its fields to list.</param>
    /// <param name="cancellationToken">Cancels the walk of the heap.</param>
    /// <exception cref="ArgumentException">The type has no name, or the path names no field of it.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static FieldListReport Read(DumpSession session, FieldListOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using var measurements = new HeapMeasurements(session);
        return measurements.Fields(options, cancellationToken);
    }

    /// <summary>The fields of a type of a marked heap whose live objects were counted.</summary>
    internal static FieldListReport Of(DumpSession session, DumpSummary dump, HeapGraph graph, FieldListOptions options, CancellationToken cancellationToken)
    {
        long start = Stopwatch.GetTimestamp();
        FieldLister lister = new(session, graph, options, cancellationToken);
        lister.List();
        return Empty(dump, options) with
        {
            Status = RetainedAnalysis.StatusOf(dump, graph.Shortfall),
            ReasonCode = graph.Shortfall,
            Types = lister.Types,
            SimilarTypes = lister.SimilarTypes,
            Fields = lister.Fields,
            ComputedValues = lister.ComputedValues,
            Timing = new FieldListTiming(RetainedAnalysis.Elapsed(start)),
        };
    }

    /// <summary>The report of a dump whose heap cannot be measured, <paramref name="reason"/> saying why.</summary>
    internal static FieldListReport NotMeasured(DumpSummary dump, FieldListOptions options, OutcomeReason reason) => Empty(dump, options) with { ReasonCode = reason };

    private static FieldListReport Empty(DumpSummary dump, FieldListOptions options) => new()
    {
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Tool = ToolInfo.Current,
        Dump = dump,
        Status = RetainedAnalysis.StatusOf(dump, measured: false),
        ReasonCode = null,
        Type = options.Type,
        Derived = options.Derived,
        Path = options.Path,
        Types = null,
        SimilarTypes = null,
        Fields = null,
        ComputedValues = null,
        Timing = new FieldListTiming(0),
    };
}

/// <summary>Which fields a <see cref="FieldListReport"/> lists.</summary>
public sealed record FieldListOptions
{
    /// <summary>The full name of the type, as the type report names it.</summary>
    public required string Type { get; init; }

    /// <summary>Whether to list the fields of the types that derive from it or implement it too.</summary>
    public bool Derived { get; init; } = true;

    /// <summary>A field that references objects, as <c>Customer</c> or <c>Customer.Address</c>, to list the fields of those objects; null for the type's own.</summary>
    public string? Path { get; init; }

    internal static void Validate(FieldListOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.Type))
        {
            throw new ArgumentException("Name a type, as the types report lists it.");
        }

        if (options.Path is { } path && ValuePath.Parse(path).Function is not null)
        {
            throw new ArgumentException($"{path} is a computed value, which has no fields: name the field that references the object.");
        }
    }
}

/// <summary>A field a query can read.</summary>
public sealed record QueryField
{
    /// <summary>The name queries use from an object of the type asked about: <c>Total.Amount</c>, <c>Customer.Name</c>.</summary>
    public required string Name { get; init; }

    /// <summary>
    /// What it holds: for a value, by its declaration; for a reference, what the first objects of the type hold there,
    /// <see cref="QueryValueKind.Object"/> for objects with fields of their own. More than one for a field of type
    /// <c>object</c> that holds different things. Empty when every one of them is null and the declaration does not say.
    /// </summary>
    public required IReadOnlyList<QueryValueKind> Kinds { get; init; }

    /// <summary>The declared type; null when the dump does not say, as for a generic one.</summary>
    public required string? Type { get; init; }

    /// <summary>The type that declares the field, or the field that holds its struct.</summary>
    public required string? DeclaringType { get; init; }

    /// <summary>Whether it can be null: a reference, a nullable value, or a field of a nullable struct.</summary>
    public required bool Nullable { get; init; }

    /// <summary>The names of an enum's values; null for any other field.</summary>
    public required IReadOnlyList<string>? Members { get; init; }
}

/// <summary>How long a field list took, in milliseconds.</summary>
/// <param name="TotalMs">The time the fields took, not that of marking the heap.</param>
public sealed record FieldListTiming(double TotalMs);
