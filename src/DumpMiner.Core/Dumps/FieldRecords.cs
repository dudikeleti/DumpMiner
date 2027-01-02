// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>
/// The fields that the runtime's library cannot describe. ClrMD leaves out such a field and those after it in its type.
/// <para>
/// In a heap dump of Windows that is read without the program's files, it is all fields of the program's types, since the
/// library asks the metadata for the type that a field is declared with, and that is in neither the dump nor a file on this
/// machine: no static field that keeps a cache, and no task that an async method awaits. In any other dump it can be one
/// field, whose declared type the library looks for in memory that the dump lacks.
/// </para>
/// The runtime's own record of a field says all but the field's name and its declared type
/// (<see cref="FieldRecordLayout"/>), so ClrMD gets the field from there.
/// <para>
/// What ClrMD asks the library about a method table, a method or a field goes through here as well, for <see cref="MethodTableCheck"/> and
/// for method tables that ClrMD would not come back from (<see cref="IsBasedOnItself"/>), and so do a module's types, for
/// <see cref="ModuleMaps"/>.
/// </para>
/// <para>
/// ClrMD asks how many fields a type has, and reads as many records in a row, less those of its base type. When the dump lacks the
/// base type, or a program of .NET Framework never loaded the type from its precompiled image, ClrMD knows no base type, and goes
/// on to the fields of another type. It gets none of these.
/// </para>
/// </summary>
internal sealed unsafe class FieldRecords : IDisposable
{
    private const int TraverseModuleMap = 14;
    private const int GetMethodDescData = 20;
    private const int GetMethodTableName = 36;
    private const int GetMethodTableData = 37;
    private const int GetMethodTableFieldData = 39;
    private const int GetFieldDescData = 42;

    // ISOSDacInterface: the three methods of IUnknown and 88 of its own.
    private const int Methods = 91;

    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    // No type has as many.
    private const int MaxBaseTypes = 1_000;

    private const int Done = 0, Failed = unchecked((int)0x80004005), InvalidArgument = unchecked((int)0x80070057);

    private static readonly ConcurrentDictionary<nint, FieldRecords> OfLibraries = [];

    // A copy of the library's table of methods for each library that the process loads. ClrMD calls through it as long as it
    // holds the library, also when it lets go of it, so none is freed. Another version of the library can be loaded later where
    // one was, so a copy is made again when it is not of the table that is there now.
    private static readonly ConcurrentDictionary<nint, nint> Tables = [];

    private readonly nint _library;
    private readonly IDataReader _memory;
    private readonly LibraryMemory _libraryMemory;

    // The method tables that lead to one without a base type.
    private readonly ConcurrentDictionary<ulong, bool> _based = [];

    // Whether the dump lacks some of a module's types.
    private readonly ConcurrentDictionary<ulong, bool> _incomplete = [];

    // The type whose fields ClrMD counted last. It holds its lock until it has read them all.
    private ulong _counted;

    // Most dumps never ask for it: the library describes every field.
    private readonly Lazy<FieldRecordLayout?> _layout;

    private FieldRecords(nint library, ClrRuntime runtime)
    {
        _library = library;
        _memory = runtime.DataTarget.DataReader;
        _libraryMemory = new LibraryMemory(runtime);
        _layout = new(() => FieldRecordLayout.Of(runtime, library));
        if (_memory is WalkContextReader { Repairs: { } repairs })
        {
            _incomplete = new(repairs.ModulesWithLostTypes.Select(static module => KeyValuePair.Create(module, true)));
        }
    }

    /// <summary>Whether the runtime keeps its records in a layout that is known. When not, the fields stay left out.</summary>
    public bool AreReadable => _layout.Value is not null;

    /// <summary>
    /// Has ClrMD read the fields that the runtime's library does not describe from the runtime's records; to be called before
    /// ClrMD has read the fields of a type. Null, and nothing is changed, when this version of ClrMD does not keep the library
    /// where it is looked for.
    /// </summary>
    public static FieldRecords? Read(ClrRuntime runtime)
    {
        object? sos = Wrapper(runtime);
        if (LibraryOf(sos) is not (not 0 and var library) || sos!.GetType().BaseType?.GetField("_unknownVTable", Hidden) is not { FieldType.IsPointer: true } table)
        {
            return null;
        }

        var original = (nint)Pointer.Unbox(table.GetValue(sos)!);
        nint extended = Tables.AddOrUpdate(original, Extended, static (original, copy) => IsOf(original, copy) ? copy : Extended(original));

        var records = new FieldRecords(library, runtime);
        OfLibraries[library] = records;
        table.SetValue(sos, Pointer.Box((void*)extended, table.FieldType));
        return records;
    }

