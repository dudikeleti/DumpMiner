// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>A method or a field that a program's code names.</summary>
internal sealed record CodeMember
{
    /// <summary>The type that declares it, as C# writes its definition: <c>System.Collections.Generic.List&lt;T&gt;</c>.</summary>
    public required string Type { get; init; }

    /// <summary>Its name in metadata, such as <c>get_Count</c> or <c>&lt;Name&gt;k__BackingField</c>.</summary>
    public required string Name { get; init; }

    /// <summary>The type of the field, or what the method returns.</summary>
    public required DeclaredType ValueType { get; init; }

    /// <summary>The types that the code which names the member makes its generic type with; empty when that is not generic.</summary>
    public ImmutableArray<DeclaredType> OfType { get; init; } = [];

    /// <summary>The types that the code which names the method makes it with; empty when it is not generic.</summary>
    public ImmutableArray<DeclaredType> OfMethod { get; init; } = [];

    /// <summary>Its <see cref="ValueType"/>, with the type that the code names in place of a type parameter.</summary>
    public DeclaredType NamedType => Named(ValueType);

    /// <summary>The parameters of the method, without <c>this</c>; empty for a field.</summary>
    public ImmutableArray<CodeParameter> Parameters { get; init; } = [];

    /// <summary>The types of <see cref="Parameters"/>, with those that the code names in place of type parameters.</summary>
    public IEnumerable<DeclaredType> NamedParameters => Parameters.Select(p => Named(p.Type));

    public required bool IsField { get; init; }

    public required bool IsStatic { get; init; }

    /// <summary>Whether a call through an object may run an override of the method.</summary>
    public bool IsVirtual { get; init; }

    /// <summary>Whether the type that declares it is a struct.</summary>
    public bool OfStruct { get; init; }

    /// <summary>Whether the type that declares it is an array, whose methods the runtime makes.</summary>
    public bool OfArray { get; init; }

    /// <summary>Whether it is the method that calls what a delegate stands for, which the runtime writes: no file has its code.</summary>
    public bool CallsDelegate => Name == "Invoke" && !OfStruct && Definition is (_, { } reader, { Kind: HandleKind.MethodDefinition } handle)
        && (reader.GetMethodDefinition((MethodDefinitionHandle)handle).ImplAttributes & MethodImplAttributes.CodeTypeMask) == MethodImplAttributes.Runtime;

    /// <summary>Whether it only reads what the reference that it gets leads to, which the compiler writes in place of the call.</summary>
    public bool IsPlainRead => this is { Type: "System.Threading.Volatile", Name: "Read", IsField: false };

    /// <summary>Whether it changes nothing where the reference that it gets leads to. Before .NET 8 the parameter of these methods is a plain "ref" too.</summary>
    public bool OnlyReads => IsPlainRead || this is { Type: "System.Threading.Interlocked", Name: "Read", IsField: false };

    /// <summary>Whether the compiler has code of its own for a method that gives back a value or a reference to one, and writes it in place of the call also where it does not optimize.</summary>
    public bool IsIntrinsic => !IsField && (Type is "System.Threading.Volatile" or "System.Threading.Interlocked" or "System.Runtime.CompilerServices.Unsafe"
        || (Name == "get_Item" && Type is "System.Span<T>" or "System.ReadOnlySpan<T>"));

    /// <summary>Whether it compares two values by an object that knows how, or by one of the two.</summary>
    public bool IsComparison => Type is "System.Collections.Generic.IEqualityComparer<T>" or "System.Collections.Generic.EqualityComparer<T>"
        or "System.Collections.Generic.IComparer<T>" or "System.Collections.Generic.Comparer<T>" or "System.IEquatable<T>" or "System.IComparable<T>";

    /// <summary>Whether it gives the result of the task, or of the awaiter of one, that it is called with.</summary>
    public bool TakesResult => this is { Name: "Await", Type: "System.Runtime.CompilerServices.AsyncHelpers" } or { Name: "get_Result", Type: "System.Threading.Tasks.Task<TResult>" or "System.Threading.Tasks.ValueTask<TResult>" }
        || (Name == "GetResult" && Type.StartsWith("System.Runtime.CompilerServices.", StringComparison.Ordinal));

