// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Rules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>A method whose code names the member.</summary>
/// <param name="Module">The module that defines the method.</param>
/// <param name="Reader">Its metadata.</param>
/// <param name="Method">The method.</param>
/// <param name="Uses">Whether it names the member or one of its accessors.</param>
/// <param name="Makes">Whether it makes an object that has the member.</param>
internal sealed record MemberMethod(ClrModule Module, MetadataReader Reader, MethodDefinitionHandle Method, bool Uses, bool Makes);

/// <summary>Finds the methods of a dump's modules whose code names a member, or makes an object that has it.</summary>
internal sealed class MemberScan
{
    private readonly DumpSession _session;
    private readonly CodeReader _code;
    private readonly MemberTarget _target;
    private readonly HashSet<(ulong Module, EntityHandle Constructor)> _constructors = [];
    private readonly HashSet<string> _owners = [];

    private MemberScan(DumpSession session, CodeReader code, MemberTarget target)
    {
        _session = session;
        _code = code;
        _target = target;
    }

    /// <summary>The methods, module by module.</summary>
    public List<MemberMethod> Methods { get; } = [];

    /// <summary>The modules that could name the member and whose code neither the dump nor this machine has.</summary>
    public List<string> Unread { get; } = [];

    /// <summary>How many modules were searched.</summary>
    public int Modules { get; private set; }

    /// <summary>
    /// Searches the program's own modules, and the framework's too when the member is one of theirs: code that does not know
    /// the member cannot name it.
    /// </summary>
    public static MemberScan Run(DumpSession session, ClrRuntime runtime, CodeReader code, MemberTarget target, CancellationToken cancellationToken)
    {
        var scan = new MemberScan(session, code, target);
        bool ofFramework = !IsProgram(target.Module);
        List<(ClrModule Module, MetadataReader Reader)> modules = [];
        foreach (ClrModule module in runtime.EnumerateModules().Where(m => !m.IsDynamic && (ofFramework || IsProgram(m))).DistinctBy(static m => m.Address))
        {
            if (code.Reader(module) is { } reader)
            {
                modules.Add((module, reader));
            }
            else
            {
                scan.Unread.Add(CodeTarget.FileName(module));
            }
        }

        scan.FindOwners(modules);

        foreach ((ClrModule module, MetadataReader reader) in modules)
        {
            cancellationToken.ThrowIfCancellationRequested();
            scan.Search(module, reader);
        }

        scan.Modules = modules.Count;
        return scan;
    }

    /// <summary>Whether a constructor makes an object that has the member.</summary>
    public bool Makes(CodeMember constructor) => constructor.Definition is (var module, _, var handle) && _constructors.Contains((module.Address, handle));

    /// <summary>
    /// Whether a value of the type may be the object that has the member: the type itself, one that it is derived from or that
    /// is derived from it, or an interface of it. Of a method, what it is given counts too.
    /// </summary>
    public bool IsOwner(string type) => _owners.Contains(Definition(type));

    /// <summary>The name of a type without what stands for its type parameters.</summary>
    public static string Definition(string type) => type.IndexOf('<', StringComparison.Ordinal) is > 0 and var arguments ? type[..arguments] : type;

    /// <summary>Whether a module is the program's own or a library's, and not a part of .NET.</summary>
    public static bool IsProgram(ClrModule module) => RuleSupport.IsProgramFrame("Program.Main", CodeTarget.FileName(module));

    // The types whose objects have the member, with the constructors that make one with the field.
    private void FindOwners(List<(ClrModule Module, MetadataReader Reader)> modules)
    {
        (ClrModule home, MetadataReader homeReader) = (_target.Module, _target.Reader);
        TypeDefinitionHandle declaring = _target.Handle.Kind == HandleKind.FieldDefinition
            ? homeReader.GetFieldDefinition((FieldDefinitionHandle)_target.Handle).GetDeclaringType()
            : homeReader.GetMethodDefinition((MethodDefinitionHandle)_target.Handle).GetDeclaringType();
        AddBaseTypes(home, homeReader, declaring);
        _owners.UnionWith(_target.Member.Parameters.Select(static p => Definition(p.Type.Name)));

        bool makes = _target.Member is { IsField: true, IsStatic: false, OfStruct: false };
        HashSet<(ulong, TypeDefinitionHandle)> types = [(home.Address, declaring)];
        Dictionary<(ulong, TypeDefinitionHandle), bool> known = [];
        foreach ((ClrModule module, MetadataReader reader) in modules)
        {
            foreach (TypeDefinitionHandle type in reader.TypeDefinitions)
            {
                if (IsDerived(module, reader, type, 0))
                {
                    _owners.Add(Definition(CodeMember.TypeName(reader, type)));
                    foreach (MethodDefinitionHandle method in reader.GetTypeDefinition(type).GetMethods())
                    {
                        if (makes && reader.StringComparer.Equals(reader.GetMethodDefinition(method).Name, ".ctor"))
                        {
                            _constructors.Add((module.Address, method));
                        }
                    }
                }
            }
        }

        bool IsDerived(ClrModule module, MetadataReader reader, TypeDefinitionHandle type, int depth)
        {
            var key = (module.Address, type);
            if (types.Contains(key))
            {
                return true;
            }

            if (!known.TryGetValue(key, out bool derives))
            {
                TypeDefinition definition = reader.GetTypeDefinition(type);
                derives = depth < MaxBaseTypes && (definition.Attributes & TypeAttributes.Interface) == 0
                    && _code.Definition(module, reader, definition.BaseType) is (var baseModule, var baseReader, var baseType) && IsDerived(baseModule, baseReader, baseType, depth + 1);
                known[key] = derives;
            }

            return derives;
        }
    }

