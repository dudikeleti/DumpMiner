// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>
/// Whether the runtime's library can be asked about a method table, or about a method. Up to .NET 11 it follows some of the
/// pointers there also when they are null, and on Linux and macOS that ends this process:
/// <list type="bullet">
/// <item>Most addresses that a stack or a person gives are no method tables. The library finds that out as it goes there and
/// back: from the method table to its <c>EEClass</c>, and from that to its method table.</item>
/// <item>From a method's descriptor it goes to the method table. A function of the runtime's own, read as if it were a stub that
/// leads to a method, can give an address that is no descriptor.</item>
/// <item>The method table of the heap's free space has no <c>EEClass</c>, which the library asks for the number of fields.</item>
/// <item>The types that hold what an async method keeps while it waits, which .NET 11 makes as it compiles the method, have the
/// number of methods of their base type but none of the methods, and the library looks one up there.</item>
/// <item>From a method's descriptor it goes to the record on the method's code, from there to that on the versions of the code,
/// and for each version back to a descriptor. What follows a type in the runtime's memory can look like a descriptor and lead
/// to records of others.</item>
/// <item>The descriptors of a type's methods are in chunks, and the runtime puts other things of its own in the same memory. One of
/// them, or a method table, can seem to be a descriptor in a chunk before it.</item>
/// <item>The runtime keeps the descriptor of a <c>DynamicMethod</c> that the program has let go of for the next one. What the library
/// asks for the method's object has no handle to one then.</item>
/// <item>From a method it goes to the module that loaded the method's type, and from a field to the module of the type that has it.
/// What only looks like one of them leads to a type without a module, or to none. Since .NET 9 a chunk of descriptors can have
/// a module of its own.</item>
/// <item>From an address in a method's code it goes to the method's code in each type made of the same generic one, and looks there for
/// the slot that the method has. What the runtime writes to call a delegate that has several targets is of the delegate's type and
/// has no slot.</item>
/// <item>A damaged dump can have something else where the flags and the size of a method table were, with all its pointers. The library
/// goes by the flags to what the type does not have.</item>
/// </list>
/// </summary>
internal static class MethodTableCheck
{
    // The lowest bits of the pointer say what it leads to: the EEClass, or the method table that has the pointer to it. In the
    // images that .NET Framework precompiles there can be a cell on the way. Since .NET 7 it is one bit (TagOf).
    private const ulong LeadsToTableBefore7 = 2, LeadsToCell = 3;

    // Behind the flags: the size of the type's objects, and how many virtual methods it has.
    private const ulong ToSize = 4, ToVirtualMethodCount = 12;

    // Behind these and other numbers.
    private const ulong ToBaseType = 16;

    // Since this version an EEClass has the pointer to its method table, that to the records of its fields, and that to the chunks.
    private const int FirstWithKnownClass = 8;

    // Each has one method at least, and the token of a method has 16 bits that differ in a type.
    private const int MostChunks = 1 << 16;

    // No object without elements is larger.
    private const uint MostSize = 1 << 27;

    // A type has no more fields, and so no more groups of references in a row.
    private const int MostReferences = ushort.MaxValue;

    // Of a method descriptor's byte at offset 3 since .NET 9: its record on the method's code has the address of a precode.
    private const byte HasTemporaryEntry = 0x04;

    // Of the flags of a chunk of descriptors since .NET 9: the module that loaded the methods is behind them.
    private const ushort HasModule = 0x8000;

    // Of a method descriptor: how many pointers behind the chunk's header it is.
    private const ulong ToIndex = 2;

    // Of the two bytes behind a method descriptor's slot: the kind of method, and the kind that no metadata describes.
    private const ulong ToMethodKind = 6;
    private const ushort Kinds = 0x7, Dynamic = 0x7;

    // Of a method table's flags, for a type whose objects all have one size: whether it is made of a generic type.
    private const uint Instantiated = 0x30;

    // And for one whose objects have elements: whether it is an array.
    private const uint HasElements = 0x8000_0000, OfArrays = 0x000C_0000, OfArray = 0x0008_0000;

