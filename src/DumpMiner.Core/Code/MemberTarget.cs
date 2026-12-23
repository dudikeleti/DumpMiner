// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>What code that names a member, or one of its accessors, does with it.</summary>
internal enum MemberAccess
{
    /// <summary>Nothing: it names something else.</summary>
    None,

    /// <summary>It reads the field, or calls the method whose result counts.</summary>
    Read,

    /// <summary>It stores to the field.</summary>
    Write,

    /// <summary>It takes the address of the field, to read or to write through it.</summary>
    Address,
}

/// <summary>
/// A field, or a method whose result counts, with everything that code calls it by: a property that only reads or writes the
/// field, and the declarations that the property or the method implements.
/// </summary>
internal sealed class MemberTarget
{
    private readonly HashSet<(ulong Module, EntityHandle Handle)> _readers = [];
    private readonly HashSet<(ulong Module, EntityHandle Handle)> _writers = [];

    private MemberTarget(CodeMember member, ClrModule module, MetadataReader reader, EntityHandle handle) => (Member, Module, Reader, Handle) = (member, module, reader, handle);

    /// <summary>The field, or the method.</summary>
    public CodeMember Member { get; }

    /// <summary>The module that defines it.</summary>
    public ClrModule Module { get; }

    /// <summary>The metadata of the module.</summary>
    public MetadataReader Reader { get; }

    /// <summary>Its definition in the module.</summary>
    public EntityHandle Handle { get; }

    /// <summary>Whether what it has when it has nothing is the number 0.</summary>
    public bool IsNumber => Member.ValueType.Kind is >= ClrElementType.Char and <= ClrElementType.UInt64 or ClrElementType.NativeInt or ClrElementType.NativeUInt;

    /// <summary>Whether it is a <c>T?</c> of a struct, whose empty value is no reference.</summary>
    public bool IsNullable => Member.ValueType is { Kind: not ClrElementType.Class, Name: var name } && name.StartsWith("System.Nullable<", StringComparison.Ordinal);

    /// <summary>Whether it can have no value that the code using it needs: a null, an empty <c>T?</c>, or a zero that a division refuses.</summary>
    public bool CanBeMissing => Member.ValueType.IsReference || Member.ValueType.Kind is ClrElementType.Var or ClrElementType.MVar || IsNullable || IsNumber;

    /// <summary>The names that code can call it by in metadata.</summary>
    public IReadOnlySet<string> Names { get; private set; } = new HashSet<string>();

    /// <summary>The field or method that a definition names, with its accessors.</summary>
    /// <param name="code">Reads the code of the dump.</param>
    /// <param name="member">The member; one whose definition is known.</param>
    public static MemberTarget Of(CodeReader code, CodeMember member)
    {
        if (member.Definition is not (var module, var reader, var handle))
        {
            throw new ArgumentException($"The module that defines {member} is not known.", nameof(member));
        }

        var target = new MemberTarget(member, module, reader, handle);
        HashSet<string> names = [member.Name];
        if (!member.IsField)
        {
            Add(target._readers, names, code, module, reader, (MethodDefinitionHandle)handle);
        }
        else
        {
            foreach (MethodDefinitionHandle method in reader.GetTypeDefinition(reader.GetFieldDefinition((FieldDefinitionHandle)handle).GetDeclaringType()).GetMethods())
            {
                if (IsAccessor(reader.GetString(reader.GetMethodDefinition(method).Name)) && AccessorOf(code, module, reader, method, member) is { } writes)
                {
                    Add(writes ? target._writers : target._readers, names, code, module, reader, method);
                }
            }
        }

        target.Names = names;
        return target;
    }

    /// <summary>What an operation does with the member; <see cref="MemberAccess.None"/> when it names another one.</summary>
    /// <param name="named">The field or the method that the operation names.</param>
    /// <param name="operation">The operation's code.</param>
    public MemberAccess Access(CodeMember named, OpCode operation)
    {
        if (named.Definition is not (var module, _, var handle))
        {
            return MemberAccess.None;
        }

        if (named.IsField)
        {
            return !Member.IsField || !named.Is(Member) ? MemberAccess.None
                : operation == OpCodes.Ldfld || operation == OpCodes.Ldsfld ? MemberAccess.Read
                : operation == OpCodes.Stfld || operation == OpCodes.Stsfld ? MemberAccess.Write
                : operation == OpCodes.Ldflda || operation == OpCodes.Ldsflda ? MemberAccess.Address
                : MemberAccess.None;
        }

        return operation != OpCodes.Call && operation != OpCodes.Callvirt ? MemberAccess.None
            : _readers.Contains((module.Address, handle)) ? MemberAccess.Read
            : _writers.Contains((module.Address, handle)) ? MemberAccess.Write
            : MemberAccess.None;
    }

    /// <summary>Whether a definition is the member itself, one of its accessors, or a declaration that they implement.</summary>
    public bool IsReached(CodeMember named) => named.Definition is (var module, _, var handle)
        && (named.IsField ? Member.IsField && named.Is(Member) : IsReached(module, (MethodDefinitionHandle)handle));

    /// <summary>Whether a method is one that code calls the member by.</summary>
    public bool IsReached(ClrModule module, MethodDefinitionHandle method) => _readers.Contains((module.Address, method)) || _writers.Contains((module.Address, method));

