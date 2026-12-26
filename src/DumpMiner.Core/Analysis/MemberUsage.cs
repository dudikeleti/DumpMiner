// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Serialization;

namespace DumpMiner.Analysis;

/// <summary>
/// The code that gives a field its value, the code that makes objects without one, and the code that uses the value, or
/// what a method returns, without a check for null or zero in the same method. It is read from the IL of the dump's modules
/// and says what the code does, not what the program did: reflection, serializers and native code set fields too, and a
/// caller may have made sure that a value is there.
/// </summary>
public sealed record MemberUsage
{
    /// <summary>The field or the method, <c>Namespace.Type.Name</c>, with the property's name for the field behind an automatic one.</summary>
    public required string Member { get; init; }

    /// <summary>Whether it is a field or a method whose result counts.</summary>
    public required MemberKind Kind { get; init; }

    /// <summary>The types of the method's parameters, written as <see cref="Type"/> is, which tell it from others of its name; null for a field.</summary>
    public required IReadOnlyList<string>? Parameters { get; init; }

    /// <summary>File name of the module that defines it.</summary>
    public required string Module { get; init; }

    /// <summary>Its token in that module: <c>0x04xxxxxx</c> of a field, <c>0x06xxxxxx</c> of a method.</summary>
    public required string MetadataToken { get; init; }

    /// <summary>The type of the field, or what the method returns, as C# writes its definition.</summary>
    public required string Type { get; init; }

    /// <summary>What it is when it has no value: null, or 0 for a number, which only a division refuses. Null for a value that code never needs to check, such as a <c>bool</c>.</summary>
    public required MissingValue? Missing { get; init; }

    /// <summary>The places that store to the field, by property setters and object initializers too, or let another method store through its address. Null for a method.</summary>
    public required MemberSets? Sets { get; init; }

    /// <summary>
    /// The places that make an object and leave the field without a value, on some way through the method at least: neither
    /// the constructor nor the method that calls it stores one. Null for a method, a static field and a field of a struct.
    /// </summary>
    public required MemberCreations? Creations { get; init; }

    /// <summary>
    /// The places that need the value, on a way through the method on which nothing found out whether there is one. When the
    /// code leaves that open, such as with a delegate that may check, the place is not listed. Null when
    /// <see cref="Missing"/> is.
    /// </summary>
    public required MemberUses? Uses { get; init; }

    /// <summary>Number of methods that read the field or call the method, with a check or without.</summary>
    public required int CountReaders { get; init; }

    /// <summary>Those of them whose code is not there to read or has too many ways through it to follow; their uses are not listed.</summary>
    public required IReadOnlyList<string> NotFollowed { get; init; }

    /// <summary>Number of modules whose code was searched.</summary>
    public required int CountModules { get; init; }

    /// <summary>The modules that could name the member and whose code neither the dump nor this machine has: there can be more places than those listed.</summary>
    public required IReadOnlyList<string> ModulesNotRead { get; init; }
}

/// <summary>
/// The code that sets, leaves out and uses the field, or uses the result of the method, that an exception was thrown for
/// because it was null or zero. The statement that failed is not among the uses.
/// </summary>
public sealed record MemberUsageEvidence : Evidence
{
    /// <summary>The code, the first places of each kind.</summary>
    public required MemberUsage Usage { get; init; }
}

/// <summary>Kinds of member whose uses can be asked for. New ones may be added.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<MemberKind>))]
public enum MemberKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>A field of an object or of a struct.</summary>
    Field,

    /// <summary>A static field.</summary>
    Static,

    /// <summary>A method, by what it returns.</summary>
    Method,
}

/// <summary>The places that give a field its value: first those that store null or zero, then by module and method.</summary>
/// <param name="Total">Number of places.</param>
/// <param name="CountClearing">Number of places that always store null, or 0 to a number.</param>
/// <param name="Skip">Number of places before <see cref="Items"/>, in this order.</param>
/// <param name="Truncated">Whether places follow <see cref="Items"/>.</param>
/// <param name="Items">The places.</param>
public sealed record MemberSets(int Total, int CountClearing, int Skip, bool Truncated, IReadOnlyList<MemberSet> Items);