    // Of the address of a type: it leads to something else than a method table, and that starts with the kind of type.
    private const ulong WithoutTable = 2;
    private const byte PointerType = 0x0F, ReferenceType = 0x10, TypeParameter = 0x13, FunctionType = 0x1B, MethodParameter = 0x1E;

    private const int MostNested = 16;

    // Of a dynamic method's flags: it is a DynamicMethod, and not code that the runtime makes for its own use.
    private const uint OfProgram = 0x4000, OfProgramBefore7 = 0x20000;

    /// <summary>
    /// False when the memory at <paramref name="methodTable"/> cannot be a method table. True also when the dump lacks memory on
    /// the way, which the library says itself.
    /// </summary>
    public static bool IsPossible(LibraryMemory memory, ulong methodTable) =>
        LeadsBack(memory, methodTable) != false && (IsWithoutClass(memory, methodTable) || (!IsOfNoModule(memory, methodTable) && HasPossibleStart(memory, methodTable)));

    /// <summary>
    /// False when what says where the references of a type's objects are, which ends right before the method table with the number of
    /// groups, cannot be that. For elements of an array the number is less than 0.
    /// </summary>
    public static bool HasPossibleReferences(LibraryMemory memory, ulong methodTable) =>
        !memory.Read(methodTable - (ulong)memory.PointerSize, out int groups) || groups is >= -MostReferences and <= MostReferences and not 0;

    /// <summary>
    /// Whether the memory at <paramref name="methodTable"/> is the method table of a type that a module has; null when the dump does
    /// not tell. Memory that reads as zeros is none: of all method tables, only that of the heap's free space has no <c>EEClass</c>.
    /// </summary>
    public static bool? IsType(LibraryMemory memory, ulong methodTable) => IsPossibleOwner(memory, methodTable) ? LeadsBack(memory, methodTable) : false;

    /// <summary>
    /// False when a type is made of one that a damaged dump lost: an array of its elements' type, and an instance of a generic type
    /// of its arguments. The library goes to these for the name of the type.
    /// </summary>
    public static bool IsMadeOfTypes(LibraryMemory memory, ulong methodTable) => IsMadeOfTypes(memory, methodTable, 0);

    private static bool IsMadeOfTypes(LibraryMemory memory, ulong methodTable, int depth)
    {
        ulong pointer = (ulong)memory.PointerSize;
        if (depth == MostNested || !(memory.MajorVersion >= FirstWithKnownClass) || !memory.Read(methodTable, out uint flags) || !ReadPointerField(memory, methodTable, ToClass(memory) + pointer, out ulong parts))
        {
            return true;
        }

        if ((flags & HasElements) != 0)
        {
            return (flags & OfArrays) != OfArray || IsPart(parts);
        }

        // The arguments are behind those of the base types, in the last of several lists. How many lists and arguments there are is right before
        // the first list's address.
        if ((flags & Instantiated) == 0 || !memory.Read(parts - sizeof(uint), out ushort lists) || !memory.Read(parts - sizeof(ushort), out ushort count)
            || lists == 0 || !memory.ReadPointer(parts + ((lists - 1UL) * pointer), out ulong arguments))
        {
            return true;
        }

        for (uint i = 0; i < count; i++)
        {
            if (memory.ReadPointer(arguments + (i * pointer), out ulong argument) && !IsPart(argument))
            {
                return false;
            }
        }

        return true;

        bool IsPart(ulong type) => (type & WithoutTable) != 0 ? IsPossibleParameter(memory, type & ~WithoutTable) : IsType(memory, type) != false && IsMadeOfTypes(memory, type, depth + 1);
    }

