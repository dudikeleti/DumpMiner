// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>What code calls to get another copy of an assembly.</summary>
internal enum AssemblyLoadKind
{
    /// <summary>A constructor of <c>XmlSerializer</c> that does not look for an assembly it generated before.</summary>
    Serializer,

    /// <summary>A method that loads an assembly from bytes.</summary>
    Bytes,

    /// <summary>The method that starts an assembly made with <c>System.Reflection.Emit</c>.</summary>
    Builder,

    /// <summary>A constructor of an <c>AssemblyLoadContext</c>: each context loads its own copy of a file.</summary>
    Context,
}

/// <summary>A method of the program that makes the runtime load or generate another copy of an assembly at each call.</summary>
/// <param name="Method">The method, as the source has it.</param>
/// <param name="Module">The file name of its module.</param>
/// <param name="Call">What it calls, such as <c>Assembly.Load(Byte[])</c>.</param>
internal sealed record AssemblyLoadCall(string Method, string Module, string Call)
{
    private const string LoadContext = "System.Runtime.Loader.AssemblyLoadContext";

    /// <summary>
    /// The methods of the program's own modules that make such a call, module by module; when some of them name
    /// <paramref name="type"/> too, as <c>typeof</c> does, only those. And the files of modules that were not searched, as
    /// neither the dump nor this machine has their code.
    /// </summary>
    public static (List<AssemblyLoadCall> Calls, IReadOnlyList<string> Missing) Find(CodeReader code, ClrRuntime runtime, AssemblyLoadKind kind, string? type, CancellationToken cancellationToken)
    {
        List<(AssemblyLoadCall Call, bool NamesType)> found = [];
        SortedSet<string> missing = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> seen = [];
        foreach (ClrModule module in runtime.EnumerateModules().Where(static m => !m.IsDynamic && MemberScan.IsProgram(m)).DistinctBy(static m => m.Address))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (code.Reader(module) is not { } reader)
                {
                    missing.Add(CodeTarget.FileName(module));
                }
                else if (Calls(reader, module, kind) is { Count: > 0 } calls && seen.Add($"{CodeTarget.FileName(module)} {reader.GetGuid(reader.GetModuleDefinition().Mvid)}"))
                {
                    // Many copies of one assembly have the same code.
                    Search(module, reader, calls);
                }
            }
            catch (Exception ex) when (DumpOrigin.IsDamage(ex))
            {
                // The dump has damaged metadata of the module.
                missing.Add(CodeTarget.FileName(module));
            }
        }

        return ([.. found.Where(c => c.NamesType || !found.Exists(static f => f.NamesType)).Select(static c => c.Call).Distinct()], [.. missing]);

        void Search(ClrModule module, MetadataReader reader, Dictionary<int, (string Call, bool IsConstructor)> calls)
        {
            if (code.Sources(module).Image() is not (var image, _))
            {
                missing.Add(CodeTarget.FileName(module));
                return;
            }

            using var file = new PEReader(ImmutableCollectionsMarshal.AsImmutableArray(image));
            MetadataReader places = file.GetMetadataReader();
            HashSet<int> names = type is null ? [] : TokensOf(reader, type);
            foreach (MethodDefinitionHandle method in reader.MethodDefinitions)
            {
                ReadOnlySpan<byte> body = places.GetMethodDefinition(method).RelativeVirtualAddress is > 0 and var address ? MemberScan.Body(file, address) : default;
                string? call = null;
                bool namesType = false;
                for (int offset = 0; ILDecoder.NextToken(body, ref offset, out _, out OpCode operation, out int token);)
                {
                    namesType |= names.Contains(token);

                    // The constructor of a derived class calls that of its base, which makes no object.
                    if (calls.TryGetValue(token, out (string Call, bool IsConstructor) named) && named.IsConstructor == (operation == OpCodes.Newobj))
                    {
                        call ??= named.Call;
                    }
                }

                if (call is not null && code.Defined(module, reader, method) is { } member)
                {
                    found.Add((new AssemblyLoadCall(SourceName.Of(member), CodeTarget.FileName(module), call), namesType));
                }
            }
        }
    }

    // The tokens by which a module's code names a type.
    private static HashSet<int> TokensOf(MetadataReader reader, string type)
    {
        HashSet<int> tokens = [.. reader.TypeDefinitions.Where(t => CodeTarget.FullName(reader, t) == type).Select(static t => MetadataTokens.GetToken(t))];
        tokens.UnionWith(reader.TypeReferences
            .Where(t => reader.GetTypeReference(t) is var reference && $"{reader.GetString(reference.Namespace)}.{reader.GetString(reference.Name)}" == type)
            .Select(static t => MetadataTokens.GetToken(t)));
        return tokens;
    }

    // The tokens by which a module's code names the methods in question, and how C# names them.
    private static Dictionary<int, (string Call, bool IsConstructor)> Calls(MetadataReader reader, ClrModule module, AssemblyLoadKind kind)
    {
        Dictionary<int, (string, bool)> calls = [];
        var types = new DeclaredTypes(reader, default(GenericParameterHandleCollection), default, module);
        foreach (MemberReferenceHandle handle in reader.MemberReferences)
        {
            MemberReference member = reader.GetMemberReference(handle);
            if (member.Parent.Kind == HandleKind.TypeReference && member.GetKind() == MemberReferenceKind.Method)
            {
                TypeReference type = reader.GetTypeReference((TypeReferenceHandle)member.Parent);
                string name = reader.GetString(member.Name);
                string declaring = $"{reader.GetString(type.Namespace)}.{reader.GetString(type.Name)}";
                if (IsCandidate(kind, declaring, name))
                {
                    string[] parameters = [.. member.DecodeMethodSignature(types, null).ParameterTypes.Select(static p => p.Name)];
                    if (LoadsAnother(kind, parameters))
                    {
                        calls.Add(MetadataTokens.GetToken(handle), (Written(reader.GetString(type.Name), name, parameters), name == ".ctor"));
                    }
                }
            }
        }

        if (kind == AssemblyLoadKind.Context)
        {
            foreach (TypeDefinitionHandle handle in reader.TypeDefinitions)
            {
                TypeDefinition type = reader.GetTypeDefinition(handle);
                if (type.BaseType.Kind == HandleKind.TypeReference && reader.GetTypeReference((TypeReferenceHandle)type.BaseType) is var parent
                    && $"{reader.GetString(parent.Namespace)}.{reader.GetString(parent.Name)}" == LoadContext)
                {
                    foreach (MethodDefinitionHandle constructor in type.GetMethods().Where(m => reader.StringComparer.Equals(reader.GetMethodDefinition(m).Name, ".ctor")))
                    {
                        calls.Add(MetadataTokens.GetToken(constructor), ($"new {CodeTarget.FullName(reader, handle)}", true));
                    }
                }
            }
        }

        return calls;
    }

    private static bool IsCandidate(AssemblyLoadKind kind, string type, string method) => kind switch
    {
        AssemblyLoadKind.Serializer => (type, method) is ("System.Xml.Serialization.XmlSerializer", ".ctor"),
        AssemblyLoadKind.Bytes => (type, method) is ("System.Reflection.Assembly", "Load") or (LoadContext, "LoadFromStream"),
        AssemblyLoadKind.Builder => (type, method) is ("System.Reflection.Emit.AssemblyBuilder", "DefineDynamicAssembly") or ("System.AppDomain", "DefineDynamicAssembly"),
        AssemblyLoadKind.Context => (type, method) is (LoadContext, ".ctor"),
        _ => false,
    };

    // XmlSerializer(Type) and XmlSerializer(Type, String) look for the assembly that they generated before; no other
    // constructor does. Assembly.Load by name loads an assembly once.
    private static bool LoadsAnother(AssemblyLoadKind kind, string[] parameters) => kind switch
    {
        AssemblyLoadKind.Serializer => parameters is not ([] or ["System.Type"] or ["System.Type", "System.String"]),
        AssemblyLoadKind.Bytes => parameters is ["System.Byte[]" or "System.IO.Stream", ..],
        _ => true,
    };

    private static string Written(string type, string method, string[] parameters) =>
        $"{(method == ".ctor" ? $"new {type}" : $"{type}.{method}")}({string.Join(", ", parameters.Select(static p => ClrMapping.FileName(p.Replace('.', '/'))))})";
}
