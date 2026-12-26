// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Serialization;
using DumpMiner.Code;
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
    /// another runtime could not be opened, or a damaged dump lost part of the heap that <see cref="Retained"/> is measured on;
    /// failed when a heap walk cannot see the dump's heap. <see cref="ReasonCode"/> says why. A dump that leaves out memory the
    /// process never wrote, as macOS dumps do, is read: that memory reads as zeros, which is what it held.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the object was not read, or <c>dump-damaged</c> when what it retains is too low; null otherwise.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The object; null when it was not read.</summary>
    public required HeapObject? Target { get; init; }

    /// <summary>The address of the type's method table, the runtime's description of the type; null when the object was not read.</summary>
    public required string? MethodTable { get; init; }

    /// <summary>
    /// File name of the module that defines the type, as <c>modules</c> lists it (for an array, the module of its
    /// element type's definition, as the runtime records it); null when the object was not read or the runtime does not say.
    /// </summary>
    public required string? TypeModule { get; init; }

    /// <summary>
    /// The type's metadata token in <see cref="TypeModule"/>, as <c>0x</c> and 8 hexadecimal digits (a TypeDef,
    /// <c>0x02...</c>); null for a type without one, such as an array, and when the object was not read.
    /// </summary>
    public required string? TypeToken { get; init; }

    /// <summary>The object's header word, decoded; null when the object was not read or the dump lacks the memory in front of it.</summary>
    public required ObjectHeader? Header { get; init; }

    /// <summary>
    /// The exception, its message, stack and inner exceptions, when the object is one; null for any other object. An
    /// exception object that was never thrown has no stack.
    /// </summary>
    public required ExceptionDetail? Exception { get; init; }

    /// <summary>The methods a delegate calls, and the objects it calls them on; null for any other object.</summary>
    public required DelegateCalls? Delegate { get; init; }

    /// <summary>
    /// What the object keeps alive and what keeps it alive; null unless asked for, because it measures the whole heap, and
    /// when no root reaches the object in what is left of a damaged dump.
    /// </summary>
    public required ObjectRetained? Retained { get; init; }

    /// <summary>The file the object was saved to, when asked; null otherwise.</summary>
    public required SavedObject? Saved { get; init; }

    /// <summary>
    /// The fields of an object that is neither an array nor a string, those of its base types included; null otherwise.
    /// The fields of a struct the object holds inline follow as <c>field.inner</c>.
    /// </summary>
    public required IReadOnlyList<ObjectField>? Fields { get; init; }

    /// <summary>
    /// The fields of <see cref="Fields"/> that hold a struct inline whose fields are listed in its place, outermost
    /// first, in the order of <see cref="Fields"/>; null when <see cref="Fields"/> is null.
    /// </summary>
    public required IReadOnlyList<InlineStruct>? Structs { get; init; }

    /// <summary>The elements of an array; null for any other object.</summary>
    public required ArrayElements? Elements { get; init; }

    /// <summary>The text of a string; null for any other object.</summary>
    public required StringText? Text { get; init; }

    /// <summary>
    /// How the object lies in memory, part by part from its header word, with its first bytes; null when the object was
    /// not read.
    /// </summary>
    public required ObjectLayout? Layout { get; init; }

    /// <summary>Reads the object that starts at <paramref name="address"/> in an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="address">Where the object starts, as findings, paths and other objects' fields give it.</param>
    /// <param name="options">How much of an array or a string to read, whether to measure what the object retains, and whether to save it to a file.</param>
    /// <param name="cancellationToken">Cancels reading the elements of a large array, and measuring the heap.</param>
    /// <exception cref="ArgumentOutOfRangeException">A limit in <paramref name="options"/> is negative.</exception>
    /// <exception cref="UnknownObjectException">No object of the managed heap starts at <paramref name="address"/>.</exception>
    /// <exception cref="ObjectSaveException">The object was to be saved to a file that exists or cannot be written.</exception>
    /// <exception cref="InvalidDataException">The object was to be saved, and the dump lacks part of it.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static ObjectReport Read(DumpSession session, ulong address, ObjectOptions options, CancellationToken cancellationToken = default) =>
        Read(session, address, options, dominators: null, cancellationToken);

    /// <summary>
    /// As <see cref="Read(DumpSession, ulong, ObjectOptions, CancellationToken)"/>; when <paramref name="dominators"/> is
    /// set, what the object retains is read from the dominators it gives, which stay the caller's.
    /// </summary>
    internal static ObjectReport Read(DumpSession session, ulong address, ObjectOptions options, Func<HeapDominators>? dominators, CancellationToken cancellationToken)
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
                MethodTable = null,
                TypeModule = null,
                TypeToken = null,
                Header = null,
                Exception = null,
                Delegate = null,
                Retained = null,
                Saved = null,
                Fields = null,
                Structs = null,
                Elements = null,
                Text = null,
                Layout = null,
            };
        }

        ClrRuntime runtime = session.Runtime!;
        ClrHeap heap = runtime.Heap;
        (ClrObject obj, ClrType type, ClrSegment segment) = ObjectReader.At(heap, address) ?? throw new UnknownObjectException(address);
        var reader = new ObjectReader(heap, new FieldSignatures(session), cancellationToken);
        SavedObject? saved = options.Save is { } save ? ObjectFile.Save(runtime.DataTarget.DataReader, obj, type, save, cancellationToken) : null;
        List<InlineStruct>? structs = type.IsString || type.IsArray ? null : [];
        List<int>? sizes = structs is null ? null : [];
        (ObjectRetained? Kept, OutcomeReason? Shortfall)? retained = options.Retained ? Retention(session, address, dominators, cancellationToken) : null;
        List<ObjectField>? fields = structs is null ? null : reader.Fields(type, address, interior: false, sizes, structs);
        return new ObjectReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = dump,
            Status = RetainedAnalysis.StatusOf(dump, retained?.Shortfall),
            ReasonCode = retained?.Shortfall,
            Target = ObjectReader.Describe(obj, type, segment),
            MethodTable = Hex.Address(type.MethodTable),
            TypeModule = ClrMapping.FileName(type.Module?.Name),
            TypeToken = Hex.Token(type.MetadataToken),
            Header = ObjectHeaders.Read(session, obj, type),
            Exception = type.IsException && obj.AsException() is { } exception ? Describe(session, exception) : null,
            Delegate = DelegateCallReader.Read(obj, type, options),
            Retained = retained?.Kept,
            Saved = saved,
            Fields = fields,
            Structs = structs,
            Elements = type.IsArray ? reader.Elements(obj, options) : null,
            Text = type.IsString ? reader.Text(obj, options.MaxTextLength) : null,
            Layout = ObjectLayouts.Read(runtime, obj, type, fields, sizes, type.IsArray ? new StructShapes(session, reader).OfElements(type, ObjectReader.FirstElement(obj, type, obj.AsArray().Length)) : null),
        };
    }

    private static ExceptionDetail Describe(DumpSession session, ClrException exception)
    {
        ClrRuntime runtime = session.Runtime!;
        ClrThread? thread = HeapExceptions.Throwing(runtime).GetValueOrDefault(exception.Address);
        using var sources = new SourceLines(session);
        var values = new FaultingValues(session, runtime, sources);
        return ClrMapping.Exception(exception, session.Dac, e => values.Of(e, thread));
    }

    private static (ObjectRetained? Kept, OutcomeReason? Shortfall) Retention(DumpSession session, ulong address, Func<HeapDominators>? dominators, CancellationToken cancellationToken)
    {
        if (dominators is not null)
        {
            return Of(dominators());
        }

        using HeapDominators measured = HeapDominators.Compute(new HeapGraph(session.Runtime!, cancellationToken, session: session), cancellationToken);
        return Of(measured);

        (ObjectRetained?, OutcomeReason?) Of(HeapDominators tree)
        {
            ObjectRetained kept = tree.Object(address);
            OutcomeReason? shortfall = tree.Graph.Heap.Shortfall;
            return (kept.Live || shortfall is null ? kept : null, shortfall);
        }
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
public sealed record HeapObject(string Address, string Type, long Size, ObjectGeneration? Generation)
{
    /// <summary>
    /// Whether a root reaches the object, in a list of objects; null where it was not measured, as for an object read on
    /// its own.
    /// </summary>
    public bool? Live { get; init; }
}

/// <summary>What an object keeps alive by itself, and what keeps it alive, from the heap's dominator tree.</summary>
/// <param name="Live">Whether a root reaches the object; an object no root reaches retains nothing and has no holder.</param>
/// <param name="Bytes">
/// Bytes the garbage collector would free if nothing referenced the object: its own and those of every object that only
/// it keeps alive.
/// </param>
/// <param name="Objects">Number of those objects, the object itself included.</param>
/// <param name="Dominator">
/// The nearest object that every path from a root to this object passes through: freeing it frees this object. Null
/// when no object does, and then <see cref="Root"/> says what keeps the object alive.
/// </param>
/// <param name="Root">
/// When no object dominates it, the root that alone keeps it alive, named as retained reports name roots, or
/// <c>multiple</c> without a name when several roots reach it and none alone keeps it alive; null otherwise.
/// </param>
public sealed record ObjectRetained(bool Live, long Bytes, long Objects, ObjectRef? Dominator, OwnerRoot? Root);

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
    /// The field's name; a property's backing field is named after the property, and the field that keeps a primary
    /// constructor's parameter after the parameter. A field of a struct held inline is named after the field that holds
    /// the struct, then a dot: <c>_value.key</c>.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// The field's name as its metadata stores it, as SOS's <c>dumpobj</c> prints it, such as
    /// <c>&lt;Balance&gt;k__BackingField</c>, with the names of the struct fields that hold it, in the form of
    /// <see cref="Name"/>; null when it is <see cref="Name"/>.
    /// </summary>
    public required string? StoredName { get; init; }

    /// <summary>
    /// Full name of the type that declares the field, when the object has another field of the same name, declared by
    /// a base type; null otherwise.
    /// </summary>
    public required string? DeclaringType { get; init; }

    /// <summary>
    /// The field's declared type; null when the dump does not describe it, and for a reference of a generic type, which
    /// ClrMD names with the type's arguments or with placeholders depending on what was read before. For a reference,
    /// <see cref="ObjectType"/> names the type of the object it references, which can derive from this one.
    /// </summary>
    public required string? Type { get; init; }

    /// <summary>
    /// The method table of the field's declared type, which SOS's <c>dumpobj</c> prints in <c>MT</c>, or prints as 0 where
    /// the runtime does not find the type from the field without loading it; null when <see cref="Type"/> is null or the
    /// runtime has not loaded the type.
    /// </summary>
    public required string? TypeMethodTable { get; init; }

    /// <summary>
    /// Where the field is, in bytes from where the object starts (its method table pointer), or, for a field of a
    /// struct array element, from where the element starts.
    /// </summary>
    public required int Offset { get; init; }

    /// <summary>
    /// The field's metadata token (a FieldDef, <c>0x04...</c>) in the module of the type that declares it; null when the
    /// runtime does not say.
    /// </summary>
    public required string? Token { get; init; }

    /// <summary>What the field holds.</summary>
    public required ObjectValueKind Kind { get; init; }

    /// <summary>
    /// Why the fields of a struct field are not listed, for a field of kind <c>struct</c>; null for any other field. The
    /// fields of every other struct a field holds are listed in its place, as <c>field.inner</c>.
    /// </summary>
    public required StructNote? StructNote { get; init; }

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

/// <summary>A field of an object that holds a struct inline, as SOS's <c>dumpobj</c> lists it, to read with <c>dumpvc</c>.</summary>
public sealed record InlineStruct
{
    /// <summary>The field's name, as <see cref="ObjectField.Name"/>: the struct's fields are named after it, then a dot.</summary>
    public required string Name { get; init; }

    /// <summary>The field's name as its metadata stores it, as <see cref="ObjectField.StoredName"/>; null when it is <see cref="Name"/>.</summary>
    public required string? StoredName { get; init; }

    /// <summary>The type that declares the field, as <see cref="ObjectField.DeclaringType"/>.</summary>
    public required string? DeclaringType { get; init; }

    /// <summary>
    /// The struct's type; null when the field or its type is generic, which ClrMD names depending on what it read
    /// before, as for <see cref="ObjectField.Type"/>.
    /// </summary>
    public required string? Type { get; init; }

    /// <summary>The method table of <see cref="Type"/>, as <c>dumpvc</c> takes it; null when <see cref="Type"/> is null or the runtime has not loaded it.</summary>
    public required string? TypeMethodTable { get; init; }

    /// <summary>
    /// File name of the module that defines the struct's type, where the tokens of its fields are; null when the
    /// runtime does not say.
    /// </summary>
    public required string? TypeModule { get; init; }

    /// <summary>Where the struct is, in bytes from where the object starts, as <c>dumpobj</c> prints it.</summary>
    public required int Offset { get; init; }

    /// <summary>The field's metadata token, as <see cref="ObjectField.Token"/>.</summary>
    public required string? Token { get; init; }

    /// <summary>Where the struct is: the object's address plus <see cref="Offset"/>, as <c>dumpobj</c> prints it in <c>Value</c>.</summary>
    public required string Address { get; init; }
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
    /// A struct. An array element of this kind has the struct's fields in <see cref="ArrayElement.Fields"/>, unless its
    /// <see cref="ArrayElement.StructNote"/> says why not. A field of this kind is a struct whose fields are not
    /// listed, and its <see cref="ObjectField.StructNote"/> says why; the fields of other structs a field holds are
    /// listed in its place, as <c>field.inner</c>.
    /// </summary>
    Struct,
}

/// <summary>
/// Why the fields of a struct held inline are not listed. New values may be added; treat an unknown one as "not listed".
/// </summary>
[JsonConverter(typeof(KebabCaseEnumConverter<StructNote>))]
public enum StructNote
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>
    /// The struct's type has no instance fields, as the runtime describes it, such as
    /// <c>System.Threading.Tasks.VoidTaskResult</c>: there is nothing to list.
    /// </summary>
    NoFields,

    /// <summary>
    /// The struct is held in structs 3 levels deep, which is as deep as the fields of structs held inline are listed:
    /// <c>a.b.c.d</c>, where <c>a</c>, <c>b</c> and <c>c</c> are structs, lists no fields of <c>d</c>.
    /// </summary>
    TooDeep,

    /// <summary>The dump does not describe the struct's type, so where its fields are and what they hold is not known.</summary>
    TypeNotDescribed,

    /// <summary>The runtime does not say where the elements of the array start, so the struct, an element, was not read.</summary>
    NotLocated,
}