    // False when what stands for a type without a method table cannot be one: it starts with the kind of type, and the parameter of a generic
    // type or method then has the module that declares it, since .NET 9 or 10 behind a handle to the object that stands for the type.
    private static bool IsPossibleParameter(LibraryMemory memory, ulong type) =>
        !memory.Read(type, out byte kind)
        || kind is PointerType or ReferenceType or FunctionType
        || (kind is TypeParameter or MethodParameter && !(IsNoModule(memory, type, (ulong)memory.PointerSize) && IsNoModule(memory, type, 2 * (ulong)memory.PointerSize)));

    /// <summary>
    /// False when the library cannot go through the methods that a type declares: from the type's <c>EEClass</c> it goes to the chunks of
    /// their descriptors, each of which starts with the type's method table. True also when the dump lacks memory on the way, and
    /// for a runtime whose records are not known.
    /// </summary>
    public static bool HasItsMethods(LibraryMemory memory, ulong methodTable)
    {
        if (!(memory.MajorVersion >= FirstWithKnownClass) || !ReadPointerField(memory, methodTable, ToClass(memory), out ulong pointer) || ClassAt(memory, pointer) is not { } eeClass
            || !ReadPointerField(memory, eeClass, ToTable(memory) + (2 * (ulong)memory.PointerSize), out ulong chunk))
        {
            return true;
        }

        for (int count = 0; chunk != 0; count++)
        {
            if (!memory.ReadPointer(chunk, out ulong owner))
            {
                return true;
            }

            if (owner != methodTable || count == MostChunks || LacksDescriptors(memory, chunk))
            {
                return false;
            }

            if (!ReadPointerField(memory, chunk, (ulong)memory.PointerSize, out chunk))
            {
                return true;
            }
        }

        return true;
    }

    /// <summary>False also for the method table of what is no type: it has no methods and fields that the library can count.</summary>
    public static bool IsPossibleOwner(LibraryMemory memory, ulong methodTable) => !IsWithoutClass(memory, methodTable) && IsPossible(memory, methodTable);

    /// <summary>
    /// False when the memory at <paramref name="methodDesc"/> cannot be the descriptor of a method. The library takes it for one, and
    /// checks the method table that it gets to from there as it does any other. Then it reads where a call to the method goes until
    /// the method is compiled, which the runtime has for all of them, and the versions of its code, whose record names the method.
    /// </summary>
    public static bool IsPossibleMethod(LibraryMemory memory, ulong methodDesc)
    {
        if (IsNull(methodDesc) || memory.HasObjectOfRuntime(methodDesc) || (!IsDynamic(memory, methodDesc) && LeadsBack(memory, methodDesc) == true))
        {
            return false;
        }

        if (ChunkOf(memory, methodDesc) is not { } chunk || !memory.ReadPointer(chunk, out ulong methodTable))
        {
            return true;
        }

        // Behind the chunk's two pointers is how many pointers its descriptors take, less one. The second one leads to the next chunk of
        // the same type; before .NET 7 it says how far away that is. Nothing is between the header's last byte and the first descriptor,
        // in memory that starts as zeros.
        ulong pointer = (ulong)memory.PointerSize;
        bool hasLast = ReadField(memory, chunk, 2 * pointer, out byte last);
        if ((hasLast && ReadField(memory, methodDesc, ToIndex, out byte index) && index > last)
            || (memory.MajorVersion >= 7 && ReadPointerField(memory, chunk, pointer, out ulong next) && next != 0
                && (next % pointer != 0 || (memory.ReadPointer(next, out ulong shared) && shared != methodTable)))
            || (memory.PointerSize == sizeof(ulong) && ReadField(memory, chunk, (2 * pointer) + sizeof(uint), out uint behind) && behind != 0))
        {
            return false;
        }

        // Behind its descriptors a chunk can have the module that loaded the methods, where that is not the type's.
        if (hasLast && memory.KeepsCodeData && ReadField(memory, chunk, (2 * pointer) + sizeof(ushort), out ushort ofChunk) && (ofChunk & HasModule) != 0
            && IsNoModule(memory, chunk + HeaderOfChunk(memory) + ((last + 1UL) * pointer), 0))
        {
            return false;
        }

        bool isOther = memory.KeepsCodeData
            ? ReadPointerField(memory, methodDesc, sizeof(ulong), out ulong codeData) && codeData switch
            {
                0 => ReadField(memory, methodDesc, 3, out byte flags) && (flags & HasTemporaryEntry) != 0,
                // The library looks for null alone here, and does not read what it takes for null elsewhere.
                ulong.MaxValue => true,
                _ => memory.ReadPointer(codeData, out ulong versions) && versions != 0 && (IsNull(versions) || (memory.ReadPointer(versions, out ulong owner) && owner != methodDesc)),
            }
            // One address for all methods of the chunk, right before it.
            : memory.ReadPointer(chunk - pointer, out ulong entries) && IsNull(entries);

        ulong table = TableOf(memory, chunk, methodTable);
        return !isOther && !IsUnusedDynamicMethod(memory, methodDesc) && !LacksMethods(memory, table) && IsPossibleOwner(memory, table);
    }

