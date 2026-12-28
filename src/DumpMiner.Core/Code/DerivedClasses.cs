// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>Finds the classes of a dump's program that derive from one of its classes or implement one of its interfaces.</summary>
/// <param name="runtime">The runtime.</param>
/// <param name="code">Opens the modules' metadata.</param>
internal sealed class DerivedClasses(ClrRuntime runtime, CodeReader code)
{
    // The classes that a class which is not read derives from, and the names of the interfaces that it implements.
    private readonly HashSet<(ulong Module, int Token)> _ofUnread = [];
    private readonly HashSet<string> _unreadInterfaces = new(StringComparer.Ordinal);

    // The classes and interfaces that the program's classes have above them, and the names of the methods that they can override.
    private readonly HashSet<(ulong Module, int Token)> _above = [];
    private readonly HashSet<string> _overridden = new(StringComparer.Ordinal);
    private ILookup<(ulong Module, int Token), (ClrModule Module, MetadataReader Reader, TypeDefinitionHandle Type)>? _derived;

    // By module of .NET, the types that derive from each of its types or implement it.
    private readonly Dictionary<ulong, ILookup<TypeDefinitionHandle, TypeDefinitionHandle>> _ofFramework = [];

    /// <summary>
    /// A class or an interface and all that derive from it or implement it, whether or not the program made an object of them;
    /// none when not all of them are known, as for a type of .NET that any class could derive from.
    /// </summary>
    public IReadOnlyList<(ClrModule Module, MetadataReader Reader, TypeDefinitionHandle Type)> With(ClrModule module, MetadataReader reader, TypeDefinitionHandle type)
    {
        if ((reader.GetTypeDefinition(type).Attributes & TypeAttributes.Sealed) != 0)
        {
            return [(module, reader, type)];
        }

        if (!MemberScan.IsProgram(module))
        {
            return WithOfFramework(module, reader, type);
        }

        _derived ??= Find();
        if (_unreadInterfaces.Contains(MemberScan.Definition(CodeMember.TypeName(reader, type))))
        {
            return [];
        }

        List<(ClrModule Module, MetadataReader Reader, TypeDefinitionHandle Type)> found = [(module, reader, type)];
        HashSet<(ulong, int)> seen = [Key(module, type)];
        for (int i = 0; i < found.Count; i++)
        {
            var key = Key(found[i].Module, found[i].Type);
            if (_ofUnread.Contains(key))
            {
                return [];
            }

            found.AddRange(_derived[key].Where(d => seen.Add(Key(d.Module, d.Type))));
        }

        return found;
    }

    // Only code of its own module can derive from a type of .NET that no other sees.
    private IReadOnlyList<(ClrModule Module, MetadataReader Reader, TypeDefinitionHandle Type)> WithOfFramework(ClrModule module, MetadataReader reader, TypeDefinitionHandle type)
    {
        if (module.IsDynamic || IsVisible(reader, type))
        {
            return [];
        }

        if (!_ofFramework.TryGetValue(module.Address, out ILookup<TypeDefinitionHandle, TypeDefinitionHandle>? derived))
        {
            Dictionary<EntityHandle, TypeDefinitionHandle?> known = [];
            _ofFramework[module.Address] = derived = reader.TypeDefinitions
                .SelectMany(t => Above(reader, reader.GetTypeDefinition(t)).Select(a => (Base: InModule(a), Type: t))).Where(static t => t.Base is not null).ToLookup(static t => t.Base!.Value, static t => t.Type);

            TypeDefinitionHandle? InModule(EntityHandle above)
            {
                if (!known.TryGetValue(above, out TypeDefinitionHandle? definition))
                {
                    known[above] = definition = above.Kind != HandleKind.TypeReference && code.Definition(module, reader, above) is (var defining, _, var found) && defining.Address == module.Address ? found : null;
                }

                return definition;
            }
        }

        List<TypeDefinitionHandle> with = [type];
        HashSet<TypeDefinitionHandle> seen = [type];
        for (int i = 0; i < with.Count; i++)
        {
            with.AddRange(derived[with[i]].Where(seen.Add));
        }

        return [.. with.Select(t => (module, reader, t))];
    }

    // Whether another module can name a type, or is one that this module lets see all of its types.
    private static bool IsVisible(MetadataReader reader, TypeDefinitionHandle type)
    {
        for (TypeDefinitionHandle at = type; !at.IsNil; at = reader.GetTypeDefinition(at).GetDeclaringType())
        {
            if ((reader.GetTypeDefinition(at).Attributes & TypeAttributes.VisibilityMask) is TypeAttributes.NotPublic or TypeAttributes.NestedPrivate or TypeAttributes.NestedAssembly or TypeAttributes.NestedFamANDAssem)
            {
                return !reader.IsAssembly || reader.GetAssemblyDefinition().GetCustomAttributes().Any(a => AutoAccessor.IsNamed(reader, a, "System.Runtime.CompilerServices", "InternalsVisibleToAttribute"));
            }
        }

        return true;
    }