    /// <summary>Whether it gives the task that it is called with in another form, such as an awaiter.</summary>
    public bool HandsOnTask => Name is "GetAwaiter" or "ConfigureAwait" or "AsTask" or "Preserve"
        && (Type.StartsWith("System.Threading.Tasks.", StringComparison.Ordinal) || Type.StartsWith("System.Runtime.CompilerServices.Configured", StringComparison.Ordinal));

    /// <summary>Whether it makes a task that has its result already, which is the argument that it is called with.</summary>
    public bool MakesTask => this is { Name: "FromResult", Type: "System.Threading.Tasks.Task" or "System.Threading.Tasks.ValueTask" }
        or { Name: ".ctor", Type: "System.Threading.Tasks.ValueTask<TResult>", Parameters: [{ Type.Kind: ClrElementType.Var }] };

    /// <summary>Whether the compiler may put the code of the method into its callers.</summary>
    public bool MayInline => !OfArray && (Definition is not (_, { } reader, { Kind: HandleKind.MethodDefinition } handle)
        || (reader.GetMethodDefinition((MethodDefinitionHandle)handle).ImplAttributes & MethodImplAttributes.NoInlining) == 0);

    /// <summary>Whether the file that defines the method has code of it. The runtime itself has the code of the others.</summary>
    public bool HasCode => Definition is (_, { } reader, { Kind: HandleKind.MethodDefinition } handle) && reader.GetMethodDefinition((MethodDefinitionHandle)handle).RelativeVirtualAddress > 0;

    /// <summary>
    /// Whether code can come to the method only by what it finds as it runs: the object, the delegate, or the types that code
    /// shared by several instantiations runs for.
    /// </summary>
    public bool IsLookedUp => IsVirtual || CallsDelegate || IsGeneric;

    /// <summary>Whether the method, or the type that declares it, has several instantiations.</summary>
    public bool IsGeneric => Definition is (_, { } reader, { Kind: HandleKind.MethodDefinition } handle)
        && reader.GetMethodDefinition((MethodDefinitionHandle)handle) is var method && (method.GetGenericParameters().Count > 0 || reader.GetTypeDefinition(method.GetDeclaringType()).GetGenericParameters().Count > 0);

    /// <summary>
    /// Whether code that several instantiations share may pass the method the types it runs for, as an argument of its own: an
    /// instance method of a class gets those of the class by the object.
    /// </summary>
    public bool MayTakeTypes => Definition is not (_, { } reader, { Kind: HandleKind.MethodDefinition } handle) || (reader.GetMethodDefinition((MethodDefinitionHandle)handle) is var method
        && (method.GetGenericParameters().Count > 0 || ((IsStatic || OfStruct) && reader.GetTypeDefinition(method.GetDeclaringType()).GetGenericParameters().Count > 0)));

    /// <summary>Where it is defined; null when the dump lacks that module, and for a method of an array.</summary>
    public (ClrModule Module, MetadataReader Reader, EntityHandle Handle)? Definition { get; init; }

    public bool ReturnsNothing => ValueType.Kind == ClrElementType.Void;

    /// <summary>The name a program's source has for it: the property of a getter or of a backing field, the parameter of a primary constructor, else its own.</summary>
    public string SourceName => PropertyName ?? (IsField ? HeapGraph.FieldName(Name) : Name);

    /// <summary>The property that a getter reads or a backing field stands behind; null for any other member.</summary>
    public string? PropertyName =>
        IsField ? HeapGraph.PropertyOf(Name)
        : Name.StartsWith("get_", StringComparison.Ordinal) ? Name["get_".Length..]
        : Name.LastIndexOf(".get_", StringComparison.Ordinal) is > 0 and var explicitly ? Name[(explicitly + ".get_".Length)..]
        : null;

    /// <summary>Whether it is a field of a class that only code of the module which declares it can name.</summary>
    public bool IsHidden => IsField && !OfStruct && Definition is (_, { } reader, { Kind: HandleKind.FieldDefinition } handle)
        && (reader.GetFieldDefinition((FieldDefinitionHandle)handle).Attributes & FieldAttributes.FieldAccessMask) is not (FieldAttributes.Public or FieldAttributes.Family or FieldAttributes.FamORAssem);

    /// <summary>Whether it is a field that only a constructor sets.</summary>
    public bool IsReadOnly => IsField && Definition is (_, { } reader, { Kind: HandleKind.FieldDefinition } handle)
        && (reader.GetFieldDefinition((FieldDefinitionHandle)handle).Attributes & FieldAttributes.InitOnly) != 0;