    /// <summary>
    /// False when the memory at <paramref name="field"/> cannot be the runtime's record of a field, which starts with the method table
    /// of the type that has the field.
    /// </summary>
    public static bool IsPossibleField(LibraryMemory memory, ulong field) =>
        !memory.ReadPointer(field, out ulong methodTable) || (!IsNull(methodTable) && IsPossibleOwner(memory, TableOf(memory, field, methodTable)));

    /// <summary>
    /// False when the record of a field at <paramref name="field"/> is of another type than <paramref name="methodTable"/>. The types
    /// that one generic type makes and that share its code share the records too, which then name the method table they all lead to.
    /// </summary>
    public static bool IsFieldOf(LibraryMemory memory, ulong field, ulong methodTable)
    {
        if (!memory.ReadPointer(field, out ulong named) || !ReadPointerField(memory, methodTable, ToClass(memory), out ulong pointer)
            || ((pointer & TagOf(memory)) == LeadsToCell && !memory.ReadPointer(pointer & ~TagOf(memory), out pointer)))
        {
            return true;
        }

        ulong owner = TableOf(memory, field, named);
        return owner == methodTable || owner == (pointer & ~TagOf(memory));
    }

    /// <summary>
    /// Where the chunk that the descriptor at <paramref name="methodDesc"/> is in starts, with its method table; null when the dump
    /// lacks the descriptor. The chunk's header (its method table, the next chunk, and four bytes, aligned to a pointer) comes as
    /// many pointers before the descriptor as the descriptor's byte at offset 2 says.
    /// </summary>
    public static ulong? ChunkOf(IMemoryReader memory, ulong methodDesc)
    {
        return ReadField(memory, methodDesc, ToIndex, out byte index) ? methodDesc - HeaderOfChunk(memory) - (index * (ulong)memory.PointerSize) : null;
    }

    /// <summary>
    /// False when the library cannot go through a method's code in each instantiation of its type, which it does to map the code to IL.
    /// </summary>
    public static bool HasInstances(IMemoryReader memory, ulong methodDesc) =>
        !(IsDynamic(memory, methodDesc) && ChunkOf(memory, methodDesc) is { } chunk && memory.ReadPointer(chunk, out ulong methodTable)
            && memory.Read(TableOf(memory, chunk, methodTable), out uint flags) && (flags & Instantiated) != 0);

    // Whether a chunk has fewer descriptors than it says: each has at its offset 2 how many pointers behind the chunk's header it is. Right behind the
    // chunk's two pointers are how many pointers all of them take, and how many there are, both less one.
    private static bool LacksDescriptors(LibraryMemory memory, ulong chunk)
    {
        if (!ReadField(memory, chunk, 2 * (ulong)memory.PointerSize, out ushort sizes))
        {
            return false;
        }

        Span<byte> descriptors = stackalloc byte[(byte.MaxValue + 1) * memory.PointerSize];
        descriptors = descriptors[..(((sizes & byte.MaxValue) + 1) * memory.PointerSize)];
        if (memory.Read(chunk + HeaderOfChunk(memory), descriptors) < descriptors.Length)
        {
            return false;
        }

        int found = 0;
        for (int i = 0; i < descriptors.Length / memory.PointerSize; i++)
        {
            found += descriptors[(i * memory.PointerSize) + (int)ToIndex] == i ? 1 : 0;
        }

        return found <= sizes >> 8;
    }