    private void AddBaseTypes(ClrModule home, MetadataReader homeReader, TypeDefinitionHandle declaring)
    {
        (ClrModule Module, MetadataReader Reader, TypeDefinitionHandle Type)? at = (home, homeReader, declaring);
        for (int depth = 0; at is (var module, var reader, var type) && depth < MaxBaseTypes && !reader.GetTypeDefinition(type).BaseType.IsNil; depth++)
        {
            _owners.Add(Definition(CodeMember.TypeName(reader, type)));
            foreach (InterfaceImplementationHandle implemented in reader.GetTypeDefinition(type).GetInterfaceImplementations())
            {
                if (_code.Definition(module, reader, reader.GetInterfaceImplementation(implemented).Interface) is (_, var contractReader, var contract))
                {
                    _owners.Add(Definition(CodeMember.TypeName(contractReader, contract)));
                }
            }

            at = _code.Definition(module, reader, reader.GetTypeDefinition(type).BaseType);
        }
    }

    // More base types than any program has: damaged metadata can name a type as its own base.
    private const int MaxBaseTypes = 64;

    private void Search(ClrModule module, MetadataReader reader)
    {
        HashSet<int> uses = [];
        HashSet<int> makes = [];
        Tokens(module, reader, uses, makes);
        if (uses.Count == 0 && makes.Count == 0)
        {
            return;
        }

        if (_code.Sources(module).Image() is not (var image, _))
        {
            Unread.Add(CodeTarget.FileName(module));
            return;
        }

        using var file = new PEReader(ImmutableCollectionsMarshal.AsImmutableArray(image));

        // The build for another system has the same methods, with their code at other places.
        MetadataReader places = file.GetMetadataReader();
        foreach (MethodDefinitionHandle method in reader.MethodDefinitions)
        {
            ReadOnlySpan<byte> body = places.GetMethodDefinition(method).RelativeVirtualAddress is > 0 and var address ? Body(file, address) : default;
            (bool used, bool made) = (false, false);
            for (int offset = 0; ILDecoder.NextMember(body, ref offset, out _, out OpCode code, out int token);)
            {
                used |= uses.Contains(token);
                made |= code == OpCodes.Newobj && makes.Contains(token);
            }

            // What a record is copied with makes an object that has whatever the first one has.
            made &= !reader.StringComparer.Equals(reader.GetMethodDefinition(method).Name, "<Clone>$");
            if ((used && !_target.IsAccessor(module, method)) || made)
            {
                Methods.Add(new MemberMethod(module, reader, method, used, made));
            }
        }
    }

    /// <summary>The IL at an address of a module's file; empty when it is damaged.</summary>
    public static unsafe ReadOnlySpan<byte> Body(PEReader file, int address)
    {
        try
        {
            BlobReader il = file.GetMethodBody(address).GetILReader();
            return new ReadOnlySpan<byte>(il.StartPointer, il.Length);
        }
        catch (BadImageFormatException)
        {
            return default;
        }
    }

    // The tokens by which the module's code names the member, and the constructors.
    private void Tokens(ClrModule module, MetadataReader reader, HashSet<int> uses, HashSet<int> makes)
    {
        if (_target.Member.Definition is (var home, _, var defined) && home.Address == module.Address)
        {
            uses.Add(MetadataTokens.GetToken(defined));
        }

        foreach (MethodDefinitionHandle method in reader.MethodDefinitions)
        {
            if (_target.IsReached(module, method))
            {
                uses.Add(MetadataTokens.GetToken(method));
            }

            if (_constructors.Contains((module.Address, method)))
            {
                makes.Add(MetadataTokens.GetToken(method));
            }
        }

        foreach (MemberReferenceHandle handle in reader.MemberReferences)
        {
            string name = reader.GetString(reader.GetMemberReference(handle).Name);
            bool constructor = name == ".ctor" && _constructors.Count > 0;
            if ((constructor || _target.Names.Contains(name)) && _code.Defined(module, reader, handle) is { } member)
            {
                if (constructor ? Makes(member) : _target.IsReached(member))
                {
                    (constructor ? makes : uses).Add(MetadataTokens.GetToken(handle));
                }
            }
        }

        for (int row = 1; row <= reader.GetTableRowCount(TableIndex.MethodSpec); row++)
        {
            MethodSpecificationHandle handle = MetadataTokens.MethodSpecificationHandle(row);
            if (uses.Contains(MetadataTokens.GetToken(reader.GetMethodSpecification(handle).Method)))
            {
                uses.Add(MetadataTokens.GetToken(handle));
            }
        }
    }
}