    /// <summary>Whether it is a field of an object that the compiler makes for the variables a lambda or a local function captures.</summary>
    public bool OfClosure => IsField && Declaring.StartsWith("<>c__DisplayClass", StringComparison.Ordinal);

    /// <summary>Whether it is a field of the state machine that the compiler makes of a method that stops and goes on.</summary>
    public bool OfStateMachine => IsField && Declaring is ['<', not '>', ..];

    /// <summary>Whether it is a field in which the compiler of C# or Visual Basic keeps a delegate that it makes once.</summary>
    public bool KeepsDelegate => IsField && (Name.StartsWith("<>9__", StringComparison.Ordinal) || Name.StartsWith("$I", StringComparison.Ordinal) || Declaring is "<>O" || Declaring.StartsWith("<>O<"));

    // The last part of the name of a nested type.
    private ReadOnlySpan<char> Declaring => Type.AsSpan(Type.LastIndexOf('+') + 1);

    public bool IsConstructor => Name == ".ctor";

    public override string ToString() => $"{Type}.{Name}";

    private DeclaredType Named(DeclaredType type) => (type.Kind switch { ClrElementType.Var => OfType, ClrElementType.MVar => OfMethod, _ => [] }) is { IsEmpty: false } named
        && type.Parameter is { } position && position < named.Length ? named[position] : type;

    /// <summary>Whether both are the same definition, or, when one of them is not found, read the same.</summary>
    public bool Is(CodeMember other) => Definition is (var module, _, var handle) && other.Definition is (var otherModule, _, var otherHandle)
        ? module.Address == otherModule.Address && handle == otherHandle
        : Type == other.Type && Name == other.Name && Parameters.Length == other.Parameters.Length;

    /// <summary>Whether the member is the method the runtime describes as <paramref name="method"/>.</summary>
    public bool Is(ClrMethod method) => Definition is (var module, _, var handle)
        && module.Address == method.Type.Module.Address && MetadataTokens.GetToken(handle) == method.MetadataToken;

    /// <summary>
    /// The name of a type as C# writes its definition, a nested type after a plus sign, with the types that a generic one is
    /// made with, or, without <paramref name="arguments"/>, with its own parameters.
    /// </summary>
    public static string TypeName(MetadataReader reader, TypeDefinitionHandle handle, params ReadOnlySpan<string> arguments)
    {
        TypeDefinition type = reader.GetTypeDefinition(handle);
        ImmutableArray<string> parameters = arguments.IsEmpty ? [.. type.GetGenericParameters().Select(p => reader.GetString(reader.GetGenericParameter(p).Name))] : [.. arguments];
        int taken = 0;
        List<string> parts = [];
        for (TypeDefinitionHandle at = handle; !at.IsNil; at = reader.GetTypeDefinition(at).GetDeclaringType())
        {
            TypeDefinition part = reader.GetTypeDefinition(at);
            parts.Insert(0, part.Namespace.IsNil ? reader.GetString(part.Name) : $"{reader.GetString(part.Namespace)}.{reader.GetString(part.Name)}");
        }

        // A type nested in a generic one repeats the outer type's parameters before its own.
        for (int i = 0; i < parts.Count; i++)
        {
            if (parts[i].LastIndexOf('`') is > 0 and var tick && int.TryParse(parts[i].AsSpan(tick + 1), out int arity) && taken + arity <= parameters.Length)
            {
                parts[i] = $"{parts[i][..tick]}<{string.Join(", ", parameters.Skip(taken).Take(arity))}>";
                taken += arity;
            }
        }

        return string.Join('+', parts);
    }
}

/// <summary>A parameter of a method.</summary>
/// <param name="Name">Its name; empty when the metadata gives none.</param>
/// <param name="Type">Its type.</param>
/// <param name="Attributes">Its attributes, which tell an <c>out</c> parameter from a <c>ref</c> one.</param>
internal sealed record CodeParameter(string Name, DeclaredType Type, ParameterAttributes Attributes)
{
    /// <summary>Whether a call always writes the variable passed.</summary>
    public bool IsOut => Type.Kind == ClrElementType.ByRef && (Attributes & ParameterAttributes.Out) != 0 && (Attributes & ParameterAttributes.In) == 0;

    /// <summary>Whether a call can write the variable passed.</summary>
    public bool IsRef => Type.Kind == ClrElementType.ByRef && (Attributes & ParameterAttributes.In) == 0;
}
