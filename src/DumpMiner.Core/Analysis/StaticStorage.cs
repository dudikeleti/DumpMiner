// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Which static fields can be read of a process that runs .NET 8 or an earlier runtime, .NET Framework included, whose
/// library answers for a whole module and not for a type.
/// <para>
/// A thread has a block of memory for each module, with the numbers in it and a handle to an array for the objects. A module
/// with nothing for the array has no handle, and a library that is asked for such a block follows the null all the same:
/// it crashes, and on Linux and macOS that ends this process. Entity Framework Core is such a module.
/// </para>
/// The library finds the block by the module's number, which it gives only when it reads the module's metadata. Without the
/// file of the module ClrMD takes 0 for it, and finds the fields of another module.
/// <para>
/// A generic type, and a type made while the process ran, has blocks of its own, for its static fields as well. ClrMD looks
/// for its fields in the module's, where it finds those of another type.
/// </para>
/// </summary>
internal sealed class StaticStorage
{
    private static readonly ConditionalWeakTable<ClrRuntime, StaticStorage> OfRuntimes = [];

    // 0 from .NET 9 on, whose library answers for each type.
    private readonly nint _library;
    private readonly ConcurrentDictionary<ulong, bool> _ownBlocks = [];
    private readonly ConcurrentDictionary<ulong, bool> _objectArrays = [];

    private StaticStorage(ClrRuntime runtime) =>
        _library = FieldRecords.LibraryOf(runtime) is not 0 and var library && !DacProcess.HasStaticsByType(library) ? library : 0;

    public static StaticStorage Of(ClrRuntime runtime) => OfRuntimes.GetValue(runtime, static r => new(r));

    /// <summary>Whether ClrMD reads the static fields of a type from where they are.</summary>
    public bool IsKnown(ClrType type) =>
        _library == 0 || !_ownBlocks.GetOrAdd(type.MethodTable, static (table, library) => DacProcess.MethodTableAt(library, table) is not { HasOwnStatics: false }, _library);

    /// <summary>Whether ClrMD can be asked for a thread-static field.</summary>
    public bool IsKnown(ClrThreadStaticField field) =>
        _library == 0 || (field.ContainingType.Module.MetadataAddress != 0 && IsKnown(field.ContainingType) && _objectArrays.GetOrAdd(field.ContainingType.Module.Address, static (_, asked) => asked.Storage.HasObjects(asked.Module), (Storage: this, field.ContainingType.Module)));

    private bool HasObjects(ClrModule module)
    {
        try
        {
            return HeapGraph.TypesWithStaticFields(module).Any(t => t.ThreadStaticFields.Any(HoldsObject) && IsKnown(t));
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>Whether a thread keeps the field's value as an object: a reference, or the box of a struct.</summary>
    internal static bool HoldsObject(ClrThreadStaticField field) => field.IsObjectReference || field.ElementType == ClrElementType.Struct;
}

/// <summary>Reads the values of static and thread-static fields that <see cref="StaticStorage"/> knows the place of.</summary>
internal static class StaticValues
{
    /// <summary>The object that the field references in a domain; none when it is null, not made yet, or in a place that is not known.</summary>
    public static ClrObject ObjectIn(this ClrStaticField field, ClrAppDomain domain) =>
        StaticStorage.Of(field.ContainingType.Heap.Runtime).IsKnown(field.ContainingType) && field.IsInitialized(domain) ? field.ReadObject(domain) : default;

    /// <summary>Where a thread keeps its value of the field; 0 when it has none, and when the place is not known.</summary>
    public static ulong AddressOn(this ClrThreadStaticField field, ClrThread thread) =>
        StaticStorage.Of(thread.Runtime).IsKnown(field) ? field.GetAddress(thread) : 0;

    /// <summary>The object that the field references on a thread; none where <see cref="AddressOn"/> is 0.</summary>
    public static ClrObject ObjectOn(this ClrThreadStaticField field, ClrThread thread) =>
        field.AddressOn(thread) != 0 ? field.ReadObject(thread) : default;
}
