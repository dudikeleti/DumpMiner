// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.CompilerServices;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.AbstractDac;

namespace DumpMiner.Analysis;

/// <summary>
/// The types of struct fields, with what a module's metadata declares a field as where the runtime's data access library
/// gives no type: on Windows, that of .NET 10 gives none for a struct whose type arguments are primitive types, as
/// <c>int?</c>.
/// </summary>
internal sealed class FieldSignatures(DumpSession session)
{
    // ELEMENT_TYPE_VALUETYPE (ECMA-335 II.23.1.16).
    private const int ValueType = 0x11;

    private readonly TokenLookup _lookup = new(session, session.Runtime!);
    private readonly Dictionary<(ulong MethodTable, int Token), ClrType?> _types = [];
    private Dictionary<string, int>? _nullableFields;

    /// <summary>
    /// The type that describes what a field holds, the same whatever was read from the dump before; null when nothing
    /// describes it. For a struct it is the type the data access library gives, which for a generic one can be the
    /// instantiation that all reference types share, laid out as the field's own. When the library gives none, it is the
    /// definition the metadata names, which <see cref="ObjectReader.IsOtherLayout"/> tells from an instantiation.
    /// </summary>
    /// <remarks>
    /// In both cases <see cref="ClrField.Type"/> is the instantiation of the declared name only once something else led
    /// ClrMD to it. Before that it is the definition, or <see cref="object"/> for a definition in another module.
    /// </remarks>
    public ClrType? TypeOf(ClrField field)
    {
        if (field.ElementType != ClrElementType.Struct || field.ContainingType is not { } containing)
        {
            return field.Type;
        }

        if (!_types.TryGetValue((containing.MethodTable, field.Token), out ClrType? type))
        {
            type = InfoOf(field).MethodTable is not 0 and var given ? containing.Heap.GetTypeByMethodTable(given) : Definition(field);
            _types.Add((containing.MethodTable, field.Token), type);
        }

        return type;
    }

    /// <summary>
    /// What a field holds. The runtime says <c>System.Void</c> of a reference whose declared type it never loaded, and ClrMD
    /// takes that for a struct, which no field can be of.
    /// </summary>
    public static ClrElementType KindOf(ClrField field) =>
        field.ElementType == ClrElementType.Struct && InfoOf(field).MethodTable is not 0 and var given && field.ContainingType?.Heap.GetTypeByMethodTable(given) is { DisplayName: "System.Void" }
            ? ClrElementType.Class
            : field.ElementType;

    /// <summary>Whether the runtime does not name the type of a field that holds a reference, as it never loaded it: ClrMD then says <c>Object</c>, or <c>System.Void</c>.</summary>
    public static bool LacksType(ClrField field) => KindOf(field) == ClrElementType.Class && (field.ElementType == ClrElementType.Struct || field.Type is not { MethodTable: not 0 });

    /// <summary>Whether a type is the instantiation that all reference types share, which the runtime names by a type of its own.</summary>
    public static bool IsShared(ClrType type) => type.Name?.Contains("System.__Canon", StringComparison.Ordinal) == true;

    // What the data access library says of the field, which ClrMD keeps to itself.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_FieldInfo")]
    private static extern FieldInfo InfoOf(ClrField field);

    /// <summary>The struct type the metadata declares a field as, or the generic one it declares an instantiation of; null when neither the dump nor a file of the same build has the metadata, or the dump lacks the type.</summary>
    internal ClrType? Definition(ClrField field)
    {
        if (field.ContainingType is not { Module: { } module } containing || _lookup.Reader(module) is not { } metadata)
        {
            return null;
        }

        try
        {
            BlobReader signature = SignatureOf(metadata, field);
            if (signature.ReadSignatureHeader().Kind != SignatureKind.Field)
            {
                return null;
            }

            int code = signature.ReadCompressedInteger();
            if (code == (int)SignatureTypeCode.GenericTypeInstance)
            {
                code = signature.ReadCompressedInteger();
            }

            return code == ValueType && _lookup.Definition(module, metadata, signature.ReadTypeHandle()) is (var defining, var token)
                && defining.EnumerateTypeDefToMethodTableMap().FirstOrDefault(p => p.Token == token).MethodTable is not 0 and var methodTable
                    ? containing.Heap.GetTypeByMethodTable(methodTable)
                    : null;
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidCastException)
        {
            return null;
        }
    }

    private static BlobReader SignatureOf(MetadataReader metadata, ClrField field) =>
        metadata.GetBlobReader(metadata.GetFieldDefinition((FieldDefinitionHandle)MetadataTokens.EntityHandle(field.Token)).Signature);

    /// <summary>The type argument T of a field declared as <c>T?</c>, a primitive type; null for any other field, and when neither the dump nor a file of the same build has the metadata.</summary>
    public ClrElementType? NullablePrimitive(ClrInstanceField field)
    {
        if (field.ContainingType?.Module is not { } module || _lookup.Reader(module) is not { } metadata)
        {
            return null;
        }

        try
        {
            BlobReader signature = SignatureOf(metadata, field);
            if (signature.ReadSignatureHeader().Kind != SignatureKind.Field
                || signature.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance
                || signature.ReadCompressedInteger() != ValueType
                || !IsNullable(metadata, signature.ReadTypeHandle())
                || signature.ReadCompressedInteger() != 1)
            {
                return null;
            }

            // The metadata and the runtime number the primitive types alike.
            SignatureTypeCode argument = signature.ReadSignatureTypeCode();
            return argument is (>= SignatureTypeCode.Boolean and <= SignatureTypeCode.Double) or SignatureTypeCode.IntPtr or SignatureTypeCode.UIntPtr ? (ClrElementType)argument : null;
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidCastException)
        {
            return null;
        }
    }

    /// <summary>The metadata token of a field of <c>T?</c>, the same whatever T is; null when neither the dump nor a file of the same build has the core library's metadata.</summary>
    public int? NullableFieldToken(string name)
    {
        if (_nullableFields is null)
        {
            _nullableFields = [];
            if (session.Runtime?.BaseClassLibrary is { } coreLibrary && _lookup.Reader(coreLibrary) is { } metadata)
            {
                foreach (FieldDefinitionHandle field in metadata.TypeDefinitions.Where(type => IsNullable(metadata, type)).SelectMany(type => metadata.GetTypeDefinition(type).GetFields()))
                {
                    _nullableFields.Add(metadata.GetString(metadata.GetFieldDefinition(field).Name), MetadataTokens.GetToken(field));
                }
            }
        }

        return _nullableFields.TryGetValue(name, out int token) ? token : null;
    }

    private static bool IsNullable(MetadataReader metadata, EntityHandle type)
    {
        (StringHandle ns, StringHandle name) = type.Kind switch
        {
            HandleKind.TypeReference when metadata.GetTypeReference((TypeReferenceHandle)type) is var reference => (reference.Namespace, reference.Name),
            HandleKind.TypeDefinition when metadata.GetTypeDefinition((TypeDefinitionHandle)type) is var definition => (definition.Namespace, definition.Name),
            _ => default,
        };
        return metadata.StringComparer.Equals(ns, "System") && metadata.StringComparer.Equals(name, "Nullable`1");
    }
}