    /// <summary>Whether a method is an accessor that does nothing but read or write the field, so that its callers are what counts.</summary>
    public bool IsAccessor(ClrModule module, MethodDefinitionHandle method) => Member.IsField && IsReached(module, method);

    private static bool IsAccessor(string name) => name.StartsWith("get_", StringComparison.Ordinal) || name.StartsWith("set_", StringComparison.Ordinal)
        || name.Contains(".get_", StringComparison.Ordinal) || name.Contains(".set_", StringComparison.Ordinal);

    // Whether a method only writes the field, or only reads it; null when it does anything else.
    private static bool? AccessorOf(CodeReader code, ClrModule module, MetadataReader reader, MethodDefinitionHandle handle, CodeMember field)
    {
        if (code.Method(module, reader, handle) is not { } method)
        {
            return null;
        }

        bool? writes = null;
        foreach (ILOperation operation in method.Operations)
        {
            switch (operation.Code?.Name)
            {
                case "ldfld" or "ldsfld" or "stfld" or "stsfld" when writes is null && code.Member(method, (int)operation.Operand)?.Is(field) == true:
                    writes = operation.Code.Value.Name!.StartsWith("st", StringComparison.Ordinal);
                    break;
                case "nop" or "ret" or "volatile." or "ldarg.0" or "ldarg.1" or "stloc.0" or "ldloc.0" or "br" or "br.s":
                    break;
                default:
                    return null;
            }
        }

        return writes;
    }

    private static void Add(HashSet<(ulong, EntityHandle)> to, HashSet<string> names, CodeReader code, ClrModule module, MetadataReader reader, MethodDefinitionHandle method)
    {
        foreach ((ClrModule declaring, MetadataReader declaringReader, MethodDefinitionHandle declaration) in Declarations(code, module, reader, method).Prepend((module, reader, method)))
        {
            to.Add((declaring.Address, declaration));
            names.Add(declaringReader.GetString(declaringReader.GetMethodDefinition(declaration).Name));
        }
    }

    /// <summary>The declarations that a method implements: those it overrides, and those of the interfaces of its type.</summary>
    public static IEnumerable<(ClrModule Module, MetadataReader Reader, MethodDefinitionHandle Method)> Declarations(CodeReader code, ClrModule module, MetadataReader reader, MethodDefinitionHandle method)
    {
        MethodDefinition definition = reader.GetMethodDefinition(method);
        if ((definition.Attributes & MethodAttributes.Virtual) == 0)
        {
            yield break;
        }

        TypeDefinition type = reader.GetTypeDefinition(definition.GetDeclaringType());
        string name = reader.GetString(definition.Name);
        int parameters = Parameters(reader, definition);
        foreach (MethodImplementationHandle explicitly in type.GetMethodImplementations())
        {
            MethodImplementation implementation = reader.GetMethodImplementation(explicitly);
            if (implementation.MethodBody == method && code.Defined(module, reader, implementation.MethodDeclaration)?.Definition is (var declaring, var declaringReader, { Kind: HandleKind.MethodDefinition } declared))
            {
                yield return (declaring, declaringReader, (MethodDefinitionHandle)declared);
            }
        }

        foreach (InterfaceImplementationHandle implemented in type.GetInterfaceImplementations())
        {
            if (code.Definition(module, reader, reader.GetInterfaceImplementation(implemented).Interface) is (var declaring, var declaringReader, var contract)
                && Find(declaringReader, contract, name, parameters) is { } declared)
            {
                yield return (declaring, declaringReader, declared);
            }
        }

        bool overrides = (definition.Attributes & MethodAttributes.NewSlot) == 0;
        (ClrModule Module, MetadataReader Reader, TypeDefinitionHandle Type)? at = overrides ? code.Definition(module, reader, type.BaseType) : null;
        for (int steps = 0; at is (var baseModule, var baseReader, var baseType) && steps < MaxBaseTypes; steps++)
        {
            if (Find(baseReader, baseType, name, parameters) is { } overridden)
            {
                yield return (baseModule, baseReader, overridden);
                if ((baseReader.GetMethodDefinition(overridden).Attributes & MethodAttributes.NewSlot) != 0)
                {
                    yield break;
                }
            }

            at = code.Definition(baseModule, baseReader, baseReader.GetTypeDefinition(baseType).BaseType);
        }
    }

    // More base types than any program has: damaged metadata can name a type as its own base.
    private const int MaxBaseTypes = 64;

    // The virtual method of a type by its name and the number of its parameters.
    private static MethodDefinitionHandle? Find(MetadataReader reader, TypeDefinitionHandle type, string name, int parameters)
    {
        foreach (MethodDefinitionHandle handle in reader.GetTypeDefinition(type).GetMethods())
        {
            MethodDefinition method = reader.GetMethodDefinition(handle);
            if ((method.Attributes & MethodAttributes.Virtual) != 0 && reader.StringComparer.Equals(method.Name, name) && Parameters(reader, method) == parameters)
            {
                return handle;
            }
        }

        return null;
    }

    /// <summary>How many parameters a method has, by its signature.</summary>
    public static int Parameters(MetadataReader reader, MethodDefinition method)
    {
        BlobReader signature = reader.GetBlobReader(method.Signature);
        if (signature.ReadSignatureHeader().IsGeneric)
        {
            signature.ReadCompressedInteger();
        }

        return signature.ReadCompressedInteger();
    }
}
