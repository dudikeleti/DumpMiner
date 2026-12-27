// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>Finds the classes of a dump's program that derive from one of its classes.</summary>
/// <param name="runtime">The runtime.</param>
/// <param name="code">Opens the modules' metadata.</param>
internal sealed class DerivedClasses(ClrRuntime runtime, CodeReader code)
{
    // The classes that a class which is not read derives from.
    private readonly HashSet<(ulong Module, int Token)> _ofUnread = [];
    private ILookup<(ulong Module, int Token), (ClrModule Module, MetadataReader Reader, TypeDefinitionHandle Type)>? _derived;

    /// <summary>
    /// A class and all that derive from it, whether or not the program made an object of them; none when not all of them are
    /// known, and for a class of .NET that any class could derive from.
    /// </summary>
    public IReadOnlyList<(ClrModule Module, MetadataReader Reader, TypeDefinitionHandle Type)> With(ClrModule module, MetadataReader reader, TypeDefinitionHandle type)
    {
        if ((reader.GetTypeDefinition(type).Attributes & TypeAttributes.Sealed) != 0)
        {
            return [(module, reader, type)];
        }

        if (!MemberScan.IsProgram(module))
        {
            return [];
        }

        _derived ??= Find();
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

    private ILookup<(ulong Module, int Token), (ClrModule Module, MetadataReader Reader, TypeDefinitionHandle Type)> Find()
    {
        List<((ulong Module, int Token) Base, (ClrModule Module, MetadataReader Reader, TypeDefinitionHandle Type) Derived)> found = [];
        foreach (ClrModule module in runtime.EnumerateModules().Where(static m => m.IsDynamic || MemberScan.IsProgram(m)))
        {
            if (code.Reader(module) is not { } reader)
            {
                foreach ((ulong methodTable, _) in module.EnumerateTypeDefToMethodTableMap())
                {
                    if (runtime.GetTypeByMethodTable(methodTable)?.BaseType is { } above)
                    {
                        _ofUnread.Add((above.Module.Address, above.MetadataToken));
                    }
                }

                continue;
            }

            Dictionary<EntityHandle, (ulong, int)?> known = [];
            foreach (TypeDefinitionHandle handle in reader.TypeDefinitions)
            {
                EntityHandle above = reader.GetTypeDefinition(handle).BaseType;
                if (above.IsNil)
                {
                    continue;
                }

                if (!known.TryGetValue(above, out (ulong, int)? key))
                {
                    key = code.Definition(module, reader, above) is (var defining, _, var definition) ? Key(defining, definition) : null;
                    known.Add(above, key);
                }

                if (key is { } of)
                {
                    found.Add((of, (module, reader, handle)));
                }
            }
        }

        return found.ToLookup(static f => f.Base, static f => f.Derived);
    }

    private static (ulong Module, int Token) Key(ClrModule module, TypeDefinitionHandle type) => (module.Address, MetadataTokens.GetToken(type));
}
