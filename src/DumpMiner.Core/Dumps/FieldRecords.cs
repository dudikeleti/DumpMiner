// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>
/// The fields of types whose metadata is in neither the dump nor a file on this machine, as in a heap dump of Windows that is
/// read without the program's files. The runtime's library describes none of them, since it asks the metadata for the type that
/// a field is declared with, and ClrMD then gives such a type no fields at all: no static field that keeps a cache, and no task
/// that an async method awaits. The runtime's own record of a field (<c>FieldDesc</c>, field.h) says all but the field's name
/// and its declared type, so ClrMD gets the field from there, with no name and only its element type.
/// </summary>
internal sealed unsafe class FieldRecords : IDisposable
{
    private const int GetFieldDescData = 42;

    // ISOSDacInterface: the three methods of IUnknown and 88 of its own.
    private const int Methods = 91;

    // The bits of a record's two numbers, after the address of the type's method table.
    private const uint RowMask = 0xffffff, PackedRowMask = 0x1ffff, OffsetMask = 0x7ffffff;
    private const uint IsStatic = 1 << 24, IsThreadStatic = 1 << 25, HasWholeRow = 1 << 30;
    private const uint AccessMask = 7 << AccessShift;
    private const int AccessShift = 27, TypeShift = 27;

    // Larger numbers stand for a place that the runtime keeps elsewhere, such as that of an edited type's new field.
    private const uint LastOffset = OffsetMask - 7;

    private const int Done = 0, Failed = unchecked((int)0x80004005);

    private static readonly ConcurrentDictionary<nint, FieldRecords> OfLibraries = [];

    // A copy of the library's table of methods for each library that the process loads. ClrMD calls through it as long as it
    // holds the library, also when it lets go of it, so none is freed.
    private static readonly ConcurrentDictionary<nint, nint> Tables = [];

    private readonly nint _library;
    private readonly IDataReader _memory;
    private readonly bool _packsRows;

    private FieldRecords(nint library, ClrRuntime runtime)
    {
        _library = library;
        _memory = runtime.DataTarget.DataReader;
        _packsRows = runtime.ClrInfo is { Flavor: ClrFlavor.Desktop } or { Version.Major: < 8 };
    }

    /// <summary>
    /// Has ClrMD read the fields that the runtime's library does not describe from the runtime's records. Null, and nothing
    /// is changed, when this version of ClrMD does not keep the library where it is looked for.
    /// </summary>
    public static FieldRecords? Read(ClrRuntime runtime)
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        object? services = typeof(ClrRuntime).GetField("_services", Hidden)?.GetValue(runtime);
        object? sos = services?.GetType().GetField("_sos", Hidden)?.GetValue(services);
        Type? wrapper = sos?.GetType().BaseType;
        FieldInfo? table = wrapper?.GetField("_unknownVTable", Hidden);
        if (sos?.GetType().GetProperty("Self", Hidden)?.GetValue(sos) is not nint library || table is not { FieldType.IsPointer: true })
        {
            return null;
        }

        var original = (nint)Pointer.Unbox(table.GetValue(sos)!);
        nint* extended = (nint*)Tables.GetOrAdd(original, static original =>
        {
            nint* copy = (nint*)NativeMemory.Alloc(Methods, (nuint)sizeof(nint));
            new ReadOnlySpan<nint>((void*)original, Methods).CopyTo(new Span<nint>(copy, Methods));
            copy[GetFieldDescData] = (nint)(delegate* unmanaged<nint, ulong, DacProcess.FieldDescData*, int>)&Describe;
            return (nint)copy;
        });

        var records = new FieldRecords(library, runtime);
        OfLibraries[library] = records;
        table.SetValue(sos, Pointer.Box(extended, table.FieldType));
        runtime.FlushCachedData();
        return records;
    }

    public void Dispose() => OfLibraries.TryRemove(KeyValuePair.Create(_library, this));

    [UnmanagedCallersOnly]
    private static int Describe(nint library, ulong field, DacProcess.FieldDescData* data)
    {
        // The library's own table is the one that its object starts with.
        int result = ((delegate* unmanaged<nint, ulong, DacProcess.FieldDescData*, int>)(*(nint**)library)[GetFieldDescData])(library, field, data);
        try
        {
            return result == Done || data is null || !OfLibraries.TryGetValue(library, out FieldRecords? records) ? result
                : records.Describe(field) is { } described ? Give(described, data)
                : result;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Failed;
        }

        static int Give(DacProcess.FieldDescData described, DacProcess.FieldDescData* data)
        {
            *data = described;
            return Done;
        }
    }

    /// <summary>Whether the runtime's records of <paramref name="count"/> fields, the first of which is at <paramref name="first"/>, are all of public ones.</summary>
    public static bool ArePublic(IDataReader memory, ulong first, int count)
    {
        ulong size = (ulong)memory.PointerSize + (2 * sizeof(uint));
        return Enumerable.Range(0, count).All(i => memory.Read(first + ((ulong)i * size) + (ulong)memory.PointerSize, out uint number)
            && (FieldAttributes)((number & AccessMask) >> AccessShift) == FieldAttributes.Public);
    }

    /// <summary>What the runtime's record at an address says of a field; null when the dump lacks the record.</summary>
    internal DacProcess.FieldDescData? Describe(ulong field)
    {
        int pointer = _memory.PointerSize;
        Span<byte> record = stackalloc byte[pointer + (2 * sizeof(uint))];
        if (_memory.Read(field, record) != record.Length)
        {
            return null;
        }

        uint first = MemoryMarshal.Read<uint>(record[pointer..]);
        uint second = MemoryMarshal.Read<uint>(record[(pointer + sizeof(uint))..]);

        // Before .NET 8 a row that needs few bits shares its number with a hash of the name.
        uint row = first & (_packsRows && (first & HasWholeRow) == 0 ? PackedRowMask : RowMask);
        uint offset = second & OffsetMask;
        var type = (int)(second >> TypeShift);
        return row == 0 || type == 0 ? null : new DacProcess.FieldDescData
        {
            Type = type,
            SignatureType = type,
            TokenOfType = 0x02000000,
            Field = 0x04000000 | row,
            Offset = offset > LastOffset ? uint.MaxValue : offset,
            IsStatic = (first & IsStatic) != 0 ? 1 : 0,
            IsThreadStatic = (first & IsThreadStatic) != 0 ? 1 : 0,
            NextField = field + (ulong)record.Length,
        };
    }
}