    private static nint Extended(nint original)
    {
        nint* copy = (nint*)NativeMemory.Alloc(Methods, (nuint)sizeof(nint));
        Of(original).CopyTo(new Span<nint>(copy, Methods));
        copy[TraverseModuleMap] = (nint)(delegate* unmanaged<nint, int, ulong, delegate* unmanaged<uint, ulong, nint, void>, nint, int>)&ListTypes;
        copy[GetFieldDescData] = (nint)(delegate* unmanaged<nint, ulong, DacProcess.FieldDescData*, int>)&Describe;
        copy[GetMethodTableName] = (nint)(delegate* unmanaged<nint, ulong, uint, void*, uint*, int>)&NameTable;
        copy[GetMethodTableData] = (nint)(delegate* unmanaged<nint, ulong, DacProcess.MethodTableData*, int>)&DescribeTable;
        copy[GetMethodTableFieldData] = (nint)(delegate* unmanaged<nint, ulong, void*, int>)&CountFields;
        if (!OperatingSystem.IsWindows())
        {
            copy[GetMethodDescData] = (nint)(delegate* unmanaged<nint, ulong, ulong, void*, uint, void*, uint*, int>)&DescribeMethod;
        }

        return (nint)copy;
    }

    private static bool IsOf(nint original, nint copy)
    {
        for (int i = 0; i < Methods; i++)
        {
            if (i is not (TraverseModuleMap or GetMethodDescData or GetMethodTableName or GetMethodTableData or GetMethodTableFieldData or GetFieldDescData) && Of(original)[i] != Of(copy)[i])
            {
                return false;
            }
        }

        return true;
    }

    private static ReadOnlySpan<nint> Of(nint table) => new((void*)table, Methods);

    /// <summary>The runtime's library as ClrMD holds it, an <c>ISOSDacInterface</c>; 0 when this version of ClrMD keeps it elsewhere.</summary>
    internal static nint LibraryOf(ClrRuntime runtime) => LibraryOf(Wrapper(runtime));

    private static nint LibraryOf(object? wrapper) => wrapper?.GetType().GetProperty("Self", Hidden)?.GetValue(wrapper) is nint library ? library : 0;

    private static object? Wrapper(ClrRuntime runtime) =>
        Services(runtime) is { } services ? services.GetType().GetField("_sos", Hidden)?.GetValue(services) : null;

    /// <summary>What ClrMD asks about the runtime; null when this version of ClrMD keeps it elsewhere.</summary>
    internal static object? Services(ClrRuntime runtime) => typeof(ClrRuntime).GetField("_services", Hidden)?.GetValue(runtime);

    /// <summary>How many modules of <paramref name="runtime"/> have no names, since the dump lacks the runtime's record of them.</summary>
    internal static int LostModules(ClrRuntime runtime) =>
        LibraryOf(runtime) is not 0 and var library ? runtime.EnumerateModules().Count(m => ModuleMaps.LacksRecord(library, m)) : 0;

    /// <summary>
    /// Whether the dump lacks some of the types that a module defines, or their names, so a type that ClrMD does not find by its
    /// name may be one of these. Otherwise the program has not loaded it.
    /// </summary>
    internal static bool LacksTypes(ClrModule module)
    {
        ClrRuntime runtime = module.AppDomain.Runtime;
        IReadOnlyList<(ulong MethodTable, int)> types = [.. module.EnumerateTypeDefToMethodTableMap()];
        nint library = LibraryOf(runtime);
        // .NET Framework's library refuses a type of a whole dump too: that of the proxies of remoting, whose class belongs to
        // another method table.
        bool refusesSome = runtime.ClrInfo.Flavor == ClrFlavor.Desktop;
        return OfLibraries.TryGetValue(library, out FieldRecords? records)
            && records._incomplete.GetOrAdd(module.Address, _ => ModuleMaps.LacksRecord(library, module) || (!refusesSome && types.Any(t => runtime.GetTypeByMethodTable(t.MethodTable) is null)));
    }

    /// <summary>
    /// Whether a damaged dump has something else where a type of the module was, or the methods that one declares. The library ends the
    /// process that asks it about all methods of such a module.
    /// </summary>
    internal static bool LacksMethods(ClrModule module) =>
        OfLibraries.TryGetValue(LibraryOf(module.AppDomain.Runtime), out FieldRecords? records)
        && (records._memory is WalkContextReader { Repairs: { } repairs } && repairs.ModulesWithLostTypes.Contains(module.Address)
            || module.EnumerateTypeDefToMethodTableMap().Any(t => !MethodTableCheck.HasItsMethods(records._libraryMemory, t.MethodTable)));

    public void Dispose() => OfLibraries.TryRemove(KeyValuePair.Create(_library, this));

    [UnmanagedCallersOnly]
    private static int ListTypes(nint library, int list, ulong module, delegate* unmanaged<uint, ulong, nint, void> each, nint state)
    {
        try
        {
            OfLibraries.TryGetValue(library, out FieldRecords? records);
            int result = ModuleMaps.Traverse(library, records?._libraryMemory, list, module, each, state);
            if (result != Done && list == ModuleMaps.Defined)
            {
                records?._incomplete[module] = true;
            }

            return result;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Failed;
        }
    }

    [UnmanagedCallersOnly]
    private static int DescribeTable(nint library, ulong methodTable, DacProcess.MethodTableData* data) =>
        AskOfTable(library, methodTable, data) is not Done and var refused ? refused
            : IsOfNoModule(library, data) || HasLostReferences(library, methodTable, data) || IsBasedOnItself(library, methodTable, data->ParentMethodTable) ? InvalidArgument
            : Done;

