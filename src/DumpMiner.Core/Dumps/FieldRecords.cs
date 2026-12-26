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
/// that an async method awaits. The runtime's own record of a field says all but the field's name and its declared type
/// (<see cref="FieldRecordLayout"/>), so ClrMD gets the field from there, with no name and only its element type.
/// </summary>
internal sealed unsafe class FieldRecords : IDisposable
{
    private const int GetFieldDescData = 42;

    // ISOSDacInterface: the three methods of IUnknown and 88 of its own.
    private const int Methods = 91;

    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private const int Done = 0, Failed = unchecked((int)0x80004005);

    private static readonly ConcurrentDictionary<nint, FieldRecords> OfLibraries = [];

    // A copy of the library's table of methods for each library that the process loads. ClrMD calls through it as long as it
    // holds the library, also when it lets go of it, so none is freed.
    private static readonly ConcurrentDictionary<nint, nint> Tables = [];

    private readonly nint _library;
    private readonly IDataReader _memory;
    private readonly FieldRecordLayout _layout;

    private FieldRecords(nint library, ClrRuntime runtime, FieldRecordLayout layout)
    {
        _library = library;
        _memory = runtime.DataTarget.DataReader;
        _layout = layout;
    }

    /// <summary>
    /// Has ClrMD read the fields that the runtime's library does not describe from the runtime's records. Null, and nothing
    /// is changed, when this version of ClrMD does not keep the library where it is looked for, or when the records are not in
    /// a layout that is known.
    /// </summary>
    public static FieldRecords? Read(ClrRuntime runtime)
    {
        object? sos = Wrapper(runtime);
        if (LibraryOf(sos) is not (not 0 and var library) || sos!.GetType().BaseType?.GetField("_unknownVTable", Hidden) is not { FieldType.IsPointer: true } table
            || FieldRecordLayout.Of(runtime, library) is not { } layout)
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

        var records = new FieldRecords(library, runtime, layout);
        OfLibraries[library] = records;
        table.SetValue(sos, Pointer.Box(extended, table.FieldType));
        runtime.FlushCachedData();
        return records;
    }

    /// <summary>The runtime's library as ClrMD holds it, an <c>ISOSDacInterface</c>; 0 when this version of ClrMD keeps it elsewhere.</summary>
    internal static nint LibraryOf(ClrRuntime runtime) => LibraryOf(Wrapper(runtime));

    private static nint LibraryOf(object? wrapper) => wrapper?.GetType().GetProperty("Self", Hidden)?.GetValue(wrapper) is nint library ? library : 0;

    private static object? Wrapper(ClrRuntime runtime) => typeof(ClrRuntime).GetField("_services", Hidden)?.GetValue(runtime) is { } services
        ? services.GetType().GetField("_sos", Hidden)?.GetValue(services)
        : null;

    public void Dispose() => OfLibraries.TryRemove(KeyValuePair.Create(_library, this));

    [UnmanagedCallersOnly]
    private static int Describe(nint library, ulong field, DacProcess.FieldDescData* data)
    {
        // The library's own table is the one that its object starts with.
        int result = ((delegate* unmanaged<nint, ulong, DacProcess.FieldDescData*, int>)(*(nint**)library)[GetFieldDescData])(library, field, data);
        try
        {
            return result == Done || data is null || !OfLibraries.TryGetValue(library, out FieldRecords? records) ? result
                : records._layout.Describe(records._memory, field) is { } described ? Give(described, data)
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
}
