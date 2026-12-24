// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text.RegularExpressions;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;
using OperandType = System.Reflection.Emit.OperandType;

namespace DumpMiner.Analysis;

/// <summary>
/// What a metadata token names in a module of the dump, for <see cref="WhatIsReport"/>: a definition, a reference
/// followed to the definition it names in the module that defines it (through the assemblies that forward it), a
/// signature decoded, or a string.
/// </summary>
internal sealed partial class TokenLookup(DumpSession session, ClrRuntime runtime)
{
    /// <summary>The most characters of a string literal a meaning gives.</summary>
    public const int MaxText = 10_000;

    // References lead through at most this many assemblies or base types: more is a cycle.
    private const int MaxSteps = 16;

    private readonly Dictionary<ulong, MetadataReader?> _opened = [];
    private readonly Dictionary<MetadataReader, Dictionary<(string Namespace, string Name), TypeDefinitionHandle>> _types = [];
    private Dictionary<string, ClrModule>? _assemblies;

    /// <summary>The metadata of a module; null when neither the dump nor this machine holds it.</summary>
    public MetadataReader? Reader(ClrModule module)
    {
        if (!_opened.TryGetValue(module.Address, out MetadataReader? reader))
        {
            reader = module.IsDynamic ? null : new ModuleSources(session, module).Metadata()?.Provider.GetMetadataReader();
            _opened[module.Address] = reader;
        }

        return reader;
    }