/// <summary>The places that leave the field of a new object without a value and store no null or 0 there: first those that always do, then by module and method.</summary>
/// <param name="Total">Number of places.</param>
/// <param name="Skip">Number of places before <see cref="Items"/>, in this order.</param>
/// <param name="Truncated">Whether places follow <see cref="Items"/>.</param>
/// <param name="Items">The places.</param>
public sealed record MemberCreations(int Total, int Skip, bool Truncated, IReadOnlyList<MemberCreation> Items);

/// <summary>The places that need a value and do not check for one, by module and method.</summary>
/// <param name="Total">Number of places.</param>
/// <param name="Skip">Number of places before <see cref="Items"/>, in this order.</param>
/// <param name="Truncated">Whether places follow <see cref="Items"/>.</param>
/// <param name="Items">The places.</param>
public sealed record MemberUses(int Total, int Skip, bool Truncated, IReadOnlyList<MemberUse> Items);

/// <summary>A place in the code of a dump's modules.</summary>
public abstract record CodeLocation
{
    /// <summary>The method that the source has the code in, <c>Namespace.Type.Method</c>; for a lambda or a local function, the one that it is written in.</summary>
    public required string Method { get; init; }

    /// <summary>File name of the module that has the code.</summary>
    public required string Module { get; init; }

    /// <summary>The token of the compiled method in its module (<c>0x06xxxxxx</c>): of a lambda, an iterator or an async method, the one that the compiler made for the code.</summary>
    public required string MetadataToken { get; init; }

    /// <summary>Where in the method's IL.</summary>
    public required int ILOffset { get; init; }

    /// <summary>Where the source has it; null when there is no debug information.</summary>
    public required SourceLocation? Source { get; init; }
}

/// <summary>A place that gives a field its value.</summary>
public sealed record MemberSet : CodeLocation
{
    /// <summary>What it stores, much as the source writes it; null when it lets another method store through the field's address.</summary>
    public required string? Expression { get; init; }

    /// <summary>Whether it always stores null, or 0 to a number.</summary>
    public required bool Clears { get; init; }

    /// <summary>Whether it is in a constructor of the object, or for a static field in the type's static constructor.</summary>
    public required bool InConstructor { get; init; }

    /// <summary>The method's parameter whose value it stores as it came; null when it stores anything else.</summary>
    public required string? Parameter { get; init; }
}

/// <summary>A place that makes an object and leaves its field without a value; one whose method then stores null or 0 there is a <see cref="MemberSet"/> only.</summary>
public sealed record MemberCreation : CodeLocation
{
    /// <summary>The type of the object, as C# writes its definition.</summary>
    public required string Type { get; init; }

    /// <summary>Whether some ways through the method leave the field without a value and others do not, or may not.</summary>
    public required bool Sometimes { get; init; }
}

/// <summary>A place that needs a value and does not check for one.</summary>
public sealed record MemberUse : CodeLocation
{
    /// <summary>The expression that holds the value there, much as the source writes it: <c>order.Customer</c>, or the variable it was copied to.</summary>
    public required string Expression { get; init; }

    /// <summary>What needs the value.</summary>
    public required MemberUseKind Kind { get; init; }

    /// <summary>The field or the method of the value that the code asks for, or the method that it passes the value to, <c>Namespace.Type.Name</c>; null for any other use.</summary>
    public required string? Target { get; init; }
}

/// <summary>How code needs a value to be there. New ones may be added.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<MemberUseKind>))]
public enum MemberUseKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>It reads or calls something of the object, or locks it.</summary>
    Dereferenced,

    /// <summary>It divides by the number.</summary>
    Divided,

    /// <summary>It asks a <c>T?</c> for its value.</summary>
    Unwrapped,

    /// <summary>It passes the value to a method that uses it without a check, or that throws for it.</summary>
    Passed,
}
