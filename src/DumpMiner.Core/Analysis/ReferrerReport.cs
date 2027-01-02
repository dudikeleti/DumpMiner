// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Serialization;

namespace DumpMiner.Analysis;

/// <summary>
/// What references one object of a dump's managed heap: the roots that reference it directly and the live objects
/// whose fields or elements hold it, as <c>dumpminer referrers --json</c> writes it.
/// </summary>
public sealed record ReferrerReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the references were searched and every runtime in the dump was opened; partial when they were
    /// searched but another runtime could not be opened, or a damaged dump lost part of the heap, so referrers can be missing;
    /// failed when a heap walk cannot see the dump's heap. <see cref="ReasonCode"/> says why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the references were not searched, or <c>dump-damaged</c> when a damaged dump lost some of them; null when all were.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The object; null when the references were not searched.</summary>
    public required HeapObject? Target { get; init; }

    /// <summary>
    /// Whether a root reaches the object. Only references between live objects are indexed, so the referrers of an
    /// object that no root reaches are not listed. Null when the references were not searched, and when no root reaches it in what
    /// is left of a damaged dump.
    /// </summary>
    public required bool? Live { get; init; }

    /// <summary>
    /// Number of threads whose stacks could not be read: an object only their locals hold reads as not live. Null when
    /// the references were not searched.
    /// </summary>
    public required int? UnscannedThreadStacks { get; init; }

    /// <summary>
    /// The roots that reference the object directly, by kind and name: a thread's stack and the finalization queue count
    /// as one root each. Null when the references were not searched or the object is not live.
    /// </summary>
    public required IReadOnlyList<PathRoot>? Roots { get; init; }

    /// <summary>The live objects that reference the object; null when the references were not searched or the object is not live.</summary>
    public required ReferrerList? Referrers { get; init; }
}

/// <summary>The live objects that reference an object, and one page of them.</summary>
/// <param name="Total">Number of distinct live objects that reference it.</param>
/// <param name="ByType">How many of them are of each type: all types, most first, then by name.</param>
/// <param name="Type">The type the items are limited to; null for every type.</param>
/// <param name="Matching">Number of referrers of <see cref="Type"/>; <see cref="Total"/> when it is null.</param>
/// <param name="Skip">Number of matching referrers before the first of <see cref="Items"/>; at most <see cref="Matching"/>.</param>
/// <param name="Truncated">Whether matching referrers follow the last of <see cref="Items"/>.</param>
/// <param name="Items">The referrers on this page, in the order of <see cref="ByType"/>, then by address.</param>
public sealed record ReferrerList(int Total, IReadOnlyList<ReferrerTypeCount> ByType, string? Type, int Matching, int Skip, bool Truncated, IReadOnlyList<Referrer> Items);

/// <summary>How many of an object's referrers are of one type.</summary>
/// <param name="Type">Full name of the type, as the dump names it.</param>
/// <param name="Count">Number of referrers of that type.</param>
public sealed record ReferrerTypeCount(string Type, int Count);

/// <summary>A live object that references another, and how.</summary>
public sealed record Referrer
{
    /// <summary>Where the referrer starts.</summary>
    public required string Address { get; init; }

    /// <summary>Full name of the referrer's type, as the dump names it.</summary>
    public required string Type { get; init; }

    /// <summary>The referrer's size in bytes, with its header.</summary>
    public required long Size { get; init; }

    /// <summary>The part of the heap the referrer is in; null when the dump does not say.</summary>
    public required ObjectGeneration? Generation { get; init; }

    /// <summary>
    /// How the first of its references to the object is held: a field, an array element, or a dependent handle (such as
    /// an entry of a <c>ConditionalWeakTable</c>) whose key is the referrer.
    /// </summary>
    public required ReferenceKind Kind { get; init; }

    /// <summary>
    /// The referrer's field that holds the object, as object paths name fields; a field of a struct the referrer holds
    /// inline as <c>outer.inner</c>, and the field of an array's struct element by its own name. Null for an element of
    /// an array of references, for a dependent handle, and where no declared field holds it, as in the data a .NET 11
    /// runtime async continuation keeps after its declared fields.
    /// </summary>
    public required string? Field { get; init; }

    /// <summary>The first element of an array that holds the object; null when the referrer is not an array.</summary>
    public required int? Index { get; init; }

    /// <summary>How many of the referrer's references point at the object: at least 1.</summary>
    public required int Slots { get; init; }
}

/// <summary>How an object holds a reference to another. New kinds may be added; treat an unknown kind as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<ReferenceKind>))]
public enum ReferenceKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>
    /// An instance field, a field of a struct the object holds inline, or data after the declared fields that no field
    /// names, as a .NET 11 runtime async continuation keeps its saved locals.
    /// </summary>
    Field,

    /// <summary>An element of an array, or a field of an array's struct element.</summary>
    Element,

    /// <summary>A dependent handle whose primary object is the referrer keeps the object alive, as a <c>ConditionalWeakTable</c> does.</summary>
    DependentHandle,
}

/// <summary>Which referrers of an object a <see cref="ReferrerReport"/> lists.</summary>
public sealed record ReferrerOptions
{
    /// <summary>Default <see cref="Top"/>.</summary>
    public const int DefaultTop = 50;

    /// <summary>Only referrers of this type, by its full name as the report's <see cref="ReferrerList.ByType"/> names it; null for every type.</summary>
    public string? Type { get; init; }

    /// <summary>Number of matching referrers to skip.</summary>
    public int Skip { get; init; }

    /// <summary>Most referrers listed; 0 for all.</summary>
    public int Top { get; init; } = DefaultTop;

    internal static void Validate(ReferrerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Skip);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Top);
    }
}
