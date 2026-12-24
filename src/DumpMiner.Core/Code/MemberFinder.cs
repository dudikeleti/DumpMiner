// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>Finds members of the types that a dump's modules define, by the names that a program's source has for them.</summary>
internal static class MemberFinder
{
    /// <summary>What a member can be named by, for a name that is none.</summary>
    public const string Hint =
        "Give a field, a property or a method as Namespace.Type.Member (Outer+Inner for a nested type), optionally after Module.dll!, any of them as Module.dll! and its metadata token (0x04… of a field, 0x06… of a method), or a method by its descriptor or an address in its native code as 0x and hexadecimal digits.";

    // A type cannot derive from itself, but damaged metadata can say so.
    private const int MaxBaseTypes = 64;

    /// <summary>
    /// The members that <paramref name="target"/> names in the modules of a dump, as <see cref="Hint"/> says it can: one, or
    /// several methods that share the name. A member that a type inherits is found by the name of that type too.
    /// </summary>
    /// <param name="session">The open dump.</param>
    /// <param name="runtime">Its runtime.</param>
    /// <param name="code">Reads its code.</param>
    /// <param name="target">The name.</param>
    /// <exception cref="UnknownMethodException">The address or the token names no method.</exception>
    /// <exception cref="UnknownTypeException">No module defines the type, or the dump has no module of that name.</exception>
    /// <exception cref="ArgumentException">The type has no such member, or the name fits types of several modules.</exception>
    public static List<CodeMember> Find(DumpSession session, ClrRuntime runtime, CodeReader code, string target)
    {
        target = target.Trim();
        int bang = target.IndexOf('!', StringComparison.Ordinal);
        string name = target[(bang + 1)..].Trim();
        string? moduleName = bang >= 0 ? target[..bang].Trim() : null;
        List<ClrModule> modules = [.. runtime.EnumerateModules().Where(m => !m.IsDynamic && (moduleName is null || CodeTarget.Matches(m, moduleName))).DistinctBy(static m => m.Address)];
        if (modules.Count == 0)
        {
            throw new UnknownTypeException(target, $"The dump's runtime has no module named {moduleName}.") { Hint = Hint };
        }

        if (name.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (moduleName is not null && int.TryParse(name.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int token) && token >> 24 == (int)TableIndex.Field)
            {
                FieldDefinitionHandle field = MetadataTokens.FieldDefinitionHandle(token & 0xffffff);
                CodeMember[] fields =
                [
                    .. from module in modules
                       let reader = code.Reader(module)
                       where reader is not null && !field.IsNil && MetadataTokens.GetRowNumber(field) <= reader.GetTableRowCount(TableIndex.Field)
                       group (module, reader) by Build(reader) into build
                       let member = code.Defined(build.First().module, build.First().reader, field)
                       where member is not null
                       select member,
                ];
                return fields switch
                {
                    [var only] => [only],
                    [] => throw new ArgumentException($"{moduleName} has no field with the metadata token {ILNames.Token(token)} that can be read."),
                    _ => throw new ArgumentException($"{moduleName} names {fields.Length} modules of the dump: give the field's name instead."),
                };
            }

            return CodeTarget.Find(session, runtime, target) is { Handle: { Kind: HandleKind.MethodDefinition } method, Module: var of } && code.Reader(of) is { } metadata && code.Defined(of, metadata, method) is { } found
                ? Results([found], target)
                : throw new ArgumentException($"{target} is a type: name one of its members.");
        }

        string written = Written(name);
        List<(ClrModule Module, MetadataReader Reader, TypeDefinitionHandle Type, string Member)> types = [];
        HashSet<string> others = new(StringComparer.Ordinal);
        foreach (ClrModule module in modules)
        {
            if (code.Reader(module) is not { } reader)
            {
                continue;
            }

            foreach (TypeDefinitionHandle type in reader.TypeDefinitions)
            {
                string typeName = Written(CodeTarget.FullName(reader, type));
                if (written.Length > typeName.Length + 1 && written[typeName.Length] == '.' && written.StartsWith(typeName, StringComparison.Ordinal))
                {
                    types.Add((module, reader, type, written[(typeName.Length + 1)..]));
                }
                else if (types.Count == 0)
                {
                    others.Add(CodeTarget.FullName(reader, type));
                }
            }
        }

        List<(ClrModule Module, List<CodeMember> Members)> members = [.. types.DistinctBy(static t => (Build(t.Reader), t.Type)).Select(t => (t.Module, Inherited(code, t.Module, t.Reader, t.Type, t.Member))).Where(static m => m.Item2.Count > 0)];
        return members switch
        {
            [var only] => Results(only.Members, target),
            [] when types.Count == 0 => throw new UnknownTypeException(target, $"No module of the dump defines a type that {name} is a member of.{Similar(name, others)}") { Hint = Hint },
            [] => throw NoMember(code, types.MinBy(static t => t.Member.Length)),
            _ => throw new ArgumentException($"{name} is defined in {string.Join(", ", members.Select(static m => CodeTarget.FileName(m.Module)))}: name the module, as {CodeTarget.FileName(members[0].Module)}!{name}."),
        };
    }

