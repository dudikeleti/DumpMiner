// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.CompilerServices;
using DumpMiner.Code;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Names for the types and methods that the runtime's library does not name, since neither the dump nor this machine has the
/// metadata of a module. The library then names nothing that is made with one of that module's types either, such as a
/// <c>List</c> of the program's orders, although the metadata of <c>List</c> is there.
/// </summary>
internal sealed class MetadataNames
{
    private static readonly ConditionalWeakTable<ClrRuntime, MetadataNames> OfRuntimes = [];

    // A method table starts with numbers (methodtable.h), and pointers follow: the fifth is that of a generic type's
    // dictionaries, or the handle of an array's elements, and the sixth that of the interfaces.
    private const ulong InterfaceCountAt = 14, PointersAt = 16;
    private const int MadeWithAt = 4, InterfacesAt = 5;

    // The bits of a handle: one for the address of a handle, and one for a type with a description in place of a method table.
    private const ulong Indirect = 1, Described = 2;

    // The virtual methods of System.Object, which the count of a type's methods has too.
    private const int MethodsOfObject = 4;

    // More than any type has: other numbers are not those of a generic type.
    private const int MaxTypes = 64;

    // More arrays of arrays than a program has: damaged memory can go round in a circle.
    private const int MaxArrays = 16;

    private readonly nint _library;
    private readonly Lazy<FieldRecordLayout?> _layout;
    private readonly TokenLookup _modules;
    private readonly ConcurrentDictionary<ulong, string?> _types = [];
    private readonly ConcurrentDictionary<ulong, LambdaClass> _lambdaClasses = [];
    private readonly Lock _reading = new();

    private MetadataNames(DumpSession session, ClrRuntime runtime)
    {
        _library = FieldRecords.LibraryOf(runtime);
        _layout = new Lazy<FieldRecordLayout?>(() => _library == 0 ? null : FieldRecordLayout.Of(runtime, _library));
        _modules = new TokenLookup(session, runtime);
    }

    /// <summary>Makes the names of a dump's runtime known, for as long as the runtime is used.</summary>
    public static void Add(DumpSession session, ClrRuntime runtime) => OfRuntimes.Add(runtime, new MetadataNames(session, runtime));

    /// <summary>
    /// The name of a type that has none: <c>System.Collections.Generic.List&lt;Shop.dll!0x02000016&gt;</c>, with the module
    /// and the token of each type whose metadata is missing. Null for a type that the program made while it ran.
    /// </summary>
    public static string? Of(ClrType type) => type.Module is not { IsDynamic: false } || !OfRuntimes.TryGetValue(type.Heap.Runtime, out MetadataNames? names) ? null
        : names._types.GetOrAdd(type.MethodTable, static (_, of) => of.names.NameOf(of.type), (names, type));

    /// <summary>The name that <see cref="Of(ClrType)"/> would give a type if the runtime's library named none.</summary>
    internal static string? WithoutLibrary(ClrType type) => OfRuntimes.TryGetValue(type.Heap.Runtime, out MetadataNames? names) ? names.NameOf(type) : null;

    /// <summary>The name of a method that has none, without its type; null when the metadata of its module is missing or damaged.</summary>
    public static string? Of(ClrMethod method) => OfRuntimes.TryGetValue(method.Type.Heap.Runtime, out MetadataNames? names) ? names.NameOf(method) : null;

    /// <summary>The file that would name a method, when neither the dump nor this machine has it; null for a method that has its name.</summary>
    public static string? MissingFileOf(ClrMethod method) => !ClrMapping.IsNamed(method) && method.Type.Module is { IsDynamic: false } module
        && OfRuntimes.TryGetValue(method.Type.Heap.Runtime, out MetadataNames? names) && names.Reader(module) is null ? CodeTarget.FileName(module) : null;

    /// <summary>
    /// The file that would name a type, when neither the dump nor this machine has it: that of the type itself, not of the types
    /// it is made with. Null for a type that has its name, and for one that the program made while it ran.
    /// </summary>
    public static string? MissingFileOf(ClrType type) => type.Name is null && !type.IsArray && type.Module is { IsDynamic: false } module
        && OfRuntimes.TryGetValue(type.Heap.Runtime, out MetadataNames? names) && names.Reader(module) is null ? CodeTarget.FileName(module) : null;