/// <summary>Elements of an array, in storage order, which for an array of several dimensions is row by row.</summary>
/// <param name="ElementType">Full name of the element type; null when the dump does not describe it.</param>
/// <param name="Total">Number of elements: the array's length.</param>
/// <param name="Skip">Number of elements before the first of <see cref="Items"/>; at most <see cref="Total"/>.</param>
/// <param name="Truncated">Whether elements follow the last of <see cref="Items"/>; false when they were withheld.</param>
/// <param name="Items">The elements read; none when they were withheld.</param>
public sealed record ArrayElements(string? ElementType, int Total, int Skip, bool Truncated, IReadOnlyList<ArrayElement> Items)
{
    /// <summary>
    /// The method table of the element type, as dumparray prints it as the element method table: with the address of a
    /// struct element, what dumpvc takes. Null when the dump does not describe the element type.
    /// </summary>
    public string? ElementMethodTable { get; init; }
}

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

    /// <summary>
    /// The address of the object a reference element references, or where a struct element is held in the array, as
    /// dumparray prints them; null for value elements, a null reference, and a struct element the runtime does not locate.
    /// </summary>
    public required string? Address { get; init; }

    /// <summary>The type of the object a reference element references; null when there is none.</summary>
    public required string? ObjectType { get; init; }

    /// <summary>
    /// The fields of a struct element, none for a struct without fields; null for other elements, and when
    /// <see cref="StructNote"/> says why they were not read.
    /// </summary>
    public required IReadOnlyList<ObjectField>? Fields { get; init; }

    /// <summary>
    /// Why <see cref="Fields"/> lists nothing, for a struct element: its type has no fields (<c>no-fields</c>, with
    /// <see cref="Fields"/> empty), the dump does not describe its type, or the runtime does not say where the elements
    /// are; null when the fields are listed, and for other elements.
    /// </summary>
    public required StructNote? StructNote { get; init; }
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

    /// <summary>The first array element read, or the first method of a delegate's invocation list.</summary>
    public int ElementOffset { get; init; }

    /// <summary>Most array elements, or methods of a delegate, read; 0 for all.</summary>
    public int MaxElements { get; init; } = DefaultMaxElements;

    /// <summary>Most characters of a string read, and the only ones read from the dump; 0 for all.</summary>
    public int MaxTextLength { get; init; } = DefaultMaxTextLength;

    /// <summary>
    /// Whether to measure what the object keeps alive and what keeps it alive. This walks the whole heap and computes its
    /// dominator tree, as a retained report does.
    /// </summary>
    public bool Retained { get; init; }

    /// <summary>Where to save the object, and how; null not to save it.</summary>
    public ObjectSave? Save { get; init; }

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