    [UnmanagedCallersOnly]
    private static int NameTable(nint library, ulong methodTable, uint count, void* name, uint* needed) =>
        Refused(library, methodTable, static (records, table) => OperatingSystem.IsWindows() || MethodTableCheck.IsMadeOfTypes(records._libraryMemory, table)) is not Done and var refused ? refused
            : ((delegate* unmanaged<nint, ulong, uint, void*, uint*, int>)(*(nint**)library)[GetMethodTableName])(library, methodTable, count, name, needed);

    private static int AskOfTable(nint library, ulong methodTable, DacProcess.MethodTableData* data) =>
        AskOfTable(GetMethodTableData, library, methodTable, data, static (records, table) => OperatingSystem.IsWindows() || MethodTableCheck.IsPossible(records._libraryMemory, table));

    // The library looks up the name of a type in its module, also where what it took for a method table has none.
    private static bool IsOfNoModule(nint library, DacProcess.MethodTableData* data) =>
        data->IsFree == 0 && OfLibraries.TryGetValue(library, out FieldRecords? records) && (data->Module == 0 || records._libraryMemory.HasNoModule(data->Module));

    // ClrMD makes room for what says where the references of an object are each time that it comes to one, also when that is too
    // much to be true, until it has read it.
    private static bool HasLostReferences(nint library, ulong methodTable, DacProcess.MethodTableData* data) =>
        data->ContainsPointers != 0 && OfLibraries.TryGetValue(library, out FieldRecords? records) && !MethodTableCheck.HasPossibleReferences(records._libraryMemory, methodTable);

    /// <summary>
    /// Whether the base type of a method table's type is that type, or leads back to it. Where a dump lacks a type of the heap, what
    /// follows its objects is read as objects too, and a word there can look like the address of such a method table. ClrMD
    /// asks for each type's base type until there is none, and the process ends when the stack does.
    /// </summary>
    private static bool IsBasedOnItself(nint library, ulong methodTable, ulong baseTable)
    {
        if (!OfLibraries.TryGetValue(library, out FieldRecords? records))
        {
            return false;
        }

        DacProcess.MethodTableData data;
        int count = 0;
        // ClrMD takes the lowest bit off, which marks an object that the garbage collector has come to.
        for (ulong next = baseTable & ~1UL; next != 0 && !records._based.ContainsKey(next) && AskOfTable(library, next, &data) == Done; next = data.ParentMethodTable & ~1UL)
        {
            if (++count > MaxBaseTypes)
            {
                return true;
            }
        }

        records._based.TryAdd(methodTable, true);
        return false;
    }

    [UnmanagedCallersOnly]
    private static int CountFields(nint library, ulong methodTable, void* data)
    {
        if (OfLibraries.TryGetValue(library, out FieldRecords? records))
        {
            records._counted = methodTable;
        }

        return AskOfTable(GetMethodTableFieldData, library, methodTable, data, static (records, table) => OperatingSystem.IsWindows() || MethodTableCheck.IsPossibleOwner(records._libraryMemory, table));
    }

    private static int AskOfTable(int method, nint library, ulong methodTable, void* data, Func<FieldRecords, ulong, bool> check) =>
        Refused(library, methodTable, check) is not Done and var refused ? refused
            : ((delegate* unmanaged<nint, ulong, void*, int>)(*(nint**)library)[method])(library, methodTable, data);

    [UnmanagedCallersOnly]
    private static int DescribeMethod(nint library, ulong methodDesc, ulong address, void* data, uint count, void* earlier, uint* needed) =>
        Refused(library, methodDesc, static (records, method) => MethodTableCheck.IsPossibleMethod(records._libraryMemory, method)) is not Done and var refused ? refused
            : ((delegate* unmanaged<nint, ulong, ulong, void*, uint, void*, uint*, int>)(*(nint**)library)[GetMethodDescData])(library, methodDesc, address, data, count, earlier, needed);

    // What to answer in place of the library, or Done when it can be asked about the address.
    private static int Refused(nint library, ulong address, Func<FieldRecords, ulong, bool> check)
    {
        try
        {
            return !OfLibraries.TryGetValue(library, out FieldRecords? records) || check(records, address) ? Done : InvalidArgument;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Failed;
        }
    }

    [UnmanagedCallersOnly]
    private static int Describe(nint library, ulong field, DacProcess.FieldDescData* data)
    {
        if (Refused(library, field, static (records, field) => MethodTableCheck.IsFieldOf(records._libraryMemory, field, records._counted)
            && (OperatingSystem.IsWindows() || MethodTableCheck.IsPossibleField(records._libraryMemory, field))) is not Done and var refused)
        {
            return refused;
        }

        // The library's own table is the one that its object starts with.
        int result = ((delegate* unmanaged<nint, ulong, DacProcess.FieldDescData*, int>)(*(nint**)library)[GetFieldDescData])(library, field, data);
        try
        {
            return result == Done || data is null || !OfLibraries.TryGetValue(library, out FieldRecords? records) ? result
                : records._layout.Value?.Describe(records._memory, field) is { } described ? Give(described, data)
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
