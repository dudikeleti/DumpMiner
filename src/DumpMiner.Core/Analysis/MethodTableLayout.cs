// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// A type's method table as the runtime stores it, byte by byte: the garbage collector's descriptor of where its objects
/// hold references, in front of the table when they hold any, then the table's fixed part, which every method table of the
/// runtime starts with. An offset counts from the table's address, where an object's method table pointer points, so the
/// descriptor's offsets are negative.
/// </summary>
public sealed record MethodTableLayout
{
    /// <summary>Bytes in a pointer of the dumped process: 8 on 64-bit, 4 on 32-bit.</summary>
    public required int PointerSize { get; init; }

    /// <summary>
    /// Which runtime's definition of the table the bytes are read with: the members and the bits of the flags moved
    /// between versions (methodtable.h of each).
    /// </summary>
    public required MethodTableFormat Format { get; init; }

    /// <summary>
    /// Whether <see cref="Format"/> is the runtime's own; false when the dump does not tell the runtime's version, and the
    /// latest format was taken.
    /// </summary>
    public required bool FormatKnown { get; init; }

    /// <summary>What the flags say the type is: the bits the runtime tests to tell a class from a struct, an array or an interface.</summary>
    public required MethodTableCategory Category { get; init; }

    /// <summary>
    /// The parts in address order, from the first of the garbage collector's descriptor, when the type has one, to the end
    /// of the fixed part. The bytes after it, which hold the virtual method slots and optional members, are not parts.
    /// </summary>
    public required IReadOnlyList<MethodTablePart> Parts { get; init; }

    /// <summary>The bytes of the parts as the dump holds them, from the first part's offset, as two hexadecimal digits each; null when the dump lacks them.</summary>
    public required string? Bytes { get; init; }

    /// <summary>The garbage collector's descriptor of where the type's objects hold references; null when they hold none.</summary>
    public required GcDescriptor? GcDescriptor { get; init; }
}

/// <summary>One part of a method table's bytes.</summary>
public sealed record MethodTablePart
{
    /// <summary>Where it starts, in bytes from the table's address; negative for the garbage collector's descriptor.</summary>
    public required long Offset { get; init; }

    /// <summary>How many bytes it takes.</summary>
    public required int Size { get; init; }

    /// <summary>What the bytes hold.</summary>
    public required MethodTablePartKind Kind { get; init; }

    /// <summary>The member's name in the runtime's source, such as <c>m_dwFlags</c>; for a part of the descriptor, the descriptor's own.</summary>
    public required string Member { get; init; }

    /// <summary>The number the bytes hold, read lowest byte first, in hexadecimal; null when the dump lacks them.</summary>
    public required string? Value { get; init; }

    /// <summary>For a word of flags, or of numbers packed in bits, its bits in runs, from the highest; null for other parts.</summary>
    public IReadOnlyList<MethodTableBits>? Bits { get; init; }

    /// <summary>
    /// For a pointer, the address it leads to: the value with the tag bits the runtime sets cleared, or, for an indirect
    /// parent, the address read from the cell it points to. Null when it leads nowhere, or the value is the address.
    /// </summary>
    public string? Target { get; init; }

    /// <summary>What the pointer leads to: a type's name, a module's file name; null when DumpMiner does not tell.</summary>
    public string? TargetName { get; init; }
}

/// <summary>A run of a word's bits, from its highest bit to its lowest, and the number it holds.</summary>
/// <param name="High">The highest bit, from 0 for the lowest of the word.</param>
/// <param name="Low">The lowest bit.</param>
/// <param name="Meaning">What the bits hold.</param>
/// <param name="Name">The runtime's name of the flag or field, such as <c>enum_flag_HasFinalizer</c>; null for unused bits.</param>
/// <param name="Value">The number the bits hold.</param>
public sealed record MethodTableBits(int High, int Low, MethodTableBit Meaning, string? Name, long Value);

/// <summary>
/// The garbage collector's descriptor of a type, which it stores in front of the method table of a type whose objects hold
/// references: the series of pointer-sized slots it reads, which are those of reference fields, and of reference elements.
/// </summary>
public sealed record GcDescriptor
{
    /// <summary>
    /// Whether the series repeat for each element of an array of structs: the descriptor then says, for one element, how
    /// many references follow each other and how many bytes to skip after them.
    /// </summary>
    public required bool Repeats { get; init; }

    /// <summary>The series, in the order the garbage collector reads them: from the one stored highest.</summary>
    public required IReadOnlyList<GcSeries> Series { get; init; }
}

/// <summary>A run of reference slots that the garbage collector reads.</summary>
/// <param name="Offset">Where the run starts, from the object's address; for repeating series, the offset of the first element's first run.</param>
/// <param name="Size">
/// How many bytes the run covers in an object of the base size; for an array, the elements of a length the garbage
/// collector adds by the object's size: null then. For repeating series, the bytes of references in each element.
/// </param>
/// <param name="Stored">The number the descriptor stores for the run: the run's size less the object's size, which is negative, or, for repeating series, the count of references.</param>
/// <param name="Skip">For repeating series, the bytes after the run to the next run; null otherwise.</param>
public sealed record GcSeries(long Offset, long? Size, long Stored, long? Skip);