    /// <summary>What the token names in the module; null when the module's metadata has no such row.</summary>
    public WhatIsMeaning? Meaning(ClrModule module, MetadataReader reader, int token)
    {
        try
        {
            if (!Has(reader, token))
            {
                return null;
            }

            var at = new Place(module, reader, CodeTarget.FileName(module), new ILNames(reader, 0));
            if ((token >> 24) == (int)HandleKind.UserString)
            {
                return UserString(at, token);
            }

            EntityHandle handle = MetadataTokens.EntityHandle(token);
            return handle.Kind switch
            {
                HandleKind.TypeDefinition => TypeDefinition(at, (TypeDefinitionHandle)handle),
                HandleKind.MethodDefinition => MethodDefinition(at, (MethodDefinitionHandle)handle),
                HandleKind.FieldDefinition => FieldDefinition(at, (FieldDefinitionHandle)handle),
                HandleKind.TypeReference => TypeReference(at, (TypeReferenceHandle)handle),
                HandleKind.TypeSpecification => TypeSpecification(at, (TypeSpecificationHandle)handle),
                HandleKind.MemberReference => MemberReference(at, (MemberReferenceHandle)handle),
                HandleKind.MethodSpecification => MethodSpecification(at, (MethodSpecificationHandle)handle),
                HandleKind.StandaloneSignature => StandaloneSignature(at, (StandaloneSignatureHandle)handle),
                HandleKind.Parameter => Parameter(at, (ParameterHandle)handle),
                HandleKind.PropertyDefinition => Property(at, (PropertyDefinitionHandle)handle),
                HandleKind.EventDefinition => Event(at, (EventDefinitionHandle)handle),
                HandleKind.ModuleReference => ModuleReference(at, (ModuleReferenceHandle)handle),
                HandleKind.AssemblyReference => AssemblyReference(at, (AssemblyReferenceHandle)handle),
                HandleKind.ExportedType => ExportedType(at, (ExportedTypeHandle)handle),
                _ => null,
            };
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    /// <summary>Whether the module's metadata has a row, or a string, at the token.</summary>
    public static bool Has(MetadataReader reader, int token)
    {
        if ((token >> 24) == (int)HandleKind.UserString)
        {
            // A string starts at the offset only when it is where one of the heap's entries starts.
            int offset = token & 0xFFFFFF;
            for (UserStringHandle entry = reader.GetNextHandle(MetadataTokens.UserStringHandle(0)); !entry.IsNil; entry = reader.GetNextHandle(entry))
            {
                if (MetadataTokens.GetHeapOffset(entry) >= offset)
                {
                    return MetadataTokens.GetHeapOffset(entry) == offset;
                }
            }

            return false;
        }

        EntityHandle handle = MetadataTokens.EntityHandle(token);
        int row = MetadataTokens.GetRowNumber(handle);
        return row >= 1 && MetadataTokens.TryGetTableIndex(handle.Kind, out TableIndex table) && row <= reader.GetTableRowCount(table);
    }

    /// <summary>The metadata tables whose tokens <see cref="Meaning"/> names.</summary>
    public static bool Names(HandleKind kind) => kind is HandleKind.TypeDefinition or HandleKind.MethodDefinition or HandleKind.FieldDefinition
        or HandleKind.TypeReference or HandleKind.TypeSpecification or HandleKind.MemberReference or HandleKind.MethodSpecification
        or HandleKind.StandaloneSignature or HandleKind.Parameter or HandleKind.PropertyDefinition or HandleKind.EventDefinition
        or HandleKind.ModuleReference or HandleKind.AssemblyReference or HandleKind.ExportedType or HandleKind.UserString;

    // A module of the dump with its metadata.
    private sealed record Place(ClrModule Module, MetadataReader Reader, string File, ILNames Names)
    {
        public string Value(EntityHandle handle) => $"{File}!{ILNames.Token(MetadataTokens.GetToken(handle))}";

        public string Blob(BlobHandle blob) => Convert.ToHexStringLower(Reader.GetBlobBytes(blob));
    }

    private static WhatIsMeaning Token(Place at, int token, WhatIsMember member, string name, string description, List<WhatIsLink> links) => new()
    {
        Kind = WhatIsKind.MetadataToken,
        Description = description,
        Module = at.File,
        Token = ILNames.Token(token),
        Member = member,
        Name = name,
        Links = links,
    };

    private static WhatIsMeaning TypeDefinition(Place at, TypeDefinitionHandle handle)
    {
        string name = CodeTarget.FullName(at.Reader, handle);
        string? methodTable = MethodTable(at.Module, handle);
        TypeDefinition type = at.Reader.GetTypeDefinition(handle);
        List<WhatIsLink> links = [];
        if (!type.GetDeclaringType().IsNil)
        {
            links.Add(new WhatIsLink(WhatIsLinkRole.DeclaringType, at.Value(type.GetDeclaringType()), CodeTarget.FullName(at.Reader, type.GetDeclaringType())));
        }

        return Token(at, MetadataTokens.GetToken(handle), WhatIsMember.Type, name, $"In {at.File}, the type {name}{(methodTable is null ? ", which the runtime had not loaded" : string.Empty)}.", links) with
        {
            Type = name,
            MethodTable = methodTable,
        };
    }

    private WhatIsMeaning MethodDefinition(Place at, MethodDefinitionHandle handle)
    {
        MethodDefinition definition = at.Reader.GetMethodDefinition(handle);
        TypeDefinitionHandle declaring = definition.GetDeclaringType();
        string type = CodeTarget.FullName(at.Reader, declaring);
        string name = $"{type}.{at.Reader.GetString(definition.Name)}";
        int token = MetadataTokens.GetToken(handle);
        MethodRef? loaded = CodeTarget.Loaded(runtime, at.Module, MetadataTokens.GetToken(declaring), token) is { } method ? ClrMapping.Method(method) : null;
        return Token(at, token, WhatIsMember.Method, name, $"In {at.File}, the method {loaded?.Signature ?? name}{(loaded is null ? ", whose type the runtime had not loaded" : string.Empty)}.", [new WhatIsLink(WhatIsLinkRole.DeclaringType, at.Value(declaring), type)]) with
        {
            Type = type,
            Method = loaded,
            Signature = at.Names.Operand(token, OperandType.InlineMethod),
            Blob = at.Blob(definition.Signature),
        };
    }

    private static WhatIsMeaning FieldDefinition(Place at, FieldDefinitionHandle handle)
    {
        FieldDefinition definition = at.Reader.GetFieldDefinition(handle);
        string type = CodeTarget.FullName(at.Reader, definition.GetDeclaringType());
        string field = at.Reader.GetString(definition.Name);
        int token = MetadataTokens.GetToken(handle);
        return Token(at, token, WhatIsMember.Field, $"{type}.{field}", $"In {at.File}, the field {type}.{field}.", [new WhatIsLink(WhatIsLinkRole.DeclaringType, at.Value(definition.GetDeclaringType()), type)]) with
        {
            Type = type,
            Field = field,
            Signature = at.Names.Operand(token, OperandType.InlineField),
            Blob = at.Blob(definition.Signature),
        };
    }

    private WhatIsMeaning TypeReference(Place at, TypeReferenceHandle handle)
    {
        TypeReference reference = at.Reader.GetTypeReference(handle);
        string name = at.Names.Type(handle);
        List<WhatIsLink> links = [];
        if (reference.ResolutionScope.Kind is HandleKind.AssemblyReference or HandleKind.ModuleReference or HandleKind.TypeReference)
        {
            links.Add(new WhatIsLink(WhatIsLinkRole.Scope, at.Value(reference.ResolutionScope), ScopeName(at, reference.ResolutionScope)));
        }

        (string description, string? type, string? methodTable) = Resolved(at, handle, links);
        return Token(at, MetadataTokens.GetToken(handle), WhatIsMember.TypeReference, name, $"In {at.File}, a reference to the type {name}{description}", links) with
        {
            Type = type,
            MethodTable = methodTable,
        };
    }

    private WhatIsMeaning TypeSpecification(Place at, TypeSpecificationHandle handle)
    {
        string name = at.Names.Type(handle);
        List<WhatIsLink> links = [];
        string description = ".";
        string? type = null;
        if (GenericOf(at.Reader, handle) is { } generic)
        {
            string definition = at.Names.Type(generic);
            if (generic.Kind == HandleKind.TypeReference)
            {
                links.Add(new WhatIsLink(WhatIsLinkRole.Scope, at.Value(generic), definition));
            }

            (string resolved, type, _) = Resolved(at, generic, links);
            description = $", which instantiates the generic type {definition}{resolved}";
        }

        return Token(at, MetadataTokens.GetToken(handle), WhatIsMember.TypeSpecification, name, $"In {at.File}, the type {name}{description}", links) with
        {
            Type = type,
            Signature = name,
            Blob = at.Blob(at.Reader.GetTypeSpecification(handle).Signature),
        };
    }

    private WhatIsMeaning MemberReference(Place at, MemberReferenceHandle handle)
    {
        MemberReference reference = at.Reader.GetMemberReference(handle);
        bool field = reference.GetKind() == MemberReferenceKind.Field;
        int token = MetadataTokens.GetToken(handle);
        string signature = at.Names.Operand(token, field ? OperandType.InlineField : OperandType.InlineMethod);
        string member = at.Reader.GetString(reference.Name);
        List<WhatIsLink> links = [];
        if (reference.Parent.Kind is HandleKind.TypeReference or HandleKind.TypeSpecification or HandleKind.TypeDefinition or HandleKind.ModuleReference or HandleKind.MethodDefinition)
        {
            links.Add(new WhatIsLink(WhatIsLinkRole.Scope, at.Value(reference.Parent), ScopeName(at, reference.Parent)));
        }

        string description;
        MethodRef? loaded = null;
        if (ResolveMember(at, handle, links) is { } found)
        {
            links.Add(new WhatIsLink(WhatIsLinkRole.Definition, found.Value(found.Handle), $"{CodeTarget.FullName(found.Reader, found.Type)}.{member}"));
            description = found.File == at.File
                ? $": the module's own {(field ? "field" : "method")} {ILNames.Token(MetadataTokens.GetToken(found.Handle))}."
                : $": in {found.File} it is {ILNames.Token(MetadataTokens.GetToken(found.Handle))}.";
            if (found.Handle.Kind == HandleKind.MethodDefinition
                && CodeTarget.Loaded(runtime, found.Module, MetadataTokens.GetToken(found.Type), MetadataTokens.GetToken(found.Handle)) is { } method)
            {
                loaded = ClrMapping.Method(method);
            }
        }
        else
        {
            description = $"; {Unresolved(at, reference.Parent)}";
        }

        string type = reference.Parent.Kind is HandleKind.TypeReference or HandleKind.TypeSpecification or HandleKind.TypeDefinition ? at.Names.Type(reference.Parent) : ScopeName(at, reference.Parent);
        return Token(at, token, WhatIsMember.MemberReference, $"{Unscoped(type)}.{member}", $"In {at.File}, a reference to the {(field ? "field" : "method")} {signature}{description}", links) with
        {
            Type = Unscoped(type),
            Field = field ? member : null,
            Method = loaded,
            Signature = signature,
            Blob = at.Blob(reference.Signature),
        };
    }

    private WhatIsMeaning MethodSpecification(Place at, MethodSpecificationHandle handle)
    {
        MethodSpecification specification = at.Reader.GetMethodSpecification(handle);
        int token = MetadataTokens.GetToken(handle);
        string signature = at.Names.Operand(token, OperandType.InlineMethod);
        List<WhatIsLink> links = [new WhatIsLink(WhatIsLinkRole.Method, at.Value(specification.Method), at.Names.Operand(MetadataTokens.GetToken(specification.Method), OperandType.InlineMethod))];
        string description;
        if (specification.Method.Kind == HandleKind.MethodDefinition)
        {
            description = $": an instantiation of the module's own generic method {ILNames.Token(MetadataTokens.GetToken(specification.Method))}.";
        }
        else if (ResolveMember(at, (MemberReferenceHandle)specification.Method, links) is { } found)
        {
            string member = at.Reader.GetString(at.Reader.GetMemberReference((MemberReferenceHandle)specification.Method).Name);
            links.Add(new WhatIsLink(WhatIsLinkRole.Definition, found.Value(found.Handle), $"{CodeTarget.FullName(found.Reader, found.Type)}.{member}"));
            description = $": an instantiation of the generic method {ILNames.Token(MetadataTokens.GetToken(found.Handle))} of {found.File}.";
        }
        else
        {
            description = $": an instantiation of a generic method; {Unresolved(at, at.Reader.GetMemberReference((MemberReferenceHandle)specification.Method).Parent)}";
        }

        return Token(at, token, WhatIsMember.MethodSpecification, signature, $"In {at.File}, the method {signature}{description}", links) with
        {
            Signature = signature,
            Blob = at.Blob(specification.Signature),
        };
    }

    private static WhatIsMeaning StandaloneSignature(Place at, StandaloneSignatureHandle handle)
    {
        BlobHandle blob = at.Reader.GetStandaloneSignature(handle).Signature;
        byte[] bytes = at.Reader.GetBlobBytes(blob);
        int token = MetadataTokens.GetToken(handle);
        if (at.Names.DecodeLocals(at.Reader.GetBlobReader(blob), bytes) is { } locals)
        {
            string signature = $".locals ({string.Join(", ", locals.Select(static l => $"{l.Type}{(l.Pinned ? " pinned" : string.Empty)} V_{l.Index.ToString(CultureInfo.InvariantCulture)}"))})";
            string count = locals.Count == 1 ? "1 local variable" : string.Create(CultureInfo.InvariantCulture, $"{locals.Count} local variables");
            return Token(at, token, WhatIsMember.StandaloneSignature, signature, $"In {at.File}, the signature of {count}, which a method body names as its locals; methods whose locals are alike share it.", []) with
            {
                Signature = signature,
                Blob = Convert.ToHexStringLower(bytes),
                Locals = locals,
            };
        }

        string callSite = at.Names.CallSite(handle);
        return Token(at, token, WhatIsMember.StandaloneSignature, callSite, $"In {at.File}, the call-site signature {callSite}, which a calli instruction calls through.", []) with
        {
            Signature = callSite,
            Blob = Convert.ToHexStringLower(bytes),
        };
    }

    private static WhatIsMeaning UserString(Place at, int token)
    {
        int offset = token & 0xFFFFFF;
        string text = at.Reader.GetUserString(MetadataTokens.UserStringHandle(offset));
        string length = text.Length == 1 ? "1 character" : string.Create(CultureInfo.InvariantCulture, $"{text.Length} characters");
        return Token(at, token, WhatIsMember.UserString, ILNames.Token(token), $"In {at.File}, a string literal of {length}, as ldstr loads it{(text.Length > MaxText ? string.Create(CultureInfo.InvariantCulture, $"; the first {MaxText} are given") : string.Empty)}.", []) with
        {
            Text = text.Length > MaxText ? text[..MaxText] : text,
        };
    }

    private static WhatIsMeaning? Parameter(Place at, ParameterHandle handle)
    {
        foreach (MethodDefinitionHandle methodHandle in at.Reader.MethodDefinitions)
        {
            MethodDefinition method = at.Reader.GetMethodDefinition(methodHandle);
            if (!method.GetParameters().Contains(handle))
            {
                continue;
            }

            Parameter parameter = at.Reader.GetParameter(handle);
            string type = CodeTarget.FullName(at.Reader, method.GetDeclaringType());
            string owner = $"{type}.{at.Reader.GetString(method.Name)}";
            string name = parameter.Name.IsNil ? string.Empty : at.Reader.GetString(parameter.Name);
            MethodSignature<string> signature = method.DecodeSignature(at.Names, null);
            string? parameterType = parameter.SequenceNumber == 0 ? signature.ReturnType
                : parameter.SequenceNumber <= signature.ParameterTypes.Length ? signature.ParameterTypes[parameter.SequenceNumber - 1]
                : null;
            string which = parameter.SequenceNumber == 0
                ? "the return value"
                : string.Create(CultureInfo.InvariantCulture, $"parameter {parameter.SequenceNumber}{(name.Length > 0 ? $" ({name})" : string.Empty)}");
            List<string> traits = [];
            ParameterAttributes attributes = parameter.Attributes;
            if ((attributes & ParameterAttributes.In) != 0)
            {
                traits.Add("in");
            }

            if ((attributes & ParameterAttributes.Out) != 0)
            {
                traits.Add("out");
            }

            if ((attributes & ParameterAttributes.Optional) != 0)
            {
                traits.Add("optional");
            }

            if ((attributes & ParameterAttributes.HasDefault) != 0)
            {
                traits.Add("with a default value");
            }

            return Token(
                at,
                MetadataTokens.GetToken(handle),
                WhatIsMember.Parameter,
                name.Length > 0 ? $"{owner}({name})" : owner,
                $"In {at.File}, {which} of the method {owner}{(parameterType is null ? string.Empty : $", of type {parameterType}")}{(traits.Count > 0 ? $": {string.Join(", ", traits)}" : string.Empty)}.",
                [
                    new WhatIsLink(WhatIsLinkRole.Method, at.Value(methodHandle), owner),
                    new WhatIsLink(WhatIsLinkRole.DeclaringType, at.Value(method.GetDeclaringType()), type),
                ]) with
            {
                Type = type,
                Signature = parameterType,
            };
        }

        return null;
    }

    private static WhatIsMeaning? Property(Place at, PropertyDefinitionHandle handle)
    {
        foreach (TypeDefinitionHandle typeHandle in at.Reader.TypeDefinitions)
        {
            if (!at.Reader.GetTypeDefinition(typeHandle).GetProperties().Contains(handle))
            {
                continue;
            }

            PropertyDefinition property = at.Reader.GetPropertyDefinition(handle);
            string type = CodeTarget.FullName(at.Reader, typeHandle);
            string name = $"{type}.{at.Reader.GetString(property.Name)}";
            PropertyAccessors accessors = property.GetAccessors();
            List<WhatIsLink> links = [new WhatIsLink(WhatIsLinkRole.DeclaringType, at.Value(typeHandle), type)];
            Accessor(at, links, WhatIsLinkRole.Getter, accessors.Getter);
            Accessor(at, links, WhatIsLinkRole.Setter, accessors.Setter);
            return Token(at, MetadataTokens.GetToken(handle), WhatIsMember.Property, name, $"In {at.File}, the property {name}.", links) with
            {
                Type = type,
                Signature = at.Names.Property(handle, typeHandle),
                Blob = at.Blob(property.Signature),
            };
        }

        return null;
    }

    private static WhatIsMeaning? Event(Place at, EventDefinitionHandle handle)
    {
        foreach (TypeDefinitionHandle typeHandle in at.Reader.TypeDefinitions)
        {
            if (!at.Reader.GetTypeDefinition(typeHandle).GetEvents().Contains(handle))
            {
                continue;
            }

            EventDefinition definition = at.Reader.GetEventDefinition(handle);
            string type = CodeTarget.FullName(at.Reader, typeHandle);
            string name = $"{type}.{at.Reader.GetString(definition.Name)}";
            string handler = at.Names.Type(definition.Type);
            EventAccessors accessors = definition.GetAccessors();
            List<WhatIsLink> links = [new WhatIsLink(WhatIsLinkRole.DeclaringType, at.Value(typeHandle), type)];
            if (definition.Type.Kind is HandleKind.TypeDefinition or HandleKind.TypeReference or HandleKind.TypeSpecification)
            {
                links.Add(new WhatIsLink(WhatIsLinkRole.Type, at.Value(definition.Type), handler));
            }

            Accessor(at, links, WhatIsLinkRole.Adder, accessors.Adder);
            Accessor(at, links, WhatIsLinkRole.Remover, accessors.Remover);
            Accessor(at, links, WhatIsLinkRole.Raiser, accessors.Raiser);
            return Token(at, MetadataTokens.GetToken(handle), WhatIsMember.Event, name, $"In {at.File}, the event {name}, whose handlers are {handler}.", links) with
            {
                Type = type,
                Signature = handler,
            };
        }

        return null;
    }

    private static void Accessor(Place at, List<WhatIsLink> links, WhatIsLinkRole role, MethodDefinitionHandle accessor)
    {
        if (!accessor.IsNil)
        {
            MethodDefinition method = at.Reader.GetMethodDefinition(accessor);
            links.Add(new WhatIsLink(role, at.Value(accessor), $"{CodeTarget.FullName(at.Reader, method.GetDeclaringType())}.{at.Reader.GetString(method.Name)}"));
        }
    }

    private static WhatIsMeaning ModuleReference(Place at, ModuleReferenceHandle handle)
    {
        string name = at.Reader.GetString(at.Reader.GetModuleReference(handle).Name);
        int imports = at.Reader.MethodDefinitions.Count(m =>
            (at.Reader.GetMethodDefinition(m).Attributes & MethodAttributes.PinvokeImpl) != 0 && at.Reader.GetMethodDefinition(m).GetImport().Module == handle);
        string methods = imports == 1 ? "1 P/Invoke method imports" : string.Create(CultureInfo.InvariantCulture, $"{imports} P/Invoke methods import");
        return Token(at, MetadataTokens.GetToken(handle), WhatIsMember.ModuleReference, name, $"In {at.File}, a reference to the module {name}, from which {methods} native functions.", []);
    }

    private WhatIsMeaning AssemblyReference(Place at, AssemblyReferenceHandle handle)
    {
        AssemblyReference reference = at.Reader.GetAssemblyReference(handle);
        string name = at.Reader.GetString(reference.Name);
        string full = reference.GetAssemblyName().FullName;
        string loaded = Assembly(name) is { } module
            ? Reader(module) is { IsAssembly: true } target
                ? $"; the process loaded {CodeTarget.FileName(module)}, version {target.GetAssemblyDefinition().Version}."
                : $"; the process loaded {CodeTarget.FileName(module)}."
            : "; the process had not loaded it.";
        return Token(at, MetadataTokens.GetToken(handle), WhatIsMember.AssemblyReference, full, $"In {at.File}, a reference to the assembly {full}{loaded}", []);
    }

    private WhatIsMeaning ExportedType(Place at, ExportedTypeHandle handle)
    {
        ExportedType type = at.Reader.GetExportedType(handle);
        string space = at.Reader.GetString(type.Namespace);
        string simple = at.Reader.GetString(type.Name);
        string name = space.Length == 0 ? simple : $"{space}.{simple}";
        List<WhatIsLink> links = [];
        string description = ".";
        string? resolvedType = null;
        string? methodTable = null;
        if (type.Implementation.Kind == HandleKind.AssemblyReference)
        {
            string to = at.Reader.GetString(at.Reader.GetAssemblyReference((AssemblyReferenceHandle)type.Implementation).Name);
            links.Add(new WhatIsLink(WhatIsLinkRole.Scope, at.Value(type.Implementation), to));
            if (Assembly(to) is { } module && Reader(module) is { } reader)
            {
                var target = new Place(module, reader, CodeTarget.FileName(module), new ILNames(reader, 0));
                if (FindType(target, space, simple, links, 1) is { } found)
                {
                    links.Add(new WhatIsLink(WhatIsLinkRole.Definition, found.Value(found.Type), CodeTarget.FullName(found.Reader, found.Type)));
                    resolvedType = CodeTarget.FullName(found.Reader, found.Type);
                    methodTable = MethodTable(found.Module, found.Type);
                    description = $": in {found.File} it is {ILNames.Token(MetadataTokens.GetToken(found.Type))}.";
                }
            }
            else
            {
                description = "; the process had not loaded that assembly.";
            }

            return Token(at, MetadataTokens.GetToken(handle), WhatIsMember.ExportedType, name, $"In {at.File}, the type {name}, which the assembly {(type.IsForwarder ? "forwards" : "exports")} to {to}{description}", links) with
            {
                Type = resolvedType,
                MethodTable = methodTable,
            };
        }

        return Token(at, MetadataTokens.GetToken(handle), WhatIsMember.ExportedType, name, $"In {at.File}, the type {name}, which another file of the assembly defines.", links);
    }

    // What a reference to a type leads to, as the end of a sentence: the definition and the assemblies that forward it.
    private (string Description, string? Type, string? MethodTable) Resolved(Place at, EntityHandle reference, List<WhatIsLink> links)
    {
        if (ResolveType(at, reference, links, 0) is not { } found)
        {
            return ($"; {Unresolved(at, reference)}", null, null);
        }

        string type = CodeTarget.FullName(found.Reader, found.Type);
        links.Add(new WhatIsLink(WhatIsLinkRole.Definition, found.Value(found.Type), type));
        string[] forwarders = [.. links.Where(static l => l.Role == WhatIsLinkRole.ForwardedBy).Select(static l => l.Value.Split('!')[0])];
        string through = forwarders.Length == 0 ? string.Empty : $", forwarded by {string.Join(" and ", forwarders)}";
        string? methodTable = MethodTable(found.Module, found.Type);
        return (found.File == at.File
            ? $": the module's own type {ILNames.Token(MetadataTokens.GetToken(found.Type))}."
            : $": in {found.File} it is {ILNames.Token(MetadataTokens.GetToken(found.Type))}{through}{(methodTable is null ? ", which the runtime had not loaded" : string.Empty)}.", type, methodTable);
    }

    // Why a reference was not followed, as the end of a sentence.
    private string Unresolved(Place at, EntityHandle scope)
    {
        while (scope.Kind == HandleKind.TypeReference)
        {
            scope = at.Reader.GetTypeReference((TypeReferenceHandle)scope).ResolutionScope;
        }

        return scope.Kind == HandleKind.AssemblyReference && at.Reader.GetString(at.Reader.GetAssemblyReference((AssemblyReferenceHandle)scope).Name) is var name && Assembly(name) is null
            ? $"the process had not loaded the assembly {name}, so where it is defined is not known."
            : "its definition was not found in the modules of the dump.";
    }

    private static string ScopeName(Place at, EntityHandle scope) => scope.Kind switch
    {
        HandleKind.AssemblyReference => at.Reader.GetString(at.Reader.GetAssemblyReference((AssemblyReferenceHandle)scope).Name),
        HandleKind.ModuleReference => at.Reader.GetString(at.Reader.GetModuleReference((ModuleReferenceHandle)scope).Name),
        HandleKind.MethodDefinition => at.Names.Operand(MetadataTokens.GetToken(scope), OperandType.InlineMethod),
        _ => at.Names.Type(scope),
    };

    /// <summary>The module that defines the type a type token leads to, and its token there; null when the dump's modules do not lead to it.</summary>
    public (ClrModule Module, int Token)? Definition(ClrModule module, MetadataReader reader, EntityHandle type) =>
        ResolveType(new Place(module, reader, CodeTarget.FileName(module), new ILNames(reader, 0)), type, [], 0) is { } found
            ? (found.Module, MetadataTokens.GetToken(found.Type))
            : null;

    /// <summary>The definition of the method or field a token of the module names, in the module that defines it; null when the token names none, or the dump lacks that module.</summary>
    /// <exception cref="BadImageFormatException">The metadata is damaged.</exception>
    public (ClrModule Module, MetadataReader Reader, EntityHandle Handle)? Member(ClrModule module, MetadataReader reader, EntityHandle member) => member.Kind switch
    {
        HandleKind.MethodDefinition or HandleKind.FieldDefinition => (module, reader, member),
        HandleKind.MethodSpecification => Member(module, reader, reader.GetMethodSpecification((MethodSpecificationHandle)member).Method),
        HandleKind.MemberReference => ResolveMember(new Place(module, reader, CodeTarget.FileName(module), new ILNames(reader, 0)), (MemberReferenceHandle)member, []) is { } found
            ? (found.Module, found.Reader, found.Handle)
            : null,
        _ => null,
    };

    // A type definition a type token leads to, in the module that defines it.
    private (ClrModule Module, MetadataReader Reader, string File, TypeDefinitionHandle Type, Func<EntityHandle, string> Value)? ResolveType(Place at, EntityHandle handle, List<WhatIsLink> links, int steps)
    {
        if (steps > MaxSteps)
        {
            return null;
        }

        switch (handle.Kind)
        {
            case HandleKind.TypeDefinition:
                return Found(at, (TypeDefinitionHandle)handle);

            case HandleKind.TypeSpecification:
                {
                    return GenericOf(at.Reader, (TypeSpecificationHandle)handle) is { } generic ? ResolveType(at, generic, links, steps + 1) : null;
                }

            case HandleKind.TypeReference:
                {
                    TypeReference reference = at.Reader.GetTypeReference((TypeReferenceHandle)handle);
                    string space = at.Reader.GetString(reference.Namespace);
                    string name = at.Reader.GetString(reference.Name);
                    switch (reference.ResolutionScope.Kind)
                    {
                        case HandleKind.TypeReference:
                            return ResolveType(at, reference.ResolutionScope, links, steps + 1) is { } outer
                                && Nested(outer.Reader, outer.Type, name) is { } nested
                                    ? Found(new Place(outer.Module, outer.Reader, outer.File, new ILNames(outer.Reader, 0)), nested)
                                    : null;

                        case HandleKind.AssemblyReference:
                            {
                                string assembly = at.Reader.GetString(at.Reader.GetAssemblyReference((AssemblyReferenceHandle)reference.ResolutionScope).Name);
                                return Assembly(assembly) is { } module && Reader(module) is { } reader
                                    ? FindType(new Place(module, reader, CodeTarget.FileName(module), new ILNames(reader, 0)), space, name, links, steps + 1)
                                    : null;
                            }

                        case HandleKind.ModuleDefinition:
                            return FindType(at, space, name, links, steps + 1);

                        default:
                            return null;
                    }
                }

            default:
                return null;
        }
    }

    // The generic type a type specification instantiates; null when it is no generic instantiation, as an array is not.
    private static EntityHandle? GenericOf(MetadataReader reader, TypeSpecificationHandle handle)
    {
        BlobReader blob = reader.GetBlobReader(reader.GetTypeSpecification(handle).Signature);
        return blob.ReadSignatureTypeCode() == SignatureTypeCode.GenericTypeInstance
            && blob.ReadSignatureTypeCode() == SignatureTypeCode.TypeHandle
            && blob.ReadTypeHandle() is { IsNil: false } generic
                ? generic
                : null;
    }

    private static (ClrModule, MetadataReader, string, TypeDefinitionHandle, Func<EntityHandle, string>) Found(Place at, TypeDefinitionHandle type) =>
        (at.Module, at.Reader, at.File, type, at.Value);

    // A top-level type by name, in the module or where its assembly forwards it.
    private (ClrModule Module, MetadataReader Reader, string File, TypeDefinitionHandle Type, Func<EntityHandle, string> Value)? FindType(Place at, string space, string name, List<WhatIsLink> links, int steps)
    {
        if (TopLevel(at.Reader).TryGetValue((space, name), out TypeDefinitionHandle found))
        {
            return Found(at, found);
        }

        foreach (ExportedTypeHandle handle in at.Reader.ExportedTypes)
        {
            ExportedType exported = at.Reader.GetExportedType(handle);
            if (exported.IsForwarder && exported.Implementation.Kind == HandleKind.AssemblyReference
                && at.Reader.StringComparer.Equals(exported.Name, name) && at.Reader.StringComparer.Equals(exported.Namespace, space))
            {
                string to = at.Reader.GetString(at.Reader.GetAssemblyReference((AssemblyReferenceHandle)exported.Implementation).Name);
                links.Add(new WhatIsLink(WhatIsLinkRole.ForwardedBy, at.Value(handle), to));
                return steps <= MaxSteps && Assembly(to) is { } module && Reader(module) is { } reader
                    ? FindType(new Place(module, reader, CodeTarget.FileName(module), new ILNames(reader, 0)), space, name, links, steps + 1)
                    : null;
            }
        }

        return null;
    }

    private Dictionary<(string Namespace, string Name), TypeDefinitionHandle> TopLevel(MetadataReader reader)
    {
        if (!_types.TryGetValue(reader, out Dictionary<(string, string), TypeDefinitionHandle>? types))
        {
            types = [];
            foreach (TypeDefinitionHandle handle in reader.TypeDefinitions)
            {
                TypeDefinition type = reader.GetTypeDefinition(handle);
                if (type.GetDeclaringType().IsNil)
                {
                    types.TryAdd((reader.GetString(type.Namespace), reader.GetString(type.Name)), handle);
                }
            }

            _types[reader] = types;
        }

        return types;
    }

    private static TypeDefinitionHandle? Nested(MetadataReader reader, TypeDefinitionHandle outer, string name)
    {
        foreach (TypeDefinitionHandle nested in reader.GetTypeDefinition(outer).GetNestedTypes())
        {
            if (reader.StringComparer.Equals(reader.GetTypeDefinition(nested).Name, name))
            {
                return nested;
            }
        }

        return null;
    }

    // The method or field a member reference names, in the module that defines it: by name, and for an overloaded method
    // by its signature, with the names' assemblies left out; in the type, else in its base types.
    private (ClrModule Module, MetadataReader Reader, string File, TypeDefinitionHandle Type, EntityHandle Handle, Func<EntityHandle, string> Value)? ResolveMember(Place at, MemberReferenceHandle handle, List<WhatIsLink> links)
    {
        MemberReference reference = at.Reader.GetMemberReference(handle);
        if (reference.Parent.Kind == HandleKind.MethodDefinition)
        {
            MethodDefinitionHandle own = (MethodDefinitionHandle)reference.Parent;
            return (at.Module, at.Reader, at.File, at.Reader.GetMethodDefinition(own).GetDeclaringType(), own, at.Value);
        }

        List<WhatIsLink> forwards = [];
        if (ResolveType(at, reference.Parent, forwards, 0) is not { } type)
        {
            return null;
        }

        links.AddRange(forwards.Where(static l => l.Role == WhatIsLinkRole.ForwardedBy));
        bool field = reference.GetKind() == MemberReferenceKind.Field;
        string? wanted = field ? null : Unscoped(Shape(at.Names, reference.DecodeMethodSignature(at.Names, null)));
        (ClrModule Module, MetadataReader Reader, string File, TypeDefinitionHandle Type, Func<EntityHandle, string> Value)? current = type;
        for (int steps = 0; current is { } here && steps <= MaxSteps; steps++)
        {
            TypeDefinition definition = here.Reader.GetTypeDefinition(here.Type);
            var names = new ILNames(here.Reader, 0);
            if (field)
            {
                foreach (FieldDefinitionHandle candidate in definition.GetFields())
                {
                    if (here.Reader.StringComparer.Equals(here.Reader.GetFieldDefinition(candidate).Name, at.Reader.GetString(reference.Name)))
                    {
                        return (here.Module, here.Reader, here.File, here.Type, candidate, here.Value);
                    }
                }
            }
            else
            {
                MethodDefinitionHandle? byName = null;
                int named = 0;
                foreach (MethodDefinitionHandle candidate in definition.GetMethods())
                {
                    MethodDefinition method = here.Reader.GetMethodDefinition(candidate);
                    if (!here.Reader.StringComparer.Equals(method.Name, at.Reader.GetString(reference.Name)))
                    {
                        continue;
                    }

                    named++;
                    byName = candidate;
                    if (Unscoped(Shape(names, method.DecodeSignature(names, null))) == wanted)
                    {
                        return (here.Module, here.Reader, here.File, here.Type, candidate, here.Value);
                    }
                }

                // One method of the name whose signature reads differently, as through a type the reference names
                // by another assembly's version of it, is still the one meant.
                if (named == 1 && byName is { } only)
                {
                    return (here.Module, here.Reader, here.File, here.Type, only, here.Value);
                }
            }

            EntityHandle baseType = definition.BaseType;
            current = baseType.IsNil ? null : ResolveType(new Place(here.Module, here.Reader, here.File, names), baseType, [], steps + 1);
        }

        return null;
    }

    private static string Shape(ILNames names, MethodSignature<string> signature) =>
        $"{(signature.Header.IsInstance ? "instance " : string.Empty)}{signature.GenericParameterCount}{signature.ReturnType}({string.Join(", ", signature.ParameterTypes)})";

    // A name as IL assembly writes it, without the assemblies of the types it names.
    private static string Unscoped(string name) => Scopes().Replace(name, string.Empty);

    [GeneratedRegex(@"\[(?:\.module )?[A-Za-z_][^\]\[]*\]")]
    private static partial Regex Scopes();

    private ClrModule? Assembly(string name)
    {
        if (_assemblies is null)
        {
            _assemblies = new Dictionary<string, ClrModule>(StringComparer.OrdinalIgnoreCase);
            foreach (ClrModule module in runtime.EnumerateModules())
            {
                if (!module.IsDynamic && DumpAssemblies.NameOf(module) is { } assembly)
                {
                    _assemblies.TryAdd(assembly, module);
                }
            }
        }

        return _assemblies.GetValueOrDefault(name);
    }

    private static string? MethodTable(ClrModule module, TypeDefinitionHandle type)
    {
        int token = MetadataTokens.GetToken(type);
        ulong methodTable = module.EnumerateTypeDefToMethodTableMap().FirstOrDefault(m => m.Token == token).MethodTable;
        return methodTable == 0 ? null : Hex.Address(methodTable);
    }
}
