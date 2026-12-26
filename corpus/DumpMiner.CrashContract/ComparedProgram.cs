// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.CrashContract;

/// <summary>
/// A <see cref="CrashProgram"/> whose missing value is in one of many objects, or of many elements, and what a correct
/// analysis says of the others.
/// </summary>
/// <remarks>
/// The numbers of the label are counted by the living process, from <see cref="Objects"/>. A test compares the values of
/// every field of those objects, and finds no traits but <see cref="Traits"/>.
/// </remarks>
public abstract class ComparedProgram : CrashProgram
{
    /// <summary>
    /// Every live object of the type of the one whose field the label's key names, that one included; or the elements of
    /// the array or list whose element it names. Empty where the value was in neither, so that there is nothing to compare.
    /// </summary>
    public abstract IReadOnlyList<object?> Objects { get; }

    /// <summary>
    /// Every live object that has the field, of the types that share the base class which declares it too: those to compare
    /// when a dump does not show which object the value was missing in.
    /// </summary>
    public virtual IReadOnlyList<object?> ObjectsWithField => Objects;

    /// <summary>
    /// What the objects that miss the value have in common and the others do not. Empty where nothing does, where there
    /// are too few objects to tell it from chance, and for elements.
    /// </summary>
    public virtual IReadOnlyList<Trait> Traits => [];
}

/// <summary>Something that objects have in common.</summary>
/// <param name="Kind">What is common.</param>
/// <param name="Field">In which field or property, through the structs it is in: <c>Address.Country</c>.</param>
public sealed record Trait(TraitKind Kind, string Field)
{
    public static Trait Value(string field) => new(TraitKind.Value, field);

    public static Trait Null(string field) => new(TraitKind.Null, field);

    public static Trait Type(string field) => new(TraitKind.Type, field);

    public static Trait Empty(string field) => new(TraitKind.Empty, field);

    public static Trait Negative(string field) => new(TraitKind.Negative, field);
}

/// <summary>What objects can have in common in one of their fields.</summary>
public enum TraitKind
{
    /// <summary>The same value, or a reference to the same object.</summary>
    Value,

    /// <summary>No value, where the others have different ones.</summary>
    Null,

    /// <summary>An object of the same type, where those of the others are of another.</summary>
    Type,

    /// <summary>A collection without elements.</summary>
    Empty,

    /// <summary>A number below zero.</summary>
    Negative,
}