    /// <summary>
    /// The members of a name in a type: a field, the field that an automatic property, an event or a parameter of a primary
    /// constructor keeps its value in, or a method. Several when methods share the name.
    /// </summary>
    /// <param name="code">Reads the code of the dump.</param>
    /// <param name="module">The module that defines the type.</param>
    /// <param name="reader">Its metadata.</param>
    /// <param name="type">The type.</param>
    /// <param name="name">The name.</param>
    public static List<CodeMember> Find(CodeReader code, ClrModule module, MetadataReader reader, TypeDefinitionHandle type, string name)
    {
        TypeDefinition definition = reader.GetTypeDefinition(type);
        foreach (string field in (ReadOnlySpan<string>)[name, $"<{name}>k__BackingField", $"<{name}>P"])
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

    // A program can load one build of a module twice, for two of its parts: the code is the same in both.
    private static Guid Build(MetadataReader reader) => reader.GetGuid(reader.GetModuleDefinition().Mvid);

    // Only what gives a value back can be set or used.
    private static List<CodeMember> Results(List<CodeMember> members, string target) => members.FindAll(static m => !m.ReturnsNothing) is { Count: > 0 } results ? results
        : throw new ArgumentException($"{target} is a method that returns nothing, so no code uses its result: name a field, a property or a method that returns a value.");

    private static List<CodeMember> Inherited(CodeReader code, ClrModule module, MetadataReader reader, TypeDefinitionHandle type, string name)
    {
        for (int i = 0; i < MaxBaseTypes; i++)
        {
            if (Find(code, module, reader, type, name) is { Count: > 0 } found)
            {
                return found;
            }

            if (code.Definition(module, reader, reader.GetTypeDefinition(type).BaseType) is not (var baseModule, var baseReader, var baseType))
            {
                break;
            }

            (module, reader, type) = (baseModule, baseReader, baseType);
        }

        return [];
    }

    private static ArgumentException NoMember(CodeReader code, (ClrModule Module, MetadataReader Reader, TypeDefinitionHandle Type, string Name) asked)
    {
        TypeDefinition type = asked.Reader.GetTypeDefinition(asked.Type);
        string[] names =
        [
            .. type.GetFields().Select(f => code.Defined(asked.Module, asked.Reader, f)).Concat(type.GetMethods().Select(m => code.Defined(asked.Module, asked.Reader, m))).OfType<CodeMember>()
                .Where(static m => !m.ReturnsNothing && !m.SourceName.StartsWith('<')).Select(static m => m.SourceName).Distinct(StringComparer.Ordinal),
        ];
        return new ArgumentException($"{CodeMember.TypeName(asked.Reader, asked.Type)} has no field, property or method named {asked.Name} that has a value.{(names.Length > 0 ? $" It has {NameChoices.Of(asked.Name, names)}." : string.Empty)}");
    }

    private static string Similar(string name, HashSet<string> types) =>
        name.LastIndexOf('.') is > 0 and var last && SimilarTypes.To(name[..last], types) is { Count: > 0 } similar ? $" Types with a similar name: {string.Join(", ", similar)}." : string.Empty;

    // The name of a type, or of a member after it, in one form: reports have a generic type as the source does, List<T>, and
    // metadata as List`1; nested types come after a plus sign, or in the source after a dot.
    private static string Written(string name)
    {
        var text = new StringBuilder(name.Length);
        for (int i = 0; i < name.Length; i++)
        {
            if (name[i] != '<' || i == 0 || name[i - 1] is '.' or '+' or '<')
            {
                text.Append(name[i] == '+' ? '.' : name[i]);
                continue;
            }

            int depth = 0;
            int count = 1;
            int start = i;
            for (; i < name.Length; i++)
            {
                depth += name[i] switch { '<' => 1, '>' => -1, _ => 0 };
                count += name[i] == ',' && depth == 1 ? 1 : 0;
                if (depth == 0)
                {
                    break;
                }
            }

            text.Append(depth == 0 ? string.Create(CultureInfo.InvariantCulture, $"`{count}") : name[start..]);
        }

        return text.ToString();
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