/// <summary>What a part of a method table holds. New kinds may be added; treat an unknown kind as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<MethodTablePartKind>))]
public enum MethodTablePartKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The size of a series of the garbage collector's descriptor, less the object's size: negative.</summary>
    GcSeriesSize,

    /// <summary>Where a series starts, in bytes from the object's address.</summary>
    GcSeriesOffset,

    /// <summary>A run of the repeating series of an array of structs: a half-pointer count of references, then a half-pointer number of bytes to skip.</summary>
    GcRepeatingRun,

    /// <summary>The number of series of the descriptor, right in front of the table; negative when they repeat for each element.</summary>
    GcSeriesCount,

    /// <summary>The flags; their low 16 bits are the component size when the type has one.</summary>
    Flags,

    /// <summary>The size of a new object of the type, header slot included, before any element.</summary>
    BaseSize,

    /// <summary>More flags, which say among others which optional members the table has.</summary>
    Flags2,

    /// <summary>The row of the type's definition in its module's metadata: its token's low bits.</summary>
    Token,

    /// <summary>Before .NET 9, the 16 bits of <see cref="Flags2"/> and of <see cref="Token"/> are apart; from .NET 9, one word holds both: the flags in its low 8 bits, the row above.</summary>
    Flags2AndToken,

    /// <summary>The number of virtual methods, its base types' included: the slots of its virtual method table.</summary>
    VirtualCount,

    /// <summary>The number of interfaces in its interface map.</summary>
    InterfaceCount,

    /// <summary>The method table of its base type.</summary>
    Parent,

    /// <summary>The module that loaded the type.</summary>
    Module,

    /// <summary>Before .NET 9: the data the runtime changes after it loads the type, such as its load state and its RuntimeType object.</summary>
    WriteableData,

    /// <summary>From .NET 9: the data the runtime changes after it loads the type, such as whether its class constructor ran.</summary>
    AuxiliaryData,

    /// <summary>The type's EEClass, its data the runtime rarely reads, or, with the lowest bit set, the canonical method table that holds it.</summary>
    ClassOrCanonical,

    /// <summary>For an array, the type handle of its elements.</summary>
    ElementType,

    /// <summary>For a generic instantiation, the pointer to its dictionaries, which hold its type arguments.</summary>
    PerInstanceInfo,

    /// <summary>The pointer to the interface map.</summary>
    InterfaceMap,

    /// <summary>Before .NET 9, a slot that holds the first optional member that has none of its own: the dispatch map, the non-virtual slots or a module.</summary>
    OptionalMember,

    /// <summary>A slot the type does not use.</summary>
    Unused,

    /// <summary>From .NET 10, for Nullable&lt;T&gt;: in the interface map's place, the size and the offset of its value field.</summary>
    NullableValue,
}

/// <summary>What a run of a method table's flag bits holds. New meanings may be added; treat an unknown one as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<MethodTableBit>))]
public enum MethodTableBit
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>Bits the runtime does not use.</summary>
    Unused,

    /// <summary>The size of each element of an array, or of each character of a string: the low 16 bits when <see cref="HasComponentSize"/> is set.</summary>
    ComponentSize,

    /// <summary>Set for arrays and strings: their size varies, base size plus length times component size.</summary>
    HasComponentSize,

    /// <summary>Whether a com object.</summary>
    ComObject,

    /// <summary>Whether a generic definition, or a type that uses one of its type parameters: it has no instances.</summary>
    ContainsGenericVariables,

    /// <summary>Whether its assembly can be unloaded.</summary>
    Collectible,

    /// <summary>Whether a finalizer that must run, as for a CriticalFinalizerObject.</summary>
    CriticalFinalizer,

    /// <summary>Whether the runtime gives it optional data for COM interop (before .NET 5, on Windows).</summary>
    ComInteropData,

    /// <summary>Whether a type that a COM type can be equivalent to.</summary>
    TypeEquivalence,

    /// <summary>Whether its objects hold references the garbage collector follows: the descriptor in front of the table says where.</summary>
    ContainsPointers,

    /// <summary>Before .NET 7, whether the parent pointer points to a cell that holds the parent's address.</summary>
    IndirectParent,

    /// <summary>Whether it implements ICastable (before .NET 10).</summary>
    Castable,

    /// <summary>Whether it implements IDynamicInterfaceCastable.</summary>
    DynamicInterfaceCastable,

    /// <summary>Whether a type that the GC tracks for a tracked reference with a finalizer (COM interop with Objective-C).</summary>
    TrackedReferenceWithFinalizer,

    /// <summary>For a type that is not an interface, whether P/Invoke can marshal it; for an interface, whether it has COM GUID data (before .NET 5).</summary>
    MarshalableOrGuidInfo,

    /// <summary>Whether objects of the type need 8-byte alignment (32-bit ARM).</summary>
    RequiresAlign8,

    /// <summary>Whether its objects must be finalized.</summary>
    Finalizer,

    /// <summary>The category: class, struct, its kinds, array or interface, as <see cref="MethodTableCategory"/> names it.</summary>
    Category,

    /// <summary>For a generic type, whether it is the definition, an instantiation over its exact type arguments or one shared by reference types.</summary>
    Generics,

    /// <summary>How the runtime stores its statics (before .NET 9).</summary>
    Statics,

    /// <summary>Whether the type is outside the module NGen preferred for it (before .NET 9).</summary>
    NotInPreferredModule,

    /// <summary>Whether it has a thread-static field the runtime keeps per context (.NET Framework).</summary>
    ContextStatic,

    /// <summary>Whether it has optional data for remoting serialization (before .NET Core 3.0).</summary>
    RemotingData,

    /// <summary>Whether a generic instantiation with a covariant or contravariant type parameter.</summary>
    Variance,

    /// <summary>Whether it has a constructor without parameters.</summary>
    DefaultConstructor,

    /// <summary>Whether it or a base type lacks beforefieldinit, so that their class constructors run exactly when the type is first used, not at a time the runtime picks.</summary>
    PreciseClassConstructor,

    /// <summary>On ARM, whether a struct of up to four floating-point fields of one type, passed in floating-point registers.</summary>
    HomogeneousFloatAggregate,

    /// <summary>On x64 Linux and macOS, whether a struct passed in registers.</summary>
    RegisterPassedStruct,

    /// <summary>Whether a ref struct, which can live only on the stack.</summary>
    ByRefLike,

    /// <summary>Whether a static field of a struct type, which the runtime keeps in a box.</summary>
    BoxedStatics,

    /// <summary>Whether a thread-static field of a struct type, which the runtime keeps in a box.</summary>
    BoxedThreadStatics,

    /// <summary>Whether it has dictionaries of generic arguments.</summary>
    PerInstanceInfo,

    /// <summary>Whether it has an interface map (before .NET 9).</summary>
    InterfaceMap,

    /// <summary>Whether it has a dispatch map, which says which method implements each interface method.</summary>
    DispatchMap,

    /// <summary>Whether it has slots for methods that are not virtual (before .NET 9).</summary>
    NonVirtualSlots,

    /// <summary>Whether another module than the loader module defines it (before .NET 9).</summary>
    ModuleOverride,

    /// <summary>Whether NGen precompiled the table into an image (before .NET 7).</summary>
    Zapped,

    /// <summary>Whether a precompiled table needs no restore (before .NET 7).</summary>
    PreRestored,

    /// <summary>Whether its module depends on other modules for it.</summary>
    ModuleDependencies,

    /// <summary>Whether it has no security properties (.NET Framework, .NET Core 1.x and 2.0).</summary>
    NoSecurityProperties,

    /// <summary>Whether it dispatches interface calls through wide tokens (before .NET 7).</summary>
    DispatchTokenFat,

    /// <summary>Whether it has a class constructor, a static constructor.</summary>
    ClassConstructor,

    /// <summary>Whether it has a COM callable wrapper template (before .NET 5).</summary>
    CcwTemplate,

    /// <summary>Whether it has one slot for methods that are not virtual (before .NET 9).</summary>
    SingleNonVirtualSlot,

    /// <summary>Whether its methods' signatures have type-equivalent or forwarded structs (before .NET 8).</summary>
    EquivalentOrForwardedStructs,

    /// <summary>Whether a type the JIT compiler knows, such as a vector type.</summary>
    IntrinsicType,

    /// <summary>Whether an interface with static virtual methods.</summary>
    VirtualStaticMethods,

    /// <summary>Whether it has static fields (from .NET 9): a DynamicStaticsInfo, which leads to them, sits just before its auxiliary data.</summary>
    DynamicStatics,

    /// <summary>From .NET 9: the row of the type's definition in its module's metadata.</summary>
    Token,

    /// <summary>From .NET 10, for Nullable&lt;T&gt;: the size of its value field.</summary>
    NullableValueSize,

    /// <summary>From .NET 10, for Nullable&lt;T&gt;: the offset of its value field in the struct, after its hasValue field.</summary>
    NullableValueOffset,
}

