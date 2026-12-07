// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// One object of a dump's managed heap: its type, size, generation and contents, as <c>dumpminer object --json</c>
/// writes it. Exactly one of <see cref="Fields"/>, <see cref="Elements"/> and <see cref="Text"/> is set when the object
/// was read.
/// </summary>
public sealed record ObjectReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the object was read and every runtime in the dump was opened; partial when the object was read but
    /// another runtime could not be opened; failed when a heap walk cannot see the dump's heap, with
    /// <see cref="ReasonCode"/> saying why. A dump that leaves out memory the process never wrote, as macOS dumps do,
    /// is read: that memory reads as zeros, which is what it held.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the object was not read; null when it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The object; null when it was not read.</summary>
    public required HeapObject? Target { get; init; }

    /// <summary>
    /// The fields of an object that is neither an array nor a string, those of its base types included; null otherwise.
    /// The fields of a struct the object holds inline follow as <c>field.inner</c>.
    /// </summary>
    public required IReadOnlyList<ObjectField>? Fields { get; init; }

    /// <summary>The elements of an array; null for any other object.</summary>
    public required ArrayElements? Elements { get; init; }

    /// <summary>The text of a string; null for any other object.</summary>
    public required StringText? Text { get; init; }

    /// <summary>Reads the object that starts at <paramref name="address"/> in an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="address">Where the object starts, as findings, paths and other objects' fields give it.</param>
    /// <param name="options">How much of an array or a string to read.</param>
    /// <param name="cancellationToken">Cancels reading the elements of a large array.</param>
    /// <exception cref="ArgumentOutOfRangeException">A limit in <paramref name="options"/> is negative.</exception>
    /// <exception cref="UnknownObjectException">No object of the managed heap starts at <paramref name="address"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static ObjectReport Read(DumpSession session, ulong address, ObjectOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ObjectOptions.Validate(options);
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        if (RetainedAnalysis.Shortfall(session) is { } shortfall)
        {
            return new ObjectReport
            {
                SchemaVersion = AnalysisReport.CurrentSchemaVersion,
                Tool = ToolInfo.Current,
                Dump = dump,
                Status = AnalysisStatus.Failed,
                ReasonCode = shortfall,
                Target = null,
                Fields = null,
                Elements = null,
                Text = null,
            };
        }

        ClrHeap heap = session.Runtime!.Heap;
        (ClrObject obj, ClrType type, ClrSegment segment) = ObjectReader.At(heap, address) ?? throw new UnknownObjectException(address);
        var reader = new ObjectReader(heap, cancellationToken);
        return new ObjectReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = dump,
            Status = RetainedAnalysis.StatusOf(dump, measured: true),
            ReasonCode = null,
            Target = new HeapObject(Hex.Address(address), type.Name ?? HeapGraph.UnknownType, checked((long)obj.Size), ObjectReader.Generation(segment, address)),
            Fields = type.IsString || type.IsArray ? null : reader.Fields(type, address, interior: false),
            Elements = type.IsArray ? reader.Elements(obj, options) : null,
            Text = type.IsString ? reader.Text(obj, options.MaxTextLength) : null,
        };
    }

    /// <summary>How <see cref="TryParseAddress"/> wants an address written, for messages.</summary>
    public const string AddressFormat = "0x followed by up to 16 hexadecimal digits, such as 0x7f3a2c01d2e8";

    /// <summary>Where to find the address of an object, for messages.</summary>
    public const string AddressHint =
        "Take addresses from this dump's findings and evidence and from other objects' fields: an object's address is where it starts, not an address inside it.";

    /// <summary>Parses an address as reports write it: <see cref="AddressFormat"/>, in either case.</summary>
    public static bool TryParseAddress(string? text, out ulong address)
    {
        address = 0;
        return text.AsSpan() is ['0', 'x' or 'X', .. var digits] && digits.Length is > 0 and <= 16 &&
            ulong.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out address);
    }
}

/// <summary>An object of the managed heap.</summary>
/// <param name="Address">Where it starts.</param>
/// <param name="Type">Full name of its type, as the dump names it.</param>
/// <param name="Size">Its size in bytes, with its header, as the garbage collector counts it.</param>
/// <param name="Generation">The part of the heap it is in; null when the dump does not say.</param>
public sealed record HeapObject(string Address, string Type, long Size, ObjectGeneration? Generation);

/// <summary>The part of the managed heap an object is in. New parts may be added; treat an unknown one as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<ObjectGeneration>))]
public enum ObjectGeneration
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>Generation 0, where small objects are allocated.</summary>
    Gen0,

    /// <summary>Generation 1.</summary>
    Gen1,

    /// <summary>Generation 2, where long-lived small objects end up.</summary>
    Gen2,

    /// <summary>The large object heap: objects of 85,000 bytes and more.</summary>
    Large,

    /// <summary>The pinned object heap, of objects allocated pinned (.NET 5 and later).</summary>
    Pinned,

    /// <summary>A frozen segment, such as one of string literals, which the garbage collector never frees or moves.</summary>
    Frozen,
}

/// <summary>A field of an object, or of a struct an object or array holds inline.</summary>
public sealed record ObjectField
{
    /// <summary>
    /// The field's name; a property's backing field is named after the property. A field of a struct held inline is
    /// named after the field that holds the struct, then a dot: <c>_value.key</c>.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Full name of the type that declares the field, when the object has another field of the same name, declared by
    /// a base type; null otherwise.
    /// </summary>
    public required string? DeclaringType { get; init; }

