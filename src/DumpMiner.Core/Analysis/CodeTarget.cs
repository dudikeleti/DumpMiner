// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// A method, a type or a module of a dump, as the code views (<c>decompile</c>, <c>metadata</c>) name them: a method by
/// its descriptor, an address in its native code, or <c>Module.dll!0x06…</c>; a type by its full name or
/// <c>Module.dll!0x02…</c>, optionally after <c>Module.dll!</c>; a module by its file name.
/// </summary>
/// <param name="Module">The module that defines it.</param>
/// <param name="Item">What it is.</param>
/// <param name="Handle">Its metadata handle; null for a module.</param>
internal sealed record CodeTarget(ClrModule Module, CodeItem Item, EntityHandle? Handle)
{
    /// <summary>The hint for an address that is no method, a name that is no type and a module the dump lacks.</summary>
    public const string Hint =
        "Give a method's descriptor (methodDesc) or an address in its native code as 0x and hexadecimal digits, a type's full name as Namespace.Type (Outer+Inner for a nested type, Name`1 for a generic one) optionally after Module.dll!, a metadata token after Module.dll! (0x06… for a method, 0x02… for a type), or a module's file name such as App.dll.";

    /// <summary>Whether <paramref name="target"/> names a whole module.</summary>
    public static bool IsModule(string target) =>
        target.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>Finds <paramref name="target"/> in the dump.</summary>
    /// <exception cref="UnknownMethodException">The address or method token names no method.</exception>
    /// <exception cref="UnknownTypeException">No module defines a type of that name or token, or the dump has no module of that name.</exception>
    /// <exception cref="ArgumentException">The target is malformed or ambiguous.</exception>
    public static CodeTarget Find(DumpSession session, ClrRuntime runtime, string target)
    {
        target = target.Trim();
        if (target.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            ulong address = ParseHex(target, "an address", 16);
            ClrMethod method = runtime.GetMethodByHandle(address) ?? ClrCode.MethodAt(runtime, address) ?? throw UnknownMethodException.At(session, address);
            MethodRef reference = ClrMapping.Method(method);
            if ((method.MetadataToken & 0xFFFFFF) == 0)
            {
                throw new ArgumentException($"{reference.Name} has no metadata token: the runtime made it, so it has no metadata or IL.", nameof(target));
            }

            return new CodeTarget(method.Type.Module, new CodeItem(CodeItemKind.Method, reference.Name, FileName(method.Type.Module), reference.MetadataToken, reference), MetadataTokens.EntityHandle(method.MetadataToken));
        }

        int bang = target.IndexOf('!', StringComparison.Ordinal);
        string? moduleName = bang >= 0 ? target[..bang].Trim() : IsModule(target) ? target : null;
        string? typeName = bang >= 0 ? target[(bang + 1)..].Trim() : moduleName is null ? target : null;
        ClrModule[] modules = [.. runtime.EnumerateModules().Where(m => !m.IsDynamic && (moduleName is null || Matches(m, moduleName))).DistinctBy(static m => m.ImageBase)];
        if (moduleName is not null && modules.Length == 0)
        {
            throw new UnknownTypeException(target, $"The dump's runtime has no module named {moduleName}.");
        }

        if (moduleName is not null && modules.Length > 1)
        {
            throw new ArgumentException($"{moduleName} names {modules.Length} modules of the dump: give a method's address instead, or the file name of one of them.", nameof(target));
        }

        if (typeName is null)
        {
            ClrModule module = modules[0];
            return new CodeTarget(module, new CodeItem(CodeItemKind.Module, DumpAssemblies.NameOf(module) ?? moduleName!, FileName(module), null, null), null);
        }

        if (moduleName is not null && typeName.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return ByToken(session, runtime, modules[0], (int)ParseHex(typeName, "a metadata token", 8), target);
        }

        List<(ClrModule Module, TypeDefinitionHandle Handle)> found = [];
        foreach (ClrModule module in modules)
        {
            if (new ModuleSources(session, module).Metadata() is not { } metadata)
            {
                continue;
            }

            using (metadata.Provider)
            {
                MetadataReader reader = metadata.Provider.GetMetadataReader();
                foreach (TypeDefinitionHandle handle in reader.TypeDefinitions)
                {
                    if (FullName(reader, handle) == typeName)
                    {
                        found.Add((module, handle));
                    }
                }
            }
        }

        return found switch
        {
            [] => throw new UnknownTypeException(target, moduleName is null
                ? $"No module of the dump defines a type named {typeName}."
                : $"{moduleName} defines no type named {typeName}."),
            [var only] => new CodeTarget(only.Module, new CodeItem(CodeItemKind.Type, typeName, FileName(only.Module), ILNames.Token(MetadataTokens.GetToken(only.Handle)), null), only.Handle),
            _ => throw new ArgumentException($"{typeName} is defined in {string.Join(", ", found.Select(f => FileName(f.Module)))}: name the module, as {FileName(found[0].Module)}!{typeName}.", nameof(target)),
        };
    }

