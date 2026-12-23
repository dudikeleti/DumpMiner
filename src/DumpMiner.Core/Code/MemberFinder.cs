// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>Finds members of the types that a dump's modules define, by the names that a program's source has for them.</summary>
internal static class MemberFinder
{
    /// <summary>
    /// The members of a name in a type: a field, the field that an automatic property or an event keeps its value in, or a
    /// method. Several when methods share the name.
    /// </summary>
    /// <param name="code">Reads the code of the dump.</param>
    /// <param name="module">The module that defines the type.</param>
    /// <param name="reader">Its metadata.</param>
    /// <param name="type">The type.</param>
    /// <param name="name">The name.</param>
    public static List<CodeMember> Find(CodeReader code, ClrModule module, MetadataReader reader, TypeDefinitionHandle type, string name)
    {
        TypeDefinition definition = reader.GetTypeDefinition(type);
        foreach (string field in (ReadOnlySpan<string>)[name, $"<{name}>k__BackingField"])
        {
            foreach (FieldDefinitionHandle handle in definition.GetFields())
            {
                if (reader.StringComparer.Equals(reader.GetFieldDefinition(handle).Name, field) && code.Defined(module, reader, handle) is { } found)
                {
                    return [found];
                }
            }
        }

        foreach (PropertyDefinitionHandle handle in definition.GetProperties())
        {
            PropertyDefinition property = reader.GetPropertyDefinition(handle);
            if (reader.StringComparer.Equals(property.Name, name) && property.GetAccessors().Getter is { IsNil: false } getter && code.Defined(module, reader, getter) is { } read)
            {
                // A property that only gives back a field is another name of it.
                return [Backing(code, module, reader, type, getter) ?? read];
            }
        }

        return [.. definition.GetMethods().Where(m => reader.StringComparer.Equals(reader.GetMethodDefinition(m).Name, name)).Select(m => code.Defined(module, reader, m)).OfType<CodeMember>()];
    }

    private static CodeMember? Backing(CodeReader code, ClrModule module, MetadataReader reader, TypeDefinitionHandle type, MethodDefinitionHandle getter)
    {
        if (code.Method(module, reader, getter) is not { } body)
        {
            return null;
        }

        CodeMember? field = null;
        foreach (ILOperation operation in body.Operations)
        {
            if (operation.Code == OpCodes.Ldfld || operation.Code == OpCodes.Ldsfld)
            {
                field = code.Member(body, (int)operation.Operand);
            }
        }

        return field?.Definition is (_, _, { Kind: HandleKind.FieldDefinition } handle) && reader.GetFieldDefinition((FieldDefinitionHandle)handle).GetDeclaringType() == type
            && MemberTarget.Of(code, field).IsReached(module, getter) ? field : null;
    }
}
