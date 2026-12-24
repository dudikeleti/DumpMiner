// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Serialization;

namespace DumpMiner.Analysis;

/// <summary>
/// How the object whose field was null or zero at an exception compares with the other live objects of its type: how many
/// of them miss the value too, and what those have in common that the others do not. For an element of an array or a list,
/// how many of its elements are missing. The numbers are counted over all of them. They say what goes together, not what
/// caused it.
/// </summary>
public sealed record ValueComparisonEvidence : Evidence
{
    /// <summary>What the field or the element is without: null, or 0.</summary>
    public required MissingValue Missing { get; init; }

    /// <summary>The field, <c>Namespace.Type.Field</c>, with the property's name for the field behind an automatic one; for elements, the name of the array or list.</summary>
    public required string Field { get; init; }

    /// <summary>The property the code read the field through, when its name is another; null otherwise.</summary>
    public string? Property { get; init; }

    /// <summary>The type whose objects were compared; for elements, the type of the array or list.</summary>
    public required string Type { get; init; }

    /// <summary>
    /// What <see cref="Count"/> counts: the objects of the type, those of the types that derive from it too, when the dump
    /// does not show which object had the field, or the elements of one array or list.
    /// </summary>
    public required ComparedGroup Compared { get; init; }

    /// <summary>Number of objects or elements compared, the one the code used among them.</summary>
    public required long Count { get; init; }

    /// <summary>How many of them are without the value in the dump.</summary>
    public required long CountMissing { get; init; }

    /// <summary>How many of them the dump does not show the field of; they are counted in <see cref="Count"/> alone.</summary>
    public required long CountNotRead { get; init; }

    /// <summary>The objects that the code used when it met the null or the zero; for elements, the array or list. Empty when the dump does not show them.</summary>
    public required IReadOnlyList<ObjectRef> Used { get; init; }

    /// <summary>
    /// What nearly all of the objects that miss the value have in common and hardly any of the others do, the most telling
    /// first, at most three; empty when there is nothing, or <see cref="NoTraits"/> says why none was looked for.
    /// </summary>
    public required IReadOnlyList<SharedTrait> Traits { get; init; }

    /// <summary>Why nothing they have in common was looked for; null when it was.</summary>
    public required NoTraitsReason? NoTraits { get; init; }

    /// <summary>The heap query that lists the live objects without the value; null for elements.</summary>
    public required HeapQuery? Query { get; init; }
}

/// <summary>What a value was compared with. New ones may be added.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<ComparedGroup>))]
public enum ComparedGroup
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The live objects of exactly one type.</summary>
    Type,

    /// <summary>The live objects of a type and of the types that derive from it.</summary>
    DerivedTypes,

    /// <summary>The elements of one array or list.</summary>
    Elements,
}

/// <summary>Why nothing that objects without a value have in common was looked for. New ones may be added.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<NoTraitsReason>))]
public enum NoTraitsReason
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>Every object misses the value, so none is there to tell them apart from.</summary>
    AllMissing,

    /// <summary>There are too few objects to tell what sets some apart from chance.</summary>
    TooFewObjects,

    /// <summary>The object that the code used has a value in the dump: the program wrote it after the exception was thrown.</summary>
    SetSince,

    /// <summary>The elements of an array or a list are values and not objects with fields.</summary>
    Elements,
}

/// <summary>Something that nearly all of the objects without a value have in common, and hardly any of the others.</summary>
public sealed record SharedTrait
{
    /// <summary>What they share.</summary>
    public required TraitKind Kind { get; init; }

    /// <summary>The field it is about, as heap queries name it: <c>Source</c>, or <c>Address.Country</c> for one of a struct inside the object.</summary>
    public required string Field { get; init; }

    /// <summary>The value they share, or the type; null for the other kinds, which say it all.</summary>
    public required HeapQueryValue? Value { get; init; }

    /// <summary>How many of the objects without the value have it.</summary>
    public required long Count { get; init; }

    /// <summary>How many of the other objects have it too.</summary>
    public required long CountOfOthers { get; init; }

    /// <summary>Whether the objects that the code used have it; null when the dump does not show them.</summary>
    public required bool? Used { get; init; }
}

/// <summary>What objects can share about a field. New ones may be added.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<TraitKind>))]
public enum TraitKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>One value: equal numbers or texts, or a reference to one object.</summary>
    Value,

    /// <summary>The field is null.</summary>
    Null,

    /// <summary>The field holds an object of one type.</summary>
    Type,

    /// <summary>The field holds an array or a collection without items.</summary>
    Empty,

    /// <summary>The number is below zero.</summary>
    Negative,
}