    /// <summary>Whether a class of the program can have a method of its own that runs when code calls this one by an object.</summary>
    public bool MayOverride(CodeMember called)
    {
        _derived ??= Find();
        return _ofUnread.Count > 0 || called.Definition is not (var module, var reader, { Kind: HandleKind.MethodDefinition } method)
            || (_overridden.Contains(called.Name) && _above.Contains(Key(module, reader.GetMethodDefinition((MethodDefinitionHandle)method).GetDeclaringType())));
    }

    /// <summary>Whether a class of the program that derives from a class can have a method of its own by a name.</summary>
    public bool MayReplace(ClrModule module, TypeDefinitionHandle type, string method)
    {
        _derived ??= Find();
        HashSet<(ulong Module, int Token)> seen = [Key(module, type)];
        Stack<(ulong Module, int Token)> open = new(seen);
        while (open.TryPop(out var at))
        {
            if (_ofUnread.Contains(at) || _derived[at].Any(HasMethod))
            {
                return true;
            }

            foreach (var key in _derived[at].Select(static d => Key(d.Module, d.Type)).Where(seen.Add))
            {
                open.Push(key);
            }
        }

        return false;

        // One that implements an interface by name has that in front of its own name.
        bool HasMethod((ClrModule Module, MetadataReader Reader, TypeDefinitionHandle Type) derived) => MemberScan.IsProgram(derived.Module)
            && derived.Reader.GetTypeDefinition(derived.Type).GetMethods().Select(m => derived.Reader.GetString(derived.Reader.GetMethodDefinition(m).Name))
                .Any(name => name == method || name.EndsWith("." + method, StringComparison.Ordinal));
    }

    /// <summary>The name of a method that a class says to implement.</summary>
    public static StringHandle NameOf(MetadataReader reader, EntityHandle method) => method.Kind == HandleKind.MethodDefinition
        ? reader.GetMethodDefinition((MethodDefinitionHandle)method).Name
        : reader.GetMemberReference((MemberReferenceHandle)method).Name;

    private ILookup<(ulong Module, int Token), (ClrModule Module, MetadataReader Reader, TypeDefinitionHandle Type)> Find()
    {
        List<((ulong Module, int Token) Base, (ClrModule Module, MetadataReader Reader, TypeDefinitionHandle Type) Derived)> found = [];
        foreach (ClrModule module in runtime.EnumerateModules().Where(static m => m.IsDynamic || MemberScan.IsProgram(m)))
        {
            if (code.Reader(module) is not { } reader)
            {
                foreach ((ulong methodTable, _) in module.EnumerateTypeDefToMethodTableMap())
                {
                    if (runtime.GetTypeByMethodTable(methodTable) is not { } unread)
                    {
                        continue;
                    }

                    _unreadInterfaces.UnionWith(unread.EnumerateInterfaces().Select(static i => MemberScan.Definition(i.Name ?? string.Empty)));
                    if (unread.BaseType is { } above)
                    {
                        _ofUnread.Add((above.Module.Address, above.MetadataToken));
                    }
                }

                continue;
            }

            Dictionary<EntityHandle, (ulong, int)?> known = [];
            foreach (TypeDefinitionHandle handle in reader.TypeDefinitions)
            {
                TypeDefinition type = reader.GetTypeDefinition(handle);
                foreach (EntityHandle above in Above(reader, type))
                {
                    if (!known.TryGetValue(above, out (ulong, int)? key))
                    {
                        key = AddAbove(module, reader, above, found);
                        known.Add(above, key);
                    }

                    if (key is { } of)
                    {
                        found.Add((of, (module, reader, handle)));
                    }
                }

                _overridden.UnionWith(type.GetMethods().Select(reader.GetMethodDefinition).Where(static m => (m.Attributes & MethodAttributes.Virtual) != 0).Select(static m => m.Name)
                    .Concat(type.GetMethodImplementations().Select(m => NameOf(reader, reader.GetMethodImplementation(m).MethodDeclaration))).Select(reader.GetString));
            }
        }

        return found.ToLookup(static f => f.Base, static f => f.Derived);
    }

    private static IEnumerable<EntityHandle> Above(MetadataReader reader, TypeDefinition type) =>
        type.GetInterfaceImplementations().Select(i => reader.GetInterfaceImplementation(i).Interface).Prepend(type.BaseType).Where(static t => !t.IsNil);

    // Remembers a type that one of the program's has above it, with all that it has above it itself.
    private (ulong Module, int Token)? AddAbove(ClrModule module, MetadataReader reader, EntityHandle type,
        List<((ulong Module, int Token) Base, (ClrModule Module, MetadataReader Reader, TypeDefinitionHandle Type) Derived)> found)
    {
        if (code.Definition(module, reader, type) is not (var defining, var definitions, var definition))
        {
            return null;
        }

        if (_above.Add(Key(defining, definition)))
        {
            foreach (EntityHandle above in Above(definitions, definitions.GetTypeDefinition(definition)))
            {
                if (AddAbove(defining, definitions, above, found) is { } of)
                {
                    found.Add((of, (defining, definitions, definition)));
                }
            }
        }

        return Key(defining, definition);
    }

    private static (ulong Module, int Token) Key(ClrModule module, TypeDefinitionHandle type) => (module.Address, MetadataTokens.GetToken(type));
}