    /// <summary>
    /// Whether a type is a class that the C# compiler makes for lambdas, told without its name by how the runtime describes it: a
    /// private class in another one, sealed, that has no base class and no interface, and whose fields are all public. Few
    /// programs write such a class.
    /// </summary>
    public static LambdaClass LambdaClassOf(ClrType type) => type.IsValueType || type.IsArray || !OfRuntimes.TryGetValue(type.Heap.Runtime, out MetadataNames? names) ? LambdaClass.None
        : names._lambdaClasses.GetOrAdd(type.MethodTable, static (_, of) => of.names.ReadLambdaClass(of.type), (names, type));

    /// <summary>Whether a type implements an interface whose name starts so, from its method table (methodtable.h), which has those of its base types too.</summary>
    public static bool Implements(ClrType type, string prefix)
    {
        ClrRuntime runtime = type.Heap.Runtime;
        IDataReader memory = runtime.DataTarget.DataReader;
        ulong pointer = (ulong)memory.PointerSize;
        return memory.Read(type.MethodTable + InterfaceCountAt, out ushort count) && ReadPointerAt(type, InterfacesAt) is { } map
            && Enumerable.Range(0, count).Any(i => memory.ReadPointer(map + ((ulong)i * pointer), out ulong implemented)
                && runtime.GetTypeByMethodTable(implemented)?.DisplayName?.StartsWith(prefix, StringComparison.Ordinal) == true);
    }

    private LambdaClass ReadLambdaClass(ClrType type)
    {
        // The compiler still marks the class of lambdas that capture nothing as serializable, a flag that .NET has made obsolete.
        const TypeAttributes OfLambdas = TypeAttributes.NestedPrivate | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit, Serializable = (TypeAttributes)0x2000;
        return type.BaseType is { Name: "System.Object" }
            && _layout.Value is { } layout && DacProcess.MethodTableAt(_library, type.MethodTable) is { Interfaces: 0, FirstField: not 0, InstanceFields: { } fields, StaticFields: { } statics } table
            && ((TypeAttributes)table.Attributes & ~Serializable) == OfLambdas
            && layout.ArePublic(type.Heap.Runtime.DataTarget.DataReader, table.FirstField, fields + statics)
            ? (fields, statics, HasMethods: table.Methods > MethodsOfObject + 1) switch
            {
                ( > 0, 0, true) => LambdaClass.Capturing,
                ( > 0, 0, false) => LambdaClass.Variables,
                (0, > 0, _) => LambdaClass.Shared,
                _ => LambdaClass.None,
            }
            : LambdaClass.None;
    }

    private string? NameOf(ClrMethod method)
    {
        try
        {
            return Reader(method.Type.Module) is { } reader && TokenLookup.Has(reader, method.MetadataToken) && MetadataTokens.EntityHandle(method.MetadataToken) is { Kind: HandleKind.MethodDefinition } handle
                ? reader.GetString(reader.GetMethodDefinition((MethodDefinitionHandle)handle).Name)
                : null;
        }
        catch (Exception ex) when (DumpOrigin.IsDamage(ex))
        {
            return null;
        }
    }

    private string? NameOf(ClrType type)
    {
        try
        {
            // A damaged record of a type can lead to an empty text.
            return Name(type) is { Length: > 0 } name ? name : null;
        }
        catch (Exception ex) when (DumpOrigin.IsDamage(ex) || DumpSession.ClrMDFailure(ex) is not null)
        {
            return null;
        }
    }