    // Whether a method table has no EEClass, as that of the heap's free space.
    private static bool IsWithoutClass(IMemoryReader memory, ulong methodTable) => ReadPointerField(memory, methodTable, ToClass(memory), out ulong pointer) && pointer == 0;

    // Whether a descriptor is of code that no metadata describes. What has the IL of such code leads back to the descriptor, as an
    // EEClass does to its method table.
    private static bool IsDynamic(IMemoryReader memory, ulong methodDesc) => ReadField(memory, methodDesc, ToMethodKind, out ushort kind) && (kind & Kinds) == Dynamic;

    // Whether a method table starts with the size of an object, and then has a base type that is one. Before .NET 7 the base type can be
    // in a cell on the way.
    private static bool HasPossibleStart(LibraryMemory memory, ulong methodTable) =>
        (!ReadField(memory, methodTable, ToSize, out uint size) || size <= MostSize)
        && (memory.MajorVersion is not >= 7 || !ReadPointerField(memory, methodTable, ToBaseType, out ulong baseType) || baseType == 0
            || (baseType % (uint)memory.PointerSize == 0 && LeadsBack(memory, baseType) != false));

    // Whether one of a type's modules is none. The type's own is behind the base type. The one that loaded the type is there too up to
    // .NET 8, and since then in what the runtime writes to, behind the flags.
    private static bool IsOfNoModule(LibraryMemory memory, ulong methodTable)
    {
        ulong pointer = (ulong)memory.PointerSize;
        ulong toModule = ToClass(memory) - (2 * pointer);
        return IsNoModule(memory, methodTable, toModule)
            || (memory.KeepsCodeData && ReadPointerField(memory, methodTable, toModule + pointer, out ulong written) && (IsNull(written) || IsNoModule(memory, written, pointer)));
    }

    // Whether a record's pointer to a module leads to none. Before .NET 7 it can be how far away the module is.
    private static bool IsNoModule(LibraryMemory memory, ulong record, ulong offset) =>
        ReadPointerField(memory, record, offset, out ulong module) && (IsNull(module) || (memory.MajorVersion >= 7 && memory.HasNoModule(module)));

    // Whether a method table's EEClass leads to a method table of the same EEClass; null when the dump does not tell.
    private static bool? LeadsBack(LibraryMemory memory, ulong methodTable)
    {
        if (!ReadPointerField(memory, methodTable, ToClass(memory), out ulong pointer) || pointer == 0 || (pointer & TagOf(memory)) == LeadsToCell)
        {
            return null;
        }

        ulong? eeClass = ClassAt(memory, pointer);
        if (eeClass is { } known && IsNull(known))
        {
            return false;
        }

        if (eeClass is not { } start || !ReadPointerField(memory, start, ToTable(memory), out ulong canonical))
        {
            // From .NET 7 on no pointer has this tag, and the library, which takes it for a part of the address, looks elsewhere.
            return (pointer & TagOf(memory)) == LeadsToTableBefore7 ? false : null;
        }

        return ReadPointerField(memory, canonical, ToClass(memory), out ulong back) && ClassAt(memory, back) == eeClass;
    }

    // Before .NET 7 the chunk keeps how far away its method table is.
    private static ulong TableOf(IMemoryReader memory, ulong chunk, ulong methodTable) =>
        ReadPointerField(memory, methodTable, ToClass(memory), out _) ? methodTable : chunk + methodTable;