/// <summary>Which runtime's definition of the method table the bytes are read with. New formats may be added; treat an unknown one as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<MethodTableFormat>))]
public enum MethodTableFormat
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>.NET Framework 4: as .NET Core 1.0, which took it from .NET Framework 4.6, with remoting and COM interop.</summary>
    Framework,

    /// <summary>.NET Core 1.0 and 1.1.</summary>
    Core1,

    /// <summary>.NET Core 2.0.</summary>
    Core20,

    /// <summary>.NET Core 2.1 and 2.2.</summary>
    Core21,

    /// <summary>.NET Core 3.0 and 3.1.</summary>
    Core3,

    /// <summary>.NET 5.</summary>
    Net5,

    /// <summary>.NET 6.</summary>
    Net6,

    /// <summary>.NET 7.</summary>
    Net7,

    /// <summary>.NET 8.</summary>
    Net8,

    /// <summary>.NET 9: the flags and the token in one word, no optional slots, the statics found from other data.</summary>
    Net9,

    /// <summary>.NET 10.</summary>
    Net10,

    /// <summary>.NET 11 and later: as .NET 10, with the category of enums renamed <c>enum_flag_Category_Primitive</c>.</summary>
    Net11,
}

/// <summary>What the category bits of a method table's flags (bits 19-16) say the type is. New categories may be added; treat an unknown one as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<MethodTableCategory>))]
public enum MethodTableCategory
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>0000: a class, a delegate or a string.</summary>
    Class,

    /// <summary>0010: a class that derives from MarshalByRefObject (.NET Framework).</summary>
    MarshalByRef,

    /// <summary>0011: a class that derives from ContextBoundObject (.NET Framework).</summary>
    Contextful,

    /// <summary>0100: a struct.</summary>
    ValueType,

    /// <summary>0101: Nullable&lt;T&gt;, a struct the runtime boxes as its value or as null.</summary>
    Nullable,

    /// <summary>0110: an enum; .NET 11 names it enum_flag_Category_Primitive.</summary>
    PrimitiveValueType,

    /// <summary>0111: a primitive: bool, char, an integer of 1 to 8 bytes, float, double, nint or nuint.</summary>
    TruePrimitive,

    /// <summary>1000: an array with several dimensions, or one with a lower bound other than 0.</summary>
    Array,

    /// <summary>1010: an array of one dimension from 0, as T[].</summary>
    SingleDimensionArray,

    /// <summary>1100: an interface.</summary>
    Interface,

    /// <summary>1110: the transparent proxy of remoting (.NET Framework).</summary>
    TransparentProxy,

    /// <summary>1111: the async pin of overlapped I/O (.NET Framework, .NET Core before 3.0).</summary>
    AsyncPin,

    /// <summary>A value of the category bits the runtime does not use.</summary>
    Other,
}

/// <summary>Reads a method table's bytes and lays them out in parts.</summary>
internal static class MethodTableLayouts
{
    private const uint HasComponentSize = 0x80000000;

    // The same bit in every version: enum_flag_ContainsPointers, enum_flag_ContainsGCPointers from .NET 9.
    private const uint ContainsPointers = 0x01000000;

    /// <summary>
    /// The layout of the method table of <paramref name="type"/>; <paramref name="productVersion"/> is the runtime's product
    /// version where the dump tells it. Null when the dump lacks the table's fixed part.
    /// </summary>
    public static MethodTableLayout? Read(ClrRuntime runtime, ClrType type, string? productVersion) =>
        Read(new ClrSource(runtime), type.MethodTable, FormatOf(runtime.ClrInfo.Flavor == ClrFlavor.Desktop, productVersion, runtime.ClrInfo.Version), type.ComponentType?.DisplayName);

