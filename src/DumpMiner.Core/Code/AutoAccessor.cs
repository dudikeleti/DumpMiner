// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Analysis;

namespace DumpMiner.Code;

/// <summary>
/// The IL of an accessor that the C# compiler writes for a property that has none in the source. It only reads or writes the
/// field behind the property, so that the metadata tells it where a dump lacks the program's IL.
/// </summary>
internal static class AutoAccessor
{
    private const int NameLength = 4;

    /// <summary>The IL of such an accessor; null for any other method.</summary>
    public static MethodBodyCode? CodeOf(MetadataReader reader, MethodDefinitionHandle method)
    {
        MethodDefinition definition = reader.GetMethodDefinition(method);
        TypeDefinition type = reader.GetTypeDefinition(definition.GetDeclaringType());
        string name = reader.GetString(definition.Name);
        int start = name.LastIndexOf('.') + 1;
        bool isGetter = name.AsSpan(start).StartsWith("get_");
        if (!(isGetter || name.AsSpan(start).StartsWith("set_"))
            || !definition.GetCustomAttributes().Any(a => IsNamed(reader, a, "System.Runtime.CompilerServices", "CompilerGeneratedAttribute")))
        {
            return null;
        }

        string behind = $"<{name[..start]}{name[(start + NameLength)..]}>k__BackingField";
        FieldDefinitionHandle defined = type.GetFields().FirstOrDefault(f => reader.StringComparer.Equals(reader.GetFieldDefinition(f).Name, behind));
        EntityHandle field = defined.IsNil || type.GetGenericParameters().Count == 0 ? defined : OfInstantiation(reader, definition.GetDeclaringType(), behind);
        if (field.IsNil)
        {
            return null;
        }

        bool isStatic = (definition.Attributes & MethodAttributes.Static) != 0;
        OpCode access = (isGetter, isStatic) switch
        {
            (true, false) => OpCodes.Ldfld,
            (true, true) => OpCodes.Ldsfld,
            (false, false) => OpCodes.Stfld,
            (false, true) => OpCodes.Stsfld,
        };
        byte[] token = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(token, MetadataTokens.GetToken(field));
        return new MethodBodyCode([.. isStatic ? (byte[])[] : [(byte)OpCodes.Ldarg_0.Value],
            .. isGetter ? (byte[])[] : [(byte)(isStatic ? OpCodes.Ldarg_0 : OpCodes.Ldarg_1).Value],
            (byte)access.Value, .. token, (byte)OpCodes.Ret.Value], default, []);
    }

    // How the code of a generic type names its own field: as one of the type instantiated over its own parameters.
    private static EntityHandle OfInstantiation(MetadataReader reader, TypeDefinitionHandle type, string field)
    {
        int count = reader.GetTypeDefinition(type).GetGenericParameters().Count;
        return reader.MemberReferences.FirstOrDefault(h => reader.GetMemberReference(h) is { Parent: { Kind: HandleKind.TypeSpecification } parent, Name: var name }
            && reader.StringComparer.Equals(name, field) && IsOwn(reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)parent).Signature)));

        bool IsOwn(BlobReader signature)
        {
            if (signature.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance || signature.ReadCompressedInteger() is not ((int)SignatureTypeKind.Class or (int)SignatureTypeKind.ValueType)
                || signature.ReadTypeHandle() != type || signature.ReadCompressedInteger() != count)
            {
                return false;
            }

            for (int i = 0; i < count; i++)
            {
                if (signature.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeParameter || signature.ReadCompressedInteger() != i)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>Whether an attribute is of a type, by its namespace and name.</summary>
    public static bool IsNamed(MetadataReader reader, CustomAttributeHandle attribute, string space, string name)
    {
        EntityHandle constructor = reader.GetCustomAttribute(attribute).Constructor;
        EntityHandle type = constructor.Kind == HandleKind.MemberReference ? reader.GetMemberReference((MemberReferenceHandle)constructor).Parent
            : reader.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType();
        return type.Kind switch
        {
            HandleKind.TypeReference when reader.GetTypeReference((TypeReferenceHandle)type) is var reference => Is(reference.Namespace, reference.Name),
            HandleKind.TypeDefinition when reader.GetTypeDefinition((TypeDefinitionHandle)type) is var definition => Is(definition.Namespace, definition.Name),
            _ => false,
        };

        bool Is(StringHandle ofSpace, StringHandle ofName) => reader.StringComparer.Equals(ofSpace, space) && reader.StringComparer.Equals(ofName, name);
    }
}