    // Whether a descriptor is one that the runtime keeps for the next DynamicMethod: it leads to what has the method's IL, and that has
    // no handle to the method's object. Behind the descriptor are the signature, its length, the flags, the name and that pointer.
    private static bool IsUnusedDynamicMethod(LibraryMemory memory, ulong methodDesc)
    {
        ulong pointer = (ulong)memory.PointerSize;
        ulong toSignature = sizeof(ulong) + (memory.KeepsCodeData ? pointer : 0);
        if (!IsDynamic(memory, methodDesc) || !ReadField(memory, methodDesc, toSignature + pointer + sizeof(uint), out uint flags) || (flags & (memory.MajorVersion < 7 ? OfProgramBefore7 : OfProgram)) == 0
            || !ReadPointerField(memory, methodDesc, toSignature + (2 * pointer) + sizeof(ulong), out ulong resolver) || IsNull(resolver))
        {
            return false;
        }

        // Its class's methods, the descriptor, since .NET 10 the table of dynamic methods, and the handle.
        bool hasTable = memory.MajorVersion is { } version ? version >= 10 : memory.KeepsCodeData;
        return ReadPointerField(memory, resolver, (hasTable ? 3UL : 2) * pointer, out ulong handle) && IsNull(handle);
    }

    // Whether a method table has a number of virtual methods, but null where the first of its pointers to them is: behind the
    // EEClass, the type arguments and the interfaces.
    private static bool LacksMethods(LibraryMemory memory, ulong methodTable) =>
        ReadField(memory, methodTable, ToVirtualMethodCount, out ushort count) && count != 0
        && memory.ReadPointer(methodTable + ToClass(memory) + (ulong)(3 * memory.PointerSize), out ulong methods) && IsNull(methods);

    // The library takes an address of ones only for null as well.
    private static bool IsNull(ulong address) => address is 0 or ulong.MaxValue;

    // The EEClass that a method table's pointer leads to: 0 for a pointer to nothing, null when that is not known.
    private static ulong? ClassAt(LibraryMemory memory, ulong pointer) =>
        (pointer & TagOf(memory)) == LeadsToCell ? null
        : (pointer & TagOf(memory)) == 0 || pointer <= TagOf(memory) ? pointer & ~TagOf(memory)
        : ReadPointerField(memory, pointer & ~TagOf(memory), ToClass(memory), out ulong eeClass) ? eeClass
        : null;

    // What a record of the runtime's has at an offset. The library reads a record as a whole. Where only the module's file has it, ClrMD
    // looks for the place of the first byte there, and gives what follows it in the file also when a part of the file ends in between.
    private static bool ReadField<T>(IMemoryReader memory, ulong record, ulong offset, out T value)
        where T : unmanaged
    {
        Span<byte> bytes = stackalloc byte[(int)offset + Unsafe.SizeOf<T>()];
        bool isRead = memory.Read(record, bytes) == bytes.Length;
        value = isRead ? MemoryMarshal.Read<T>(bytes[(int)offset..]) : default;
        return isRead;
    }

    private static bool ReadPointerField(IMemoryReader memory, ulong record, ulong offset, out ulong value)
    {
        if (memory.PointerSize == sizeof(ulong))
        {
            return ReadField(memory, record, offset, out value);
        }

        bool isRead = ReadField(memory, record, offset, out uint pointer);
        value = pointer;
        return isRead;
    }

    // What comes before the descriptors of a chunk: its method table, the next chunk, and four bytes, aligned to a pointer.
    private static ulong HeaderOfChunk(IMemoryReader memory) => (ulong)(((2 * memory.PointerSize) + 4 + memory.PointerSize - 1) / memory.PointerSize * memory.PointerSize);

    private static ulong TagOf(LibraryMemory memory) => memory.MajorVersion >= 7 ? 1UL : 3;

    // What comes before the pointer: 16 bytes of numbers, and the base type, the module and what the runtime writes to.
    private static ulong ToClass(IMemoryReader memory) => ToBaseType + (ulong)(3 * memory.PointerSize);

    // What an EEClass has before the pointer to its method table: what it keeps for COM, and a pointer to what few types have.
    private static ulong ToTable(LibraryMemory memory) => (ulong)(2 * memory.PointerSize);
}
