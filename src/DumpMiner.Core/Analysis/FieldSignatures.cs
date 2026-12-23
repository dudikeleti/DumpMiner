// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// What a module's metadata declares a field as, for a struct whose type the runtime's data access library does not give:
/// on Windows, that of .NET 10 gives none for a struct whose type arguments are primitive types, as <c>int?</c>.
/// </summary>
internal sealed class FieldSignatures(DumpSession session)
{
    // ELEMENT_TYPE_VALUETYPE (ECMA-335 II.23.1.16).
    private const int ValueType = 0x11;

    private readonly Dictionary<ulong, MetadataReader?> _metadata = [];

    /// <summary>The type argument T of a field declared as <c>T?</c>, a primitive type; null for any other field, and when neither the dump nor a file of the same build has the metadata.</summary>
    public ClrElementType? NullablePrimitive(ClrInstanceField field)
    {
        if (field.ContainingType?.Module is not { } module || MetadataOf(module) is not { } metadata)
        {
            return null;
        }

        try
        {
            BlobReader signature = metadata.GetBlobReader(metadata.GetFieldDefinition((FieldDefinitionHandle)MetadataTokens.EntityHandle(field.Token)).Signature);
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

    // From the dump, else from a file of the same build; null when neither has it.
    private MetadataReader? MetadataOf(ClrModule module)
    {
        if (!_metadata.TryGetValue(module.Address, out MetadataReader? metadata))
        {
            metadata = module.IsDynamic ? null : new ModuleSources(session, module).Metadata()?.Provider.GetMetadataReader();
            _metadata.Add(module.Address, metadata);
        }

        return metadata;
    }
}