    /// <summary>
    /// The field's declared type for a value or a struct; null for a reference, whose <see cref="ObjectType"/> names the
    /// type of the object it references, and when the dump does not describe the type.
    /// </summary>
    public required string? Type { get; init; }

    /// <summary>What the field holds.</summary>
    public required ObjectValueKind Kind { get; init; }

    /// <summary>
    /// A value field's value as invariant text: <c>true</c> or <c>false</c>, a decimal integer, a floating-point number
    /// that reads back to the same value, the character itself (<c>U+XXXX</c> for a control character or half of a
    /// surrogate pair), or <c>0x</c> hexadecimal for a pointer or native integer; null for a reference or a struct,
    /// and when the memory cannot be read.
    /// </summary>
    public required string? Value { get; init; }

    /// <summary>The name of the enum member whose value <see cref="Value"/> is; null when the field is not an enum or no member has the value.</summary>
    public required string? EnumMember { get; init; }

    /// <summary>
    /// The address of the object a reference field references; null for other fields and for a null reference. A
    /// reference the dump lacks the memory of reads as null.
    /// </summary>
    public required string? Address { get; init; }

    /// <summary>The type of the object a reference field references; null when there is none.</summary>
    public required string? ObjectType { get; init; }
}

/// <summary>What a field or an array element holds. New kinds may be added; treat an unknown kind as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<ObjectValueKind>))]
public enum ObjectValueKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>A reference to an object, or null.</summary>
    Reference,

    /// <summary>A number, Boolean, character, enum, pointer or native integer.</summary>
    Value,

    /// <summary>
    /// A struct. An array element of this kind has the struct's fields in <see cref="ArrayElement.Fields"/>. A field of
    /// this kind is a struct whose fields are not listed, because it is nested too deep or the dump does not describe
    /// its type; the fields of other structs a field holds are listed in its place, as <c>field.inner</c>.
    /// </summary>
    Struct,
}

/// <summary>Elements of an array, in storage order, which for an array of several dimensions is row by row.</summary>
/// <param name="Length">Number of elements.</param>
/// <param name="ElementType">Full name of the element type; null when the dump does not describe it.</param>
/// <param name="Truncated">Whether elements follow the last of <see cref="Items"/>; false when they were withheld.</param>
/// <param name="Items">The elements read; none when they were withheld.</param>
public sealed record ArrayElements(int Length, string? ElementType, bool Truncated, IReadOnlyList<ArrayElement> Items);

/// <summary>An element of an array.</summary>
public sealed record ArrayElement
{
    /// <summary>Its index in storage order.</summary>
    public required int Index { get; init; }

    /// <summary>What it holds. The fields of a struct element are in <see cref="Fields"/>.</summary>
    public required ObjectValueKind Kind { get; init; }

    /// <summary>A value element's value, as for <see cref="ObjectField.Value"/>; null for other elements.</summary>
    public required string? Value { get; init; }

    /// <summary>The name of the enum member whose value <see cref="Value"/> is; null when there is none.</summary>
    public required string? EnumMember { get; init; }

    /// <summary>The address of the object a reference element references; null for other elements and for a null reference.</summary>
    public required string? Address { get; init; }

    /// <summary>The type of the object a reference element references; null when there is none.</summary>
    public required string? ObjectType { get; init; }

    /// <summary>The fields of a struct element; null for other elements.</summary>
    public required IReadOnlyList<ObjectField>? Fields { get; init; }
}

/// <summary>The text of a string.</summary>
/// <param name="Length">Number of UTF-16 characters in the string.</param>
/// <param name="Value">
/// The text, up to the requested length; half of a surrogate pair, which JSON cannot carry, becomes U+FFFD. Null when
/// it was withheld or the dump lacks its memory.
/// </param>
/// <param name="Truncated">Whether the string is longer than <see cref="Value"/>; false when there is no value.</param>
public sealed record StringText(int Length, string? Value, bool Truncated);

/// <summary>How much of an object an <see cref="ObjectReport"/> reads.</summary>
public sealed record ObjectOptions
{
    /// <summary>Default <see cref="MaxElements"/>.</summary>
    public const int DefaultMaxElements = 100;

    /// <summary>Default <see cref="MaxTextLength"/>.</summary>
    public const int DefaultMaxTextLength = 1024;

    /// <summary>The first array element read.</summary>
    public int ElementOffset { get; init; }

    /// <summary>Most array elements read; 0 for all.</summary>
    public int MaxElements { get; init; } = DefaultMaxElements;

    /// <summary>Most characters of a string read, and the only ones read from the dump; 0 for all.</summary>
    public int MaxTextLength { get; init; } = DefaultMaxTextLength;

    internal static void Validate(ObjectOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.ElementOffset);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxElements);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxTextLength);
    }
}

/// <summary>No object of the managed heap starts at the address given.</summary>
public sealed class UnknownObjectException : Exception
{
    /// <summary>Creates the exception for <paramref name="address"/>.</summary>
    public UnknownObjectException(ulong address)
        : base($"No object of the managed heap starts at {Hex.Address(address)}.") => Address = address;

    /// <inheritdoc/>
    public UnknownObjectException()
    {
    }

    /// <inheritdoc/>
    public UnknownObjectException(string message)
        : base(message)
    {
    }

    /// <inheritdoc/>
    public UnknownObjectException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The address.</summary>
    public ulong Address { get; }
}