    /// <summary>The module's file name, as reports give it.</summary>
    public static string FileName(ClrModule module) => ModuleExtractor.FileNameOf(module.Name ?? module.AssemblyName ?? Hex.Address(module.ImageBase));

    /// <summary>A type's name as reflection writes it: <c>Namespace.Outer+Inner</c>, generic types with their arity, <c>List`1</c>.</summary>
    public static string FullName(MetadataReader reader, TypeDefinitionHandle handle)
    {
        TypeDefinition type = reader.GetTypeDefinition(handle);
        string name = reader.GetString(type.Name);
        TypeDefinitionHandle declaring = type.GetDeclaringType();
        if (!declaring.IsNil)
        {
            return $"{FullName(reader, declaring)}+{name}";
        }

        string space = reader.GetString(type.Namespace);
        return space.Length == 0 ? name : $"{space}.{name}";
    }

    // A method by its token, with the runtime's method when the runtime loaded its type; a type by its token.
    private static CodeTarget ByToken(DumpSession session, ClrRuntime runtime, ClrModule module, int token, string target)
    {
        string file = FileName(module);
        if (new ModuleSources(session, module).Metadata() is not { } metadata)
        {
            throw new UnknownTypeException(target, $"Neither the dump nor this machine holds the metadata of {file}.");
        }

        using (metadata.Provider)
        {
            MetadataReader reader = metadata.Provider.GetMetadataReader();
            // A token of no table has no handle.
            int row = token & 0xFFFFFF;
            switch ((HandleKind)(token >>> 24))
            {
                case HandleKind.MethodDefinition when row >= 1 && row <= reader.MethodDefinitions.Count:
                    MethodDefinitionHandle handle = MetadataTokens.MethodDefinitionHandle(row);
                    MethodDefinition definition = reader.GetMethodDefinition(handle);
                    string name = $"{FullName(reader, definition.GetDeclaringType())}.{reader.GetString(definition.Name)}";
                    MethodRef? loaded = Loaded(runtime, module, MetadataTokens.GetToken(definition.GetDeclaringType()), token) is { } method ? ClrMapping.Method(method) : null;
                    return new CodeTarget(module, new CodeItem(CodeItemKind.Method, loaded?.Name ?? name, file, ILNames.Token(token), loaded), handle);
                case HandleKind.MethodDefinition:
                    throw new UnknownMethodException($"{file} has no method with the metadata token {ILNames.Token(token)}.");
                case HandleKind.TypeDefinition when row >= 1 && row <= reader.TypeDefinitions.Count:
                    TypeDefinitionHandle type = MetadataTokens.TypeDefinitionHandle(row);
                    return new CodeTarget(module, new CodeItem(CodeItemKind.Type, FullName(reader, type), file, ILNames.Token(token), null), type);
                case HandleKind.TypeDefinition:
                    throw new UnknownTypeException(target, $"{file} has no type with the metadata token {ILNames.Token(token)}.");
                default:
                    throw new ArgumentException($"{ILNames.Token(token)} is neither a method (0x06…) nor a type (0x02…) token.", nameof(target));
            }
        }
    }

    internal static ClrMethod? Loaded(ClrRuntime runtime, ClrModule module, int typeToken, int methodToken)
    {
        foreach ((ulong methodTable, int token) in module.EnumerateTypeDefToMethodTableMap())
        {
            if (token == typeToken && runtime.GetTypeByMethodTable(methodTable) is { } type)
            {
                return type.DefinedMethod(methodToken);
            }
        }

        return null;
    }

    private static ulong ParseHex(string text, string what, int digits) =>
        text.Length is > 2 && text.Length - 2 <= digits && ulong.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong value)
            ? value
            : throw new ArgumentException($"{text} is not {what}: give 0x and 1 to {digits} hexadecimal digits.");

    internal static bool Matches(ClrModule module, string name) =>
        string.Equals(FileName(module), name, StringComparison.OrdinalIgnoreCase)
        || string.Equals(DumpAssemblies.NameOf(module), name, StringComparison.OrdinalIgnoreCase);
}