    /// <summary>
    /// The layout of the method table at <paramref name="methodTable"/>, read from <paramref name="source"/> as the runtime
    /// of <paramref name="format"/> defines it; <paramref name="elementType"/> names an array's element type where the
    /// caller knows it. Null when the source lacks the table's fixed part.
    /// </summary>
    internal static MethodTableLayout? Read(MethodTableSource source, ulong methodTable, (MethodTableFormat Format, bool Known) format, string? elementType)
    {
        int pointer = source.PointerSize;
        int fixedSize = 16 + (6 * pointer);
        byte[] head = new byte[fixedSize];
        if (!source.Read(methodTable, head))
        {
            return null;
        }

        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(head);
        MethodTableCategory category = CategoryOf(flags, format.Format);
        // The descriptor is in front of the table only when its objects hold references (gcdesc.h).
        (GcDescriptor? descriptor, List<MethodTablePart> gcParts, byte[] gcBytes) = (flags & ContainsPointers) != 0
            ? ReadDescriptor(source, methodTable, BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4)), (flags & HasComponentSize) != 0)
            : (null, [], []);

        List<MethodTablePart> parts = [.. gcParts, .. FixedParts(source, methodTable, head, format.Format, category, elementType)];
        return new MethodTableLayout
        {
            PointerSize = pointer,
            Format = format.Format,
            FormatKnown = format.Known,
            Category = category,
            Parts = parts,
            Bytes = Convert.ToHexStringLower([.. gcBytes, .. head]),
            GcDescriptor = descriptor,
        };
    }

    /// <summary>
    /// The format of a runtime's method tables, by its product version where the dump tells it, else its file version,
    /// which ClrMD reads as 0.0 on Linux and macOS: .NET Core 1 to 3.1 have file versions 4.x (3.x from 4.700), .NET 5 and
    /// later the product's major version. A runtime of unknown version is taken to be the latest.
    /// </summary>
    internal static (MethodTableFormat Format, bool Known) FormatOf(bool framework, string? productVersion, Version? fileVersion)
    {
        if (framework)
        {
            return (MethodTableFormat.Framework, true);
        }

        if (Version.TryParse(productVersion?.Split('-', 2)[0], out Version? product))
        {
            return (OfProduct(product.Major, product.Minor), true);
        }

        return fileVersion switch
        {
            { Major: >= 5 } file => (OfProduct(file.Major, file.Minor), true),
            { Major: 4, Minor: >= 700 } => (MethodTableFormat.Core3, true),
            { Major: 4 } => (MethodTableFormat.Core21, false),
            _ => (MethodTableFormat.Net11, false),
        };

        static MethodTableFormat OfProduct(int major, int minor) => (major, minor) switch
        {
            (1, _) => MethodTableFormat.Core1,
            (2, 0) => MethodTableFormat.Core20,
            (2, _) => MethodTableFormat.Core21,
            (3, _) => MethodTableFormat.Core3,
            (5, _) => MethodTableFormat.Net5,
            (6, _) => MethodTableFormat.Net6,
            (7, _) => MethodTableFormat.Net7,
            (8, _) => MethodTableFormat.Net8,
            (9, _) => MethodTableFormat.Net9,
            (10, _) => MethodTableFormat.Net10,
            _ => MethodTableFormat.Net11,
        };
    }

    /// <summary>What the category bits of <paramref name="flags"/> say, as the runtime of <paramref name="format"/> defines them.</summary>
    internal static MethodTableCategory CategoryOf(uint flags, MethodTableFormat format) => ((flags >> 16) & 0xF) switch
    {
        0x0 => MethodTableCategory.Class,
        0x2 when format == MethodTableFormat.Framework => MethodTableCategory.MarshalByRef,
        0x3 when format == MethodTableFormat.Framework => MethodTableCategory.Contextful,
        0x4 => MethodTableCategory.ValueType,
        0x5 => MethodTableCategory.Nullable,
        0x6 => MethodTableCategory.PrimitiveValueType,
        0x7 => MethodTableCategory.TruePrimitive,
        0x8 => MethodTableCategory.Array,
        0xA => MethodTableCategory.SingleDimensionArray,
        0xC => MethodTableCategory.Interface,
        0xE when format == MethodTableFormat.Framework => MethodTableCategory.TransparentProxy,
        0xF when format <= MethodTableFormat.Core21 => MethodTableCategory.AsyncPin,
        _ => MethodTableCategory.Other,
    };

    private static bool IsArray(MethodTableCategory category) => category is MethodTableCategory.Array or MethodTableCategory.SingleDimensionArray;

    /// <summary>The members of the fixed part, in order.</summary>
    private static IEnumerable<MethodTablePart> FixedParts(MethodTableSource source, ulong methodTable, byte[] head, MethodTableFormat format, MethodTableCategory category, string? elementType)
    {
        int pointer = source.PointerSize;
        Platform platform = source.Platform;
        bool net9 = format >= MethodTableFormat.Net9;
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(head);
        yield return new MethodTablePart
        {
            Offset = 0,
            Size = 4,
            Kind = MethodTablePartKind.Flags,
            Member = "m_dwFlags",
            Value = Word(flags, 8),
            Bits = FlagBits(flags, format, category, platform),
        };
        yield return Number(4, 4, MethodTablePartKind.BaseSize, "m_BaseSize", BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4)));
        if (net9)
        {
            uint flags2 = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(8));
            yield return new MethodTablePart
            {
                Offset = 8,
                Size = 4,
                Kind = MethodTablePartKind.Flags2AndToken,
                Member = "m_dwFlags2",
                Value = Word(flags2, 8),
                Bits = Flags2Bits(flags2, format, platform),
            };
        }
        else
        {
            ushort flags2 = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(8));
            yield return new MethodTablePart
            {
                Offset = 8,
                Size = 2,
                Kind = MethodTablePartKind.Flags2,
                Member = "m_wFlags2",
                Value = Word(flags2, 4),
                Bits = Flags2Bits(flags2, format, platform),
            };
            yield return Number(10, 2, MethodTablePartKind.Token, "m_wToken", BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(10)));
        }

        yield return Number(12, 2, MethodTablePartKind.VirtualCount, "m_wNumVirtuals", BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(12)));
        yield return Number(14, 2, MethodTablePartKind.InterfaceCount, "m_wNumInterfaces", BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(14)));

        ulong Pointer(int index) => pointer == 8 ? BinaryPrimitives.ReadUInt64LittleEndian(head.AsSpan(16 + (index * 8))) : BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(16 + (index * 4)));
        long At(int index) => 16 + (index * pointer);

        // The parent: before .NET 7, with the indirect-parent flag, a pointer that leads to a cell holding it, offset by the
        // parent's own offset in a method table, so that code that walks parents reads the cell as if it were a table.
        ulong parent = Pointer(0);
        bool indirect = format <= MethodTableFormat.Net6 && (flags & 0x00800000) != 0;
        ulong parentTable = indirect && source.ReadPointer(parent + (ulong)At(0), out ulong cell) ? cell : parent;
        yield return PointerPart(At(0), pointer, MethodTablePartKind.Parent, "m_pParentMethodTable", parent, parentTable != parent ? parentTable : null,
            parentTable == 0 ? null : source.TypeName(parentTable));

        // .NET Core 2.1 and 2.2 store the module as its distance from the slot (a RelativePointer, built with NGen support).
        ulong stored = Pointer(1);
        ulong module = format == MethodTableFormat.Core21 && stored != 0 ? (methodTable + (ulong)At(1) + stored) & (pointer == 8 ? ulong.MaxValue : uint.MaxValue) : stored;
        yield return PointerPart(At(1), pointer, MethodTablePartKind.Module, net9 ? "m_pModule" : "m_pLoaderModule", stored, module != stored ? module : null,
            source.ModuleName(module));

        yield return PointerPart(At(2), pointer, net9 ? MethodTablePartKind.AuxiliaryData : MethodTablePartKind.WriteableData, net9 ? "m_pAuxiliaryData" : "m_pWriteableData", Pointer(2), null, null);

        // The EEClass, or with the tag bits the canonical method table: before .NET 7 tag 2, or 3 for a cell that holds it;
        // from .NET 7 tag 1.
        ulong union = Pointer(3);
        ulong mask = format >= MethodTableFormat.Net7 ? 1UL : 3UL;
        bool canonical = (union & mask) != 0;
        ulong untagged = union & ~mask;
        if (format <= MethodTableFormat.Net6 && (union & 3) == 3)
        {
            untagged = source.ReadPointer(untagged, out ulong held) ? held : 0;
        }

        yield return PointerPart(At(3), pointer, MethodTablePartKind.ClassOrCanonical, canonical ? "m_pCanonMT" : "m_pEEClass", union, canonical ? untagged : null,
            canonical && untagged != 0 ? source.TypeName(untagged) : null);

        ushort flags2Word = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(8));
        foreach (MethodTablePart part in Slots(source, elementType, format, category, flags2Word, Pointer(4), Pointer(5), At(4), At(5), pointer))
        {
            yield return part;
        }
    }

    // The two last pointers of the fixed part. Before .NET 9, each is a multipurpose slot: the first holds an array's
    // element type or a generic instantiation's dictionaries, the second the interface map; a slot those leave free holds
    // the first optional member that needs one, in the order of the flags (methodtable.cpp MultipurposeSlotOffset).
    private static IEnumerable<MethodTablePart> Slots(MethodTableSource source, string? elementType, MethodTableFormat format, MethodTableCategory category, ushort flags2, ulong first, ulong second, long firstOffset, long secondOffset, int pointer)
    {
        bool net9 = format >= MethodTableFormat.Net9;
        if (IsArray(category))
        {
            // A type handle with bit 1 set is a type descriptor, as for an array of pointers, not a method table.
            string? element = elementType ?? ((first & 2) == 0 && first != 0 ? source.TypeName(first) : null);
            yield return PointerPart(firstOffset, pointer, MethodTablePartKind.ElementType, "m_ElementTypeHnd", first, null, element);
        }
        else if ((flags2 & 0x1) != 0)
        {
            yield return PointerPart(firstOffset, pointer, MethodTablePartKind.PerInstanceInfo, "m_pPerInstInfo", first, null, null);
        }
        else if (!net9 && OptionalIn(flags2, 0) is { } member)
        {
            yield return PointerPart(firstOffset, pointer, MethodTablePartKind.OptionalMember, member, first, null, null);
        }
        else
        {
            yield return PointerPart(firstOffset, pointer, MethodTablePartKind.Unused, net9 ? "m_pPerInstInfo" : "m_pMultipurposeSlot1", first, null, null);
        }

        if (category == MethodTableCategory.Nullable && format >= MethodTableFormat.Net10)
        {
            yield return NullableValue(secondOffset, pointer, second);
        }
        else if (net9 || (flags2 & 0x2) != 0)
        {
            yield return PointerPart(secondOffset, pointer, MethodTablePartKind.InterfaceMap, "m_pInterfaceMap", second, null, null);
        }
        else if (OptionalIn(flags2, 1) is { } member)
        {
            yield return PointerPart(secondOffset, pointer, MethodTablePartKind.OptionalMember, member, second, null, null);
        }
        else
        {
            yield return PointerPart(secondOffset, pointer, MethodTablePartKind.Unused, "m_pMultipurposeSlot2", second, null, null);
        }
    }

    // From .NET 10, Nullable<T>, which has no interfaces, keeps in the interface map's place where its value field is, for
    // the unboxing helpers: the field's size in the high bits, its offset in the struct in the low 32 bits (8 on 32-bit).
    private static MethodTablePart NullableValue(long offset, int pointer, ulong value)
    {
        int split = pointer == 8 ? 32 : 8;
        int top = (pointer * 8) - 1;
        return new MethodTablePart
        {
            Offset = offset,
            Size = pointer,
            Kind = MethodTablePartKind.NullableValue,
            Member = "m_encodedNullableUnboxData",
            Value = Hex.Address(value),
            Bits =
            [
                new MethodTableBits(top, split, MethodTableBit.NullableValueSize, "size of the value field", (long)(value >> split)),
                new MethodTableBits(split - 1, 0, MethodTableBit.NullableValueOffset, "offset of the value field", (long)(value & ((1UL << split) - 1))),
            ],
        };
    }

    // The optional member a multipurpose slot holds, before .NET 9: each of the dispatch map, the non-virtual slots and
    // the module override takes the slot whose index is the count of the flags below its own, except that the first slot
    // is taken instead of the second when only the interface map is below.
    private static string? OptionalIn(ushort flags2, int slot)
    {
        (int Bit, string Member)[] optional = [(0x04, "m_pDispatchMap"), (0x08, "m_pNonVirtualSlots"), (0x10, "m_pModuleOverride")];
        foreach ((int bit, string member) in optional)
        {
            if ((flags2 & bit) == 0)
            {
                continue;
            }

            int below = flags2 & (bit - 1);
            int raw = BitOperations.PopCount((uint)below);
            int index = (below & 3) == 2 && raw == 1 ? 0 : raw;
            if (index == slot)
            {
                return member;
            }
        }

        return null;
    }

    private static MethodTablePart Number(long offset, int size, MethodTablePartKind kind, string member, uint value) =>
        new() { Offset = offset, Size = size, Kind = kind, Member = member, Value = Word(value, size * 2) };

    private static MethodTablePart PointerPart(long offset, int size, MethodTablePartKind kind, string member, ulong value, ulong? target, string? name) => new()
    {
        Offset = offset,
        Size = size,
        Kind = kind,
        Member = member,
        Value = Hex.Address(value),
        Target = target is { } address ? Hex.Address(address) : null,
        TargetName = name,
    };

    private static string Word(ulong value, int digits) => "0x" + value.ToString("x" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    /// <summary>
    /// The garbage collector's descriptor in front of a method table (gcdesc.h): the number of series in the pointer-sized
    /// slot right in front of it, then the series below it, the highest first, each a pointer-sized size and offset; a
    /// negative number means one series that repeats for each element of an array of structs: the offset of the first
    /// element's first run, and below it, in the place of the size, the runs, each a half-pointer count of references and
    /// a half-pointer number of bytes to skip. Empty when the dump lacks the bytes or they make no descriptor.
    /// </summary>
    private static (GcDescriptor? Descriptor, List<MethodTablePart> Parts, byte[] Bytes) ReadDescriptor(MethodTableSource source, ulong methodTable, uint baseSize, bool elements)
    {
        const int MaxSeries = 4096;
        int pointer = source.PointerSize;
        if (!source.ReadPointer(methodTable - (ulong)pointer, out ulong raw))
        {
            return (null, [], []);
        }

        long count = pointer == 8 ? (long)raw : (int)(uint)raw;
        if (count is 0 or > MaxSeries or < -MaxSeries)
        {
            return (null, [], []);
        }

        bool repeats = count < 0;
        long runs = Math.Abs(count);
        long size = repeats ? (3 * pointer) + ((runs - 1) * pointer) : pointer + (runs * 2 * pointer);
        byte[] bytes = new byte[size];
        if (!source.Read(methodTable - (ulong)size, bytes))
        {
            return (null, [], []);
        }

        // Offsets in the bytes read; the count is in the last pointer, at -pointer from the table.
        long Signed(long at) => pointer == 8 ? BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan((int)at)) : BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan((int)at));
        MethodTablePart Slot(long at, MethodTablePartKind kind, string member) => new()
        {
            Offset = at - size,
            Size = pointer,
            Kind = kind,
            Member = member,
            Value = Word((ulong)Signed(at) & (pointer == 8 ? ulong.MaxValue : uint.MaxValue), pointer * 2),
        };

        long countAt = size - pointer;
        List<GcSeries> series = [];
        List<MethodTablePart> parts = [];
        if (!repeats)
        {
            // Series i, from the highest: its size at count - 2(i+1) pointers, its offset a pointer above.
            for (long i = runs - 1; i >= 0; i--)
            {
                long at = countAt - ((i + 1) * 2 * pointer);
                string name = string.Create(CultureInfo.InvariantCulture, $"series[{i}]");
                parts.Add(Slot(at, MethodTablePartKind.GcSeriesSize, name + ".seriessize"));
                parts.Add(Slot(at + pointer, MethodTablePartKind.GcSeriesOffset, name + ".startoffset"));
            }

            for (long i = 0; i < runs; i++)
            {
                long at = countAt - ((i + 1) * 2 * pointer);
                long stored = Signed(at);
                series.Add(new GcSeries(Signed(at + pointer), elements ? null : stored + baseSize, stored, null));
            }
        }
        else
        {
            // The offset right below the count; the runs below it, val_serie[0] highest.
            long offsetAt = countAt - pointer;
            int half = pointer / 2;
            long offset = Signed(offsetAt);
            for (long i = runs - 1; i >= 0; i--)
            {
                parts.Add(Slot(offsetAt - pointer - (i * pointer), MethodTablePartKind.GcRepeatingRun, string.Create(CultureInfo.InvariantCulture, $"val_serie[{-i}]")));
            }

            parts.Add(Slot(offsetAt, MethodTablePartKind.GcSeriesOffset, "series[0].startoffset"));
            for (long i = 0; i < runs; i++)
            {
                int at = (int)(offsetAt - pointer - (i * pointer));
                long references = half == 4 ? BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at)) : BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(at));
                long skip = half == 4 ? BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at + half)) : BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(at + half));
                series.Add(new GcSeries(offset, references * pointer, references, skip));
                offset += (references * pointer) + skip;
            }
        }

        parts.Add(Slot(countAt, MethodTablePartKind.GcSeriesCount, "NumSeries"));
        return (new GcDescriptor { Repeats = repeats, Series = series }, parts, bytes);
    }

    /// <summary>What the decoder reads: the dumped process's memory, and the names of what pointers lead to.</summary>
    internal abstract class MethodTableSource
    {
        public abstract int PointerSize { get; }

        public abstract Platform Platform { get; }

        /// <summary>Reads all of <paramref name="buffer"/> from <paramref name="address"/>; false when any byte is missing.</summary>
        public abstract bool Read(ulong address, Span<byte> buffer);

        /// <summary>The name of the type whose method table is at <paramref name="methodTable"/>; null when none is known.</summary>
        public abstract string? TypeName(ulong methodTable);

        /// <summary>The file name of the module at <paramref name="module"/>; null when none is known.</summary>
        public abstract string? ModuleName(ulong module);

        public bool ReadPointer(ulong address, out ulong value)
        {
            Span<byte> bytes = stackalloc byte[PointerSize];
            bool read = Read(address, bytes);
            value = !read ? 0 : PointerSize == 8 ? BinaryPrimitives.ReadUInt64LittleEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes);
            return read;
        }
    }

    private sealed class ClrSource(ClrRuntime runtime) : MethodTableSource
    {
        private readonly IDataReader _memory = runtime.DataTarget.DataReader;

        public override int PointerSize => _memory.PointerSize;

        public override Platform Platform => new(_memory.Architecture, _memory.TargetPlatform);

        public override bool Read(ulong address, Span<byte> buffer) => _memory.Read(address, buffer) == buffer.Length;

        public override string? TypeName(ulong methodTable) => runtime.GetTypeByMethodTable(methodTable)?.DisplayName;

        public override string? ModuleName(ulong module) =>
            runtime.EnumerateModules().FirstOrDefault(m => m.Address == module) is { Name: { Length: > 0 } name } ? Path.GetFileName(name.Replace('\\', '/')) : null;
    }

    internal readonly record struct Platform(Architecture Architecture, OSPlatform OS)
    {
        public bool Arm => Architecture is Architecture.Arm or Architecture.Arm64;

        public bool UnixX64 => Architecture == Architecture.X64 && OS != OSPlatform.Windows;
    }

    private readonly record struct Bit(int High, int Low, MethodTableBit Meaning, string Name);

    /// <summary>The runs of the bits of <c>m_dwFlags</c>, from the highest, as the runtime of <paramref name="format"/> defines them.</summary>
    internal static List<MethodTableBits> FlagBits(uint flags, MethodTableFormat format, MethodTableCategory category, Platform platform)
    {
        List<Bit> defined = [.. HighBits(format, category, platform)];
        if ((flags & HasComponentSize) != 0)
        {
            defined.Add(new Bit(15, 0, MethodTableBit.ComponentSize, "RawGetComponentSize()"));
        }
        else
        {
            defined.AddRange(LowBits(format, platform));
        }

        return Runs(flags, 31, defined);
    }

    /// <summary>The runs of the bits of <c>m_wFlags2</c>, or of <c>m_dwFlags2</c> from .NET 9.</summary>
    internal static List<MethodTableBits> Flags2Bits(uint flags2, MethodTableFormat format, Platform platform)
    {
        if (format >= MethodTableFormat.Net9)
        {
            List<Bit> bits =
            [
                new(31, 8, MethodTableBit.Token, "enum_flag_TokenMask"),
                new(7, 7, MethodTableBit.VirtualStaticMethods, "enum_flag_HasVirtualStaticMethods"),
                new(6, 6, MethodTableBit.ClassConstructor, "enum_flag_HasCctor"),
                new(5, 5, MethodTableBit.IntrinsicType, "enum_flag_IsIntrinsicType"),
                new(2, 2, MethodTableBit.DispatchMap, "enum_flag_HasDispatchMapSlot"),
                new(1, 1, MethodTableBit.DynamicStatics, "enum_flag_DynamicStatics"),
                new(0, 0, MethodTableBit.PerInstanceInfo, "enum_flag_HasPerInstInfo"),
            ];
            if (format == MethodTableFormat.Net9)
            {
                bits.Add(new(4, 4, MethodTableBit.ModuleDependencies, "enum_flag_HasModuleDependencies"));
            }

            return Runs(flags2, 31, bits);
        }

        List<Bit> old =
        [
            new(0, 0, MethodTableBit.PerInstanceInfo, "enum_flag_HasPerInstInfo"),
            new(1, 1, MethodTableBit.InterfaceMap, "enum_flag_HasInterfaceMap"),
            new(2, 2, MethodTableBit.DispatchMap, "enum_flag_HasDispatchMapSlot"),
            new(3, 3, MethodTableBit.NonVirtualSlots, "enum_flag_HasNonVirtualSlots"),
            new(4, 4, MethodTableBit.ModuleOverride, "enum_flag_HasModuleOverride"),
            new(7, 7, MethodTableBit.ModuleDependencies, "enum_flag_HasModuleDependencies"),
            new(10, 10, MethodTableBit.ClassConstructor, "enum_flag_HasCctor"),
            new(13, 13, MethodTableBit.BoxedStatics, "enum_flag_HasBoxedRegularStatics"),
            new(14, 14, MethodTableBit.SingleNonVirtualSlot, "enum_flag_HasSingleNonVirtualSlot"),
        ];
        if (format <= MethodTableFormat.Net6)
        {
            old.Add(new(5, 5, MethodTableBit.Zapped, "enum_flag_IsZapped"));
            old.Add(new(6, 6, MethodTableBit.PreRestored, "enum_flag_IsPreRestored"));
            old.Add(new(9, 9, MethodTableBit.DispatchTokenFat, "enum_flag_RequiresDispatchTokenFat"));
        }

        old.Add(format <= MethodTableFormat.Core20
            ? new(8, 8, MethodTableBit.NoSecurityProperties, "enum_flag_NoSecurityProperties")
            : new(8, 8, MethodTableBit.IntrinsicType, "enum_flag_IsIntrinsicType"));
        if (format <= MethodTableFormat.Core3)
        {
            old.Add(new(11, 11, MethodTableBit.CcwTemplate, "enum_flag_HasCCWTemplate"));
        }
        else if (format >= MethodTableFormat.Net6)
        {
            old.Add(new(11, 11, MethodTableBit.VirtualStaticMethods, "enum_flag_HasVirtualStaticMethods"));
        }

        if (platform.Architecture == Architecture.Arm)
        {
            old.Add(new(12, 12, MethodTableBit.RequiresAlign8, "enum_flag_RequiresAlign8"));
        }

        if (format <= MethodTableFormat.Net7)
        {
            old.Add(new(15, 15, MethodTableBit.EquivalentOrForwardedStructs, "enum_flag_DependsOnEquivalentOrForwardedStructs"));
        }

        return Runs(flags2, 15, old);
    }

    // m_dwFlags bits 31-16, as WFLAGS_HIGH_ENUM defines them.
    private static IEnumerable<Bit> HighBits(MethodTableFormat format, MethodTableCategory category, Platform platform)
    {
        yield return new(31, 31, MethodTableBit.HasComponentSize, "enum_flag_HasComponentSize");
        yield return new(30, 30, MethodTableBit.ComObject, "enum_flag_ComObject");
        yield return new(29, 29, MethodTableBit.ContainsGenericVariables, "enum_flag_ContainsGenericVariables");
        yield return new(25, 25, MethodTableBit.TypeEquivalence, "enum_flag_HasTypeEquivalence");
        yield return new(20, 20, MethodTableBit.Finalizer, "enum_flag_HasFinalizer");
        yield return new(19, 16, MethodTableBit.Category, CategoryName(category, format));
        bool windows = platform.OS == OSPlatform.Windows;
        if (format >= MethodTableFormat.Net9)
        {
            yield return new(28, 28, MethodTableBit.DynamicInterfaceCastable, "enum_flag_IDynamicInterfaceCastable");
            yield return new(26, 26, MethodTableBit.TrackedReferenceWithFinalizer, "enum_flag_IsTrackedReferenceWithFinalizer");
            yield return new(24, 24, MethodTableBit.ContainsPointers, "enum_flag_ContainsGCPointers");
            if (format == MethodTableFormat.Net9)
            {
                yield return new(22, 22, MethodTableBit.Castable, "enum_flag_ICastable");
            }

            if (platform.Architecture == Architecture.Arm)
            {
                yield return new(23, 23, MethodTableBit.RequiresAlign8, "enum_flag_RequiresAlign8");
            }

            yield return new(21, 21, MethodTableBit.Collectible, "enum_flag_Collectible");
            yield break;
        }

        yield return new(28, 28, MethodTableBit.Collectible, "enum_flag_Collectible");
        yield return new(27, 27, MethodTableBit.CriticalFinalizer, "enum_flag_HasCriticalFinalizer");
        yield return new(24, 24, MethodTableBit.ContainsPointers, "enum_flag_ContainsPointers");
        yield return new(22, 22, MethodTableBit.Castable, "enum_flag_ICastable");
        if (format <= MethodTableFormat.Net6)
        {
            yield return new(23, 23, MethodTableBit.IndirectParent, "enum_flag_HasIndirectParent");
        }

        if (format >= MethodTableFormat.Net6)
        {
            yield return new(26, 26, MethodTableBit.TrackedReferenceWithFinalizer, "enum_flag_IsTrackedReferenceWithFinalizer");
        }
        else if (format <= MethodTableFormat.Core3 && windows)
        {
            yield return new(26, 26, MethodTableBit.ComInteropData, "enum_flag_HasRCWPerTypeData");
        }

        if (format >= MethodTableFormat.Net5)
        {
            yield return new(21, 21, MethodTableBit.DynamicInterfaceCastable, "enum_flag_IDynamicInterfaceCastable");
        }
        else
        {
            yield return new(21, 21, MethodTableBit.MarshalableOrGuidInfo,
                category == MethodTableCategory.Interface && windows ? "enum_flag_IfInterfaceThenHasGuidInfo" : "enum_flag_IfNotInterfaceThenMarshalable");
        }
    }

    // m_dwFlags bits 15-0 of a type without a component size, as WFLAGS_LOW_ENUM defines them.
    private static IEnumerable<Bit> LowBits(MethodTableFormat format, Platform platform)
    {
        yield return new(5, 4, MethodTableBit.Generics, "enum_flag_GenericsMask");
        yield return new(8, 8, MethodTableBit.Variance, "enum_flag_HasVariance");
        yield return new(9, 9, MethodTableBit.DefaultConstructor, "enum_flag_HasDefaultCtor");
        yield return new(10, 10, MethodTableBit.PreciseClassConstructor, "enum_flag_HasPreciseInitCctors");
        if (platform.Arm)
        {
            yield return new(11, 11, MethodTableBit.HomogeneousFloatAggregate, "enum_flag_IsHFA");
        }
        else if (platform.UnixX64)
        {
            yield return new(11, 11, MethodTableBit.RegisterPassedStruct, "enum_flag_IsRegStructPassed");
        }

        if (format >= MethodTableFormat.Core20)
        {
            yield return new(12, 12, MethodTableBit.ByRefLike, "enum_flag_IsByRefLike");
        }

        if (format >= MethodTableFormat.Net9)
        {
            yield return new(1, 1, MethodTableBit.CriticalFinalizer, "enum_flag_HasCriticalFinalizer");
            yield return new(13, 13, MethodTableBit.BoxedStatics, "enum_flag_HasBoxedRegularStatics");
            yield return new(14, 14, MethodTableBit.BoxedThreadStatics, "enum_flag_HasBoxedThreadStatics");
            yield break;
        }

        yield return new(2, 1, MethodTableBit.Statics, "enum_flag_StaticsMask");
        yield return new(3, 3, MethodTableBit.NotInPreferredModule, "enum_flag_NotInPZM");
        if (format == MethodTableFormat.Framework)
        {
            yield return new(6, 6, MethodTableBit.ContextStatic, "enum_flag_ContextStatic");
        }

        if (format <= MethodTableFormat.Core21)
        {
            yield return new(7, 7, MethodTableBit.RemotingData, "enum_flag_HasRemotingVtsInfo");
        }
    }

    private static string CategoryName(MethodTableCategory category, MethodTableFormat format) => category switch
    {
        MethodTableCategory.Class => "enum_flag_Category_Class",
        MethodTableCategory.MarshalByRef => "enum_flag_Category_MarshalByRef",
        MethodTableCategory.Contextful => "enum_flag_Category_Contextful",
        MethodTableCategory.ValueType => "enum_flag_Category_ValueType",
        MethodTableCategory.Nullable => "enum_flag_Category_Nullable",
        MethodTableCategory.PrimitiveValueType => format >= MethodTableFormat.Net11 ? "enum_flag_Category_Primitive" : "enum_flag_Category_PrimitiveValueType",
        MethodTableCategory.TruePrimitive => "enum_flag_Category_TruePrimitive",
        MethodTableCategory.Array => "enum_flag_Category_Array",
        MethodTableCategory.SingleDimensionArray => "enum_flag_Category_Array | enum_flag_Category_IfArrayThenSzArray",
        MethodTableCategory.Interface => "enum_flag_Category_Interface",
        MethodTableCategory.TransparentProxy => "enum_flag_Category_TransparentProxy",
        MethodTableCategory.AsyncPin => "enum_flag_Category_AsyncPin",
        _ => "enum_flag_Category_Mask",
    };

    // The defined runs from the highest bit down, with each stretch of bits no run covers as one unused run.
    private static List<MethodTableBits> Runs(uint word, int highest, IEnumerable<Bit> defined)
    {
        Bit[] ordered = [.. defined.OrderByDescending(static b => b.High)];
        List<MethodTableBits> runs = [];
        int next = highest;
        foreach (Bit bit in ordered)
        {
            if (bit.High < next)
            {
                runs.Add(new MethodTableBits(next, bit.High + 1, MethodTableBit.Unused, null, Field(word, next, bit.High + 1)));
            }

            runs.Add(new MethodTableBits(bit.High, bit.Low, bit.Meaning, bit.Name, Field(word, bit.High, bit.Low)));
            next = bit.Low - 1;
        }

        if (next >= 0)
        {
            runs.Add(new MethodTableBits(next, 0, MethodTableBit.Unused, null, Field(word, next, 0)));
        }

        return runs;
    }

    private static long Field(uint word, int high, int low) => (long)((word >> low) & (uint)((1UL << (high - low + 1)) - 1));
}
