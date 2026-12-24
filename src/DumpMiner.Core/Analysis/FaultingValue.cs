// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Serialization;

namespace DumpMiner.Analysis;

/// <summary>
/// The value that was null or zero at the statement an exception was thrown from, and where it came from. It says what the
/// dump shows, not whose mistake it is.
/// </summary>
public sealed record FaultingValue
{
    /// <summary>What was found where a value was needed.</summary>
    public required MissingValue Missing { get; init; }

    /// <summary>The expression that held it, much as the source writes it: <c>order.Customer</c>.</summary>
    public required string Expression { get; init; }

    /// <summary>The method whose statement used it, <c>Namespace.Type.Method</c>. The compiler may have put its code into the method that the stack shows.</summary>
    public required string Method { get; init; }

    /// <summary>Where the source uses it; null when there is no debug information.</summary>
    public SourceLocation? Source { get; init; }

    /// <summary>
    /// The places that held it, from the one the statement used back to where it came from, as far as the dump tells: a
    /// local variable, the argument it was copied from, the field that the caller passed.
    /// Empty when the expression is no such place and the dump does not tell which part of it was missing.
    /// </summary>
    public required IReadOnlyList<ValueSource> Sources { get; init; }

    /// <summary>
    /// The expression that the last of them got it from, when the dump does not tell which part of it was missing; null when
    /// the sources end where the value came from, or nothing more is known.
    /// </summary>
    public string? From { get; init; }

    /// <summary>What shows it, at least one.</summary>
    public required IReadOnlyList<FaultingValueBasis> Basis { get; init; }

    /// <summary>Whether the expression has a value in the dump, so that the program wrote one after the exception was thrown.</summary>
    public required bool SetSince { get; init; }
}

/// <summary>What was found where a value was needed.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<MissingValue>))]
public enum MissingValue
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>A null reference, or a <c>T?</c> without a value.</summary>
    Null,

    /// <summary>The number 0, as a divisor.</summary>
    Zero,
}

/// <summary>What shows that a value was null or zero. New ones may be added.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<FaultingValueBasis>))]
public enum FaultingValueBasis
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The dump still shows the expression null or zero.</summary>
    Read,

    /// <summary>The instruction that failed got its null or zero from where the expression reads it.</summary>
    Instruction,

    /// <summary>The exception itself says that a value was refused, and only this one can be meant.</summary>
    Exception,

    /// <summary>Nothing else in the statement can throw this exception.</summary>
    OnlyCandidate,
}

/// <summary>A place that held the null or the zero.</summary>
public sealed record ValueSource
{
    /// <summary>What kind of place it is.</summary>
    public required ValueSourceKind Kind { get; init; }

    /// <summary>
    /// Its name: <c>Namespace.Type.Field</c> for a field, with the property's name for the field behind an automatic one;
    /// the collection's name and the index for an element, <c>Namespace.Type.Items[4]</c>; the variable's own name;
    /// <c>Namespace.Type.Method</c> for what a method returned; the type for a cast.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>The property the code read the field through, when its name is another; null otherwise.</summary>
    public string? Property { get; init; }

    /// <summary>The method whose variable it is, <c>Namespace.Type.Method</c>; null for a place that belongs to no method.</summary>
    public string? Method { get; init; }

    /// <summary>The object that holds the field; null for other places, and when the dump does not show it.</summary>
    public ObjectRef? Holder { get; init; }
}

/// <summary>Kinds of place that hold a value. New ones may be added.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<ValueSourceKind>))]
public enum ValueSourceKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>A field of an object or of a struct.</summary>
    Field,

    /// <summary>A static field.</summary>
    Static,

    /// <summary>An element of an array or a list.</summary>
    Element,

    /// <summary>A parameter of a method.</summary>
    Argument,

    /// <summary>A local variable.</summary>
    Local,

    /// <summary>A variable that a lambda or a local function captured.</summary>
    Captured,

    /// <summary>What a method returned, or left in an <c>out</c> variable.</summary>
    Return,

    /// <summary>The <c>as</c> of an object that is of another type.</summary>
    Cast,
}