    private string? Name(ClrType type)
    {
        if (type.IsArray)
        {
            // Past the header, an array holds the length and the lower bound of each dimension, unless it is a plain one.
            int dimensions = type.ElementType == ClrElementType.SZArray ? 0 : (type.StaticSize - (3 * type.Heap.Runtime.DataTarget.DataReader.PointerSize)) / 8;
            string element = (ReadPointerAt(type, MadeWithAt) is { } made ? NameOfHandle(type.Heap.Runtime, made) : null) ?? type.ComponentType?.DisplayName ?? "?";
            return $"{element}[{(dimensions == 1 ? "*" : new string(',', Math.Max(0, dimensions - 1)))}]";
        }

        string?[] arguments = MadeWith(type);
        if (Reader(type.Module) is not { } reader)
        {
            // Without the metadata, nothing else tells whether the type is generic.
            string made = arguments.Length == 0 || arguments.Contains(null) ? "" : $"<{string.Join(", ", arguments)}>";
            return (type.MetadataToken & 0xffffff) == 0 ? null : $"{CodeTarget.FileName(type.Module)}!0x{type.MetadataToken:x8}{made}";
        }

        if (!TokenLookup.Has(reader, type.MetadataToken) || MetadataTokens.EntityHandle(type.MetadataToken) is not { Kind: HandleKind.TypeDefinition } handle)
        {
            return null;
        }

        int parameters = reader.GetTypeDefinition((TypeDefinitionHandle)handle).GetGenericParameters().Count;
        return CodeMember.TypeName(reader, (TypeDefinitionHandle)handle, [.. Enumerable.Range(0, parameters).Select(i => (parameters == arguments.Length ? arguments[i] : null) ?? "?")]);
    }

    /// <summary>
    /// The names of the types that a generic one is made with, from its method table (methodtable.h): its last dictionary starts
    /// with them, and two numbers right before the dictionaries say how many of each there are.
    /// </summary>
    private static string?[] MadeWith(ClrType type)
    {
        ClrRuntime runtime = type.Heap.Runtime;
        IDataReader memory = runtime.DataTarget.DataReader;
        ulong size = (ulong)memory.PointerSize;
        if (ReadPointerAt(type, MadeWithAt) is not { } dictionaries
            || dictionaries < size
            || !memory.Read(dictionaries - 4, out ushort count) || !memory.Read(dictionaries - 2, out ushort types)
            || count is 0 or > MaxTypes || types is 0 or > MaxTypes
            || !memory.ReadPointer(dictionaries + ((count - 1UL) * size), out ulong last))
        {
            return [];
        }

        return [.. Enumerable.Range(0, types).Select(i => memory.ReadPointer(last + ((ulong)i * size), out ulong handle) ? NameOfHandle(runtime, handle) : null)];
    }

    /// <summary>
    /// The name of the type that a handle of the runtime stands for (typehandle.h), "?" for one without a name. Null for one that
    /// is no class or struct, such as a pointer.
    /// </summary>
    private static string? NameOfHandle(ClrRuntime runtime, ulong handle)
    {
        IDataReader memory = runtime.DataTarget.DataReader;
        for (int arrays = 0; arrays < MaxArrays; arrays++)
        {
            // In the native images of .NET Framework, one for a type of another library is the address of where that type's is.
            if ((handle & Indirect) != 0 && !memory.ReadPointer(handle - Indirect, out handle))
            {
                return null;
            }

            if ((handle & Described) == 0)
            {
                return handle != 0 && runtime.GetTypeByMethodTable(handle) is { } type ? (type.DisplayName ?? "?") + string.Concat(Enumerable.Repeat("[]", arrays)) : null;
            }

            // Only .NET Framework describes an array so (typedesc.h): what it is, its method table, and the handle of its elements.
            ulong described = handle - Described;
            if (!memory.Read(described, out byte kind) || (ClrElementType)kind != ClrElementType.SZArray || !memory.ReadPointer(described + (2 * (ulong)memory.PointerSize), out handle))
            {
                return null;
            }
        }

        return null;
    }

    private static ulong? ReadPointerAt(ClrType type, int number)
    {
        IDataReader memory = type.Heap.Runtime.DataTarget.DataReader;
        return memory.ReadPointer(type.MethodTable + PointersAt + ((ulong)number * (ulong)memory.PointerSize), out ulong pointer) ? pointer : null;
    }

    private MetadataReader? Reader(ClrModule module)
    {
        lock (_reading)
        {
            return _modules.Reader(module);
        }
    }
}

/// <summary>What a class that the C# compiler made is for.</summary>
internal enum LambdaClass
{
    /// <summary>It is none that the compiler makes for lambdas.</summary>
    None,

    /// <summary>One object of it is made each time a lambda is, and holds what the lambda captured.</summary>
    Capturing,

    /// <summary>
    /// It has no method but its constructor: it holds the variables of a block around that of a lambda, or it is a class for
    /// values that the program wrote. Nothing but its name tells the two apart.
    /// </summary>
    Variables,

    /// <summary>It has the lambdas that capture nothing, and one object in a static field.</summary>
    Shared,
}
