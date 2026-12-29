// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>Reads the IL of a dump's methods as operations, and finds the methods and fields that they name.</summary>
internal sealed class CodeReader(DumpSession session, ClrRuntime runtime)
{
    // A class derives from another through at most this many: more is a cycle in damaged metadata.
    private const int MaxBaseTypes = 64;

    private readonly TokenLookup _lookup = new(session, runtime);
    private readonly Dictionary<ulong, ModuleSources> _sources = [];
    private readonly Dictionary<(ulong Module, int Token), ILMethod?> _methods = [];
    private readonly Dictionary<ulong, ILMethod?> _running = [];

    // The same by the definition: what a small dump has of the methods on the stack, it has nowhere else.
    private readonly Dictionary<(ulong Module, int Token), ILMethod> _found = [];
    private readonly Dictionary<(ulong Module, int Token, int Method), CodeMember?> _members = [];
    private readonly Dictionary<(ulong Module, int Type, int Token, int Method), CodeMember?> _ofStructs = [];
    private readonly Dictionary<(ulong Module, int Token), ulong> _loaded = [];
    private readonly Dictionary<(ulong Module, int Token), bool> _oneLayout = [];
    private readonly Dictionary<(CodeMember Called, ulong Module, TypeDefinitionHandle Type), CodeMember?> _overrides = [];
    private DerivedClasses? _derived;

    /// <summary>Tells how the runtime compiled the methods.</summary>
    public CompiledCode Compiled { get; } = new(session);

    /// <summary>The IL the runtime compiled a method from; null when neither the dump nor its files have it, and for a method made while the program ran.</summary>
    public ILMethod? Method(ClrMethod method)
    {
        if (!_running.TryGetValue(method.MethodDesc, out ILMethod? read))
        {
            read = Handle(method) is { } handle && _lookup.Reader(method.Type.Module) is { } reader && TokenLookup.Has(reader, method.MetadataToken)
                && (MethodBodyReader.ReadCode(session, method) ?? AutoAccessor.CodeOf(reader, handle)) is { } code
                    ? Create(method.Type.Module, reader, handle, code)
                    : null;
            _running.Add(method.MethodDesc, read);
            if (read is not null)
            {
                _found.TryAdd((read.Module.Address, read.Token), read);
            }
        }

        return read;
    }

    /// <summary>Whether a method of the program has IL that neither the dump nor this machine has.</summary>
    public bool Lacks(ClrMethod method) =>
        IsOfProgram(method.Type.Module) && Method(method) is null && MethodBodyReader.ReadCode(session, method) is null
        && (Reader(method.Type.Module) is not { } reader
            || (Handle(method) is { } handle && TokenLookup.Has(reader, method.MetadataToken) && MethodBodyReader.WhyNoIL(reader.GetMethodDefinition(handle)) is null));

    /// <summary>Whether a method that code names has IL that neither the dump nor this machine has.</summary>
    public bool Lacks(CodeMember member) => member.Definition is ({ } module, { } reader, { Kind: HandleKind.MethodDefinition } definition)
        ? Lacks(module, reader, (MethodDefinitionHandle)definition)
        : Method(member) is null;

    /// <summary>Whether one of a module's methods has IL that neither the dump nor this machine has.</summary>
    public bool Lacks(ClrModule module, MetadataReader reader, MethodDefinitionHandle method) =>
        Method(module, reader, method) is null && MethodBodyReader.WhyNoIL(reader.GetMethodDefinition(method)) is null;

    /// <summary>Whether a module is a file of the program: not a part of .NET, nor an assembly made while the program ran, which has no file to look for.</summary>
    public static bool IsOfProgram(ClrModule module) => !module.IsDynamic && MemberScan.IsProgram(module);

    /// <summary>The IL its module defines for a method that code names; null for a field, for a method without IL, and when neither the dump nor its files have it.</summary>
    public ILMethod? Method(CodeMember member)
    {
        if (member is not { IsField: false, Definition: ({ } module, { } reader, { Kind: HandleKind.MethodDefinition } definition) })
        {
            return null;
        }

        return Method(module, reader, (MethodDefinitionHandle)definition);
    }

    /// <summary>The IL a module defines for one of its methods; null for a method without IL, and when neither the dump nor its files have it.</summary>
    public ILMethod? Method(ClrModule module, MetadataReader reader, MethodDefinitionHandle method)
    {
        var key = (module.Address, MetadataTokens.GetToken(method));
        if (!_methods.TryGetValue(key, out ILMethod? read))
        {
            read = (MethodBodyReader.ReadCode(session, Sources(module), reader, method) ?? AutoAccessor.CodeOf(reader, method)) is { } code ? Create(module, reader, method, code) : null;
            _methods.Add(key, read);
        }

        return read ?? _found.GetValueOrDefault(key);
    }

    /// <summary>Where the parts of a module are read from.</summary>
    public ModuleSources Sources(ClrModule module)
    {
        if (!_sources.TryGetValue(module.Address, out ModuleSources? sources))
        {
            _sources.Add(module.Address, sources = new ModuleSources(session, module));
        }

        return sources;
    }

    /// <summary>The metadata of a module; null when neither the dump nor its files have it.</summary>
    public MetadataReader? Reader(ClrModule module) => _lookup.Reader(module);

    /// <summary>The method or field that a module defines or refers to, in the module that defines it; null when the dump lacks that module.</summary>
    public CodeMember? Defined(ClrModule module, MetadataReader reader, EntityHandle member)
    {
        try
        {
            return _lookup.Member(module, reader, member) is (var definingModule, var definingReader, { IsNil: false } definition) ? Member(definingModule, definingReader, definition) : null;
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    /// <summary>The definition that a type token of a module leads to; null when the dump lacks the module that defines it.</summary>
    public (ClrModule Module, MetadataReader Reader, TypeDefinitionHandle Type)? Definition(ClrModule module, MetadataReader reader, EntityHandle type)
    {
        try
        {
            return !type.IsNil && _lookup.Definition(module, reader, type) is (var defining, var token) && _lookup.Reader(defining) is { } definingReader
                ? (defining, definingReader, (TypeDefinitionHandle)MetadataTokens.EntityHandle(token))
                : null;
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    /// <summary>The code of a state machine, which the compiler makes for an async method or an iterator; null when a type is none.</summary>
    /// <param name="module">The module that defines the type.</param>
    /// <param name="reader">The module's metadata.</param>
    /// <param name="type">The type.</param>
    public CodeMember? OfStateMachine(ClrModule module, MetadataReader reader, TypeDefinitionHandle type)
    {
        foreach (MethodDefinitionHandle part in reader.GetTypeDefinition(type).GetMethods())
        {
            if (reader.StringComparer.Equals(reader.GetMethodDefinition(part).Name, "MoveNext"))
            {
                return Defined(module, reader, part);
            }
        }

        return null;
    }

    /// <summary>The method or field that a token in a method's IL names; null when the metadata does not tell.</summary>
    public CodeMember? Member(ILMethod from, int token)
    {
        var key = (from.Module.Address, token, from.Token);
        if (!_members.TryGetValue(key, out CodeMember? member))
        {
            try
            {
                EntityHandle handle = MetadataTokens.EntityHandle(token);
                member = TokenLookup.Has(from.Reader, token) && Member(from.Module, from.Reader, from.Handle, handle) is { } found ? WithArguments(found, from, handle) : null;
            }
            catch (BadImageFormatException)
            {
                // Damaged metadata names nothing.
            }

            _members.Add(key, member);
        }

        return member;
    }

    /// <summary>The method that runs when a method's IL calls <paramref name="token"/> by the address of a struct; null when <paramref name="type"/> names none, and when that is not known.</summary>
    public CodeMember? OfStruct(ILMethod from, int type, int token)
    {
        var key = (from.Module.Address, type, token, from.Token);
        if (!_ofStructs.TryGetValue(key, out CodeMember? member))
        {
            member = Member(from, token) is { IsVirtual: true } called && TokenLookup.Has(from.Reader, type)
                && Definition(from.Module, from.Reader, MetadataTokens.EntityHandle(type)) is (var module, var reader, var found) && IsStruct(reader, found)
                    ? Override(called, module, reader, found)
                    : null;
            _ofStructs.Add(key, member);
        }

        return member;
    }

    /// <summary>The type a token in a method's IL names; null when the metadata does not tell.</summary>
    public DeclaredType? Type(ILMethod from, int token)
    {
        if (!TokenLookup.Has(from.Reader, token))
        {
            return null;
        }

        var types = new DeclaredTypes(from.Reader, from.Reader.GetMethodDefinition(from.Handle), from.Module);
        EntityHandle handle = MetadataTokens.EntityHandle(token);
        try
        {
            return handle.Kind switch
            {
                HandleKind.TypeDefinition => types.GetTypeFromDefinition(from.Reader, (TypeDefinitionHandle)handle, IsStruct(from.Module, from.Reader, handle) ? StructKind : ClassKind),
                HandleKind.TypeReference => types.GetTypeFromReference(from.Reader, (TypeReferenceHandle)handle, IsStruct(from.Module, from.Reader, handle) ? StructKind : ClassKind),
                HandleKind.TypeSpecification => types.GetTypeFromSpecification(from.Reader, null, (TypeSpecificationHandle)handle, 0),
                _ => null,
            };
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    /// <summary>Whether the type that a token in a method's IL names is an interface; null for an instantiation of a generic type, and when it is not found.</summary>
    public bool? IsPlainInterface(ILMethod from, int token) => TokenLookup.Has(from.Reader, token)
        && MetadataTokens.EntityHandle(token) is { Kind: HandleKind.TypeDefinition or HandleKind.TypeReference } named
        && _lookup.Definition(from.Module, from.Reader, named) is (var defining, var definition) && _lookup.Reader(defining) is { } reader
            ? (reader.GetTypeDefinition((TypeDefinitionHandle)MetadataTokens.EntityHandle(definition)).Attributes & TypeAttributes.Interface) != 0
            : null;

    /// <summary>Whether a token in a method's IL names a type parameter that only stands for classes, interfaces and the like.</summary>
    public static bool IsReferenceParameter(ILMethod from, int token)
    {
        if (!TokenLookup.Has(from.Reader, token) || MetadataTokens.EntityHandle(token) is not { Kind: HandleKind.TypeSpecification } specification)
        {
            return false;
        }

        BlobReader signature = from.Reader.GetBlobReader(from.Reader.GetTypeSpecification((TypeSpecificationHandle)specification).Signature);
        MethodDefinition method = from.Reader.GetMethodDefinition(from.Handle);
        GenericParameterHandleCollection? parameters = signature.ReadSignatureTypeCode() switch
        {
            SignatureTypeCode.GenericMethodParameter => method.GetGenericParameters(),
            SignatureTypeCode.GenericTypeParameter => from.Reader.GetTypeDefinition(method.GetDeclaringType()).GetGenericParameters(),
            _ => null,
        };
        return parameters is { } known && signature.TryReadCompressedInteger(out int index) && index < known.Count
            && (from.Reader.GetGenericParameter(known[index]).Attributes & GenericParameterAttributes.ReferenceTypeConstraint) != 0;
    }

    /// <summary>The method that a type's object runs when code calls <paramref name="called"/> through it; <paramref name="called"/> itself when nothing overrides it, null when that is not known.</summary>
    public CodeMember? Override(CodeMember called, ClrType type) => !called.IsVirtual ? called
        : type.MetadataToken >> 24 == (int)HandleKind.TypeDefinition && _lookup.Reader(type.Module) is { } reader && TokenLookup.Has(reader, type.MetadataToken)
            ? Override(called, type.Module, reader, (TypeDefinitionHandle)MetadataTokens.EntityHandle(type.MetadataToken))
            : null;

    /// <summary>The method that runs when code calls <paramref name="called"/> through the object that a constructor just made; null when that is not known.</summary>
    public CodeMember? OverrideInNew(CodeMember called, CodeMember constructor) => constructor.Definition is (var module, var reader, { Kind: HandleKind.MethodDefinition } handle)
        ? Override(called, module, reader, reader.GetMethodDefinition((MethodDefinitionHandle)handle).GetDeclaringType())
        : null;

    /// <summary>
    /// The method that an object runs when code calls <paramref name="called"/> through it and declares it as a class or an
    /// interface whose objects all run the same one, also those of the classes that derive from it or implement it; null when
    /// they do not, and when that is not known.
    /// </summary>
    public CodeMember? Override(CodeMember called, DeclaredType type)
    {
        if (type.Kind == ClrElementType.String)
        {
            return Override(called, runtime.Heap.StringType);
        }

        if (type is not { Kind: ClrElementType.Class, Token: not 0 } || _lookup.Reader(type.Module) is not { } reader
            || Definition(type.Module, reader, MetadataTokens.EntityHandle(type.Token)) is not (var module, var defining, var declared))
        {
            return null;
        }

        var key = (called, module.Address, declared);
        if (!_overrides.TryGetValue(key, out CodeMember? only))
        {
            foreach (CodeMember? each in Overrides(called, module, defining, declared))
            {
                // A struct is in an object of its own when code calls it by an interface.
                if (each is not { OfStruct: false } found || only?.Is(found) == false)
                {
                    only = null;
                    break;
                }

                only = found;
            }

            _overrides.Add(key, only);
        }

        return only;
    }

    /// <summary>
    /// The methods that can run when code calls <paramref name="called"/> by an object; null when that is not known, as for what
    /// calls a delegate, and for a method that a class of .NET has which any class can derive from.
    /// </summary>
    public IReadOnlyList<CodeMember>? Overrides(CodeMember called) => called.CallsDelegate ? null
        : !called.IsVirtual ? [called]
        : called.Definition is (var module, var reader, { Kind: HandleKind.MethodDefinition } handle)
            && Overrides(called, module, reader, reader.GetMethodDefinition((MethodDefinitionHandle)handle).GetDeclaringType()).ToArray() is [_, ..] all && all.OfType<CodeMember>().ToArray() is var found && found.Length == all.Length
                ? found
                : null;

    // The method that runs for each class that is or derives from a type, or implements it; none when these are not known.
    private IEnumerable<CodeMember?> Overrides(CodeMember called, ClrModule module, MetadataReader reader, TypeDefinitionHandle type) => Derived.With(module, reader, type)
        .Where(static t => (t.Reader.GetTypeDefinition(t.Type).Attributes & TypeAttributes.Abstract) == 0).Select(t => Override(called, t.Module, t.Reader, t.Type));

    /// <summary>
    /// Whether objects that code declares as a type can run different methods when it calls <paramref name="called"/> by them,
    /// for all that the type says: those of an interface, of a class that is not the last with that method, and delegates.
    /// </summary>
    public bool IsOpen(DeclaredType type, CodeMember called) => type.Kind == ClrElementType.Object ? called is { IsVirtual: true, Type: "System.Object" }
        : type is { Kind: ClrElementType.Class, Token: not 0 } && _lookup.Reader(type.Module) is { } reader
        && Definition(type.Module, reader, MetadataTokens.EntityHandle(type.Token)) is (var module, var defining, var declared)
        && (called.CallsDelegate || (defining.GetTypeDefinition(declared).Attributes is var attributes && ((attributes & TypeAttributes.Interface) != 0
            || ((attributes & TypeAttributes.Sealed) == 0 && called.Definition is (var of, var definitions, { Kind: HandleKind.MethodDefinition } handle)
                && definitions.GetMethodDefinition((MethodDefinitionHandle)handle) is var method && (method.Attributes & MethodAttributes.Final) == 0 && of.Address == module.Address && method.GetDeclaringType() == declared))));

    /// <summary>Whether a class of the program can have a method of its own that runs when code calls this one by an object.</summary>
    public bool MayOverride(CodeMember called) => Derived.MayOverride(called);

    /// <summary>Whether values of a type run no code of the program: strings, numbers, and the structs of .NET that are not generic.</summary>
    public bool IsOfFramework(DeclaredType type) => type.Kind switch
    {
        ClrElementType.String => true,
        ClrElementType.Struct => type is { Token: not 0, Arguments.IsEmpty: true } && _lookup.Reader(type.Module) is { } reader
            && Definition(type.Module, reader, MetadataTokens.EntityHandle(type.Token)) is (var module, _, _) && !IsOfProgram(module),
        _ => type.Kind.IsPrimitive,
    };

    /// <summary>
    /// Whether .NET's own code goes through the items of objects that code declares as a type: arrays, and the collections that
    /// keep their items themselves, unless a class of the program derives from one and does it another way.
    /// </summary>
    public bool IsCollection(DeclaredType type) => type.Kind is ClrElementType.SZArray
        || (type is { Kind: ClrElementType.Class, Token: not 0 } && _lookup.Reader(type.Module) is { } reader && Definition(type.Module, reader, MetadataTokens.EntityHandle(type.Token)) is (var module, var defining, var declared)
            && !IsOfProgram(module) && defining.GetTypeDefinition(declared) is var definition && (definition.Attributes & TypeAttributes.Interface) == 0
            && defining.StringComparer.Equals(definition.Namespace, "System.Collections.Generic") && !Derived.MayReplace(module, declared, "GetEnumerator"));

    /// <summary>Whether what code declares as a type can be a delegate or an object by which it runs the program's code: one of an interface, or of a class of the program.</summary>
    public bool MayRunProgram(DeclaredType type) => type.Kind switch
    {
        ClrElementType.Object or ClrElementType.SZArray or ClrElementType.Array => false,
        ClrElementType.Class or ClrElementType.Struct => type.Token == 0 || _lookup.Reader(type.Module) is not { } reader
            || Definition(type.Module, reader, MetadataTokens.EntityHandle(type.Token)) is not (var module, var defining, var declared)
            || IsOfProgram(module) || (defining.GetTypeDefinition(declared).Attributes & TypeAttributes.Interface) != 0 || IsBase(defining, declared, "MulticastDelegate"),
        _ => false,
    };

    /// <summary>Whether the runtime loaded a type of its own library, by its name in the metadata; true when that is not known.</summary>
    public bool IsLoaded(string space, string name)
    {
        ClrModule library = runtime.BaseClassLibrary;
        if (_lookup.Reader(library) is not { } reader)
        {
            return true;
        }

        TypeDefinitionHandle type = reader.TypeDefinitions.FirstOrDefault(t => reader.GetTypeDefinition(t) is var definition
            && reader.StringComparer.Equals(definition.Name, name) && reader.StringComparer.Equals(definition.Namespace, space));
        return !type.IsNil && Loaded(library, type) is not null;
    }

    private DerivedClasses Derived => _derived ??= new DerivedClasses(runtime, this);

    private CodeMember? Override(CodeMember called, ClrModule module, MetadataReader reader, TypeDefinitionHandle type)
    {
        for (int steps = 0; steps < MaxBaseTypes; steps++)
        {
            // What a class says to implement a method comes before what has the method's name.
            TypeDefinition definition = reader.GetTypeDefinition(type);
            MethodDefinitionHandle[] found = [.. definition.GetMethodImplementations().Select(reader.GetMethodImplementation)
                .Where(m => m.MethodBody.Kind == HandleKind.MethodDefinition && reader.StringComparer.Equals(DerivedClasses.NameOf(reader, m.MethodDeclaration), called.Name)
                    && Member(module, reader, (MethodDefinitionHandle)m.MethodBody, m.MethodDeclaration)?.Is(called) == true)
                .Select(static m => (MethodDefinitionHandle)m.MethodBody)];
            if (found.Length == 0)
            {
                found = [.. definition.GetMethods()
                    .Where(m => reader.StringComparer.Equals(reader.GetMethodDefinition(m).Name, called.Name)
                        && (reader.GetMethodDefinition(m).Attributes & (MethodAttributes.Virtual | MethodAttributes.Abstract)) == MethodAttributes.Virtual)];
            }

            foreach (MethodDefinitionHandle handle in found)
            {
                if (Member(module, reader, handle, handle) is { } member && member.Parameters.Length == called.Parameters.Length)
                {
                    // Overloads that take as many parameters are not told apart.
                    return found.Length == 1 ? member : null;
                }
            }

            if (Definition(module, reader, reader.GetTypeDefinition(type).BaseType) is not { } above)
            {
                return null;
            }

            (module, reader, type) = above;
        }

        return null;
    }

    /// <summary>The type the runtime loaded for the definition that declares a member; null when it loaded none.</summary>
    public ClrType? DeclaringType(CodeMember member)
    {
        if (member.Definition is not ({ } module, { } reader, var handle))
        {
            return null;
        }

        return Loaded(module, handle.Kind == HandleKind.FieldDefinition
            ? reader.GetFieldDefinition((FieldDefinitionHandle)handle).GetDeclaringType()
            : reader.GetMethodDefinition((MethodDefinitionHandle)handle).GetDeclaringType());
    }

    private ClrType? Loaded(ClrModule module, TypeDefinitionHandle type)
    {
        var key = (module.Address, MetadataTokens.GetToken(type));
        if (!_loaded.TryGetValue(key, out ulong methodTable))
        {
            methodTable = module.EnumerateTypeDefToMethodTableMap().FirstOrDefault(m => m.Token == key.Item2).MethodTable;
            _loaded.Add(key, methodTable);
        }

        return methodTable == 0 ? null : runtime.GetTypeByMethodTable(methodTable);
    }

    /// <summary>
    /// Whether the fields of the type that declares a member are at the same places in every instantiation of it: it is not
    /// generic, or keeps its type parameters behind references alone.
    /// </summary>
    public bool HasOneLayout(CodeMember member)
    {
        if (member.Definition is not (var module, { } reader, { Kind: HandleKind.FieldDefinition } handle))
        {
            return false;
        }

        TypeDefinitionHandle declaring = reader.GetFieldDefinition((FieldDefinitionHandle)handle).GetDeclaringType();
        TypeDefinition type = reader.GetTypeDefinition(declaring);
        if (type.GetGenericParameters().Count == 0)
        {
            return true;
        }

        var key = (module.Address, MetadataTokens.GetToken(declaring));
        if (!_oneLayout.TryGetValue(key, out bool same))
        {
            var types = new DeclaredTypes(reader, type.GetGenericParameters(), default, module);
            same = type.BaseType.Kind != HandleKind.TypeSpecification && type.GetFields().Select(reader.GetFieldDefinition)
                .Where(static f => (f.Attributes & FieldAttributes.Static) == 0)
                .All(f => f.DecodeSignature(types, null) is var declared && declared.Kind is not ClrElementType.Var && !(declared.Kind == ClrElementType.Struct && declared.Name.Contains('<', StringComparison.Ordinal)));
            _oneLayout.Add(key, same);
        }

        return same;
    }

    // ECMA-335 II.23.1.16: ELEMENT_TYPE_VALUETYPE and ELEMENT_TYPE_CLASS.
    private const byte StructKind = 0x11;
    private const byte ClassKind = 0x12;

    private static MethodDefinitionHandle? Handle(ClrMethod method) =>
        method.MetadataToken >> 24 == (int)HandleKind.MethodDefinition && (method.MetadataToken & 0xFFFFFF) != 0 ? (MethodDefinitionHandle)MetadataTokens.EntityHandle(method.MetadataToken) : null;

    private ILMethod? Create(ClrModule module, MetadataReader reader, MethodDefinitionHandle handle, MethodBodyCode code)
    {
        try
        {
            if (Member(module, reader, handle, handle) is not { } member)
            {
                return null;
            }

            ImmutableArray<DeclaredType> locals = code.Locals.IsNil
                ? []
                : reader.GetStandaloneSignature(code.Locals).DecodeLocalSignature(new DeclaredTypes(reader, reader.GetMethodDefinition(handle), module), null);
            return new ILMethod
            {
                Member = member,
                Module = module,
                Reader = reader,
                Handle = handle,
                Operations = ILDecoder.Read(code.IL),
                Locals = locals,
                Regions = code.Regions,
            };
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    // The member a handle names, with its signature as the module that names it writes it.
    private CodeMember? Member(ClrModule module, MetadataReader reader, MethodDefinitionHandle from, EntityHandle handle)
    {
        var types = new DeclaredTypes(reader, reader.GetMethodDefinition(from), module);
        if (_lookup.Member(module, reader, handle) is (var definingModule, var definingReader, { IsNil: false } definition))
        {
            return Member(definingModule, definingReader, definition);
        }

        if (handle.Kind == HandleKind.MethodSpecification)
        {
            handle = reader.GetMethodSpecification((MethodSpecificationHandle)handle).Method;
        }

        if (handle.Kind != HandleKind.MemberReference)
        {
            return null;
        }

        // The methods of an array, and members of a module the dump lacks, have only the reference.
        MemberReference reference = reader.GetMemberReference((MemberReferenceHandle)handle);
        DeclaredType? parent = reference.Parent.Kind switch
        {
            HandleKind.TypeReference => types.GetTypeFromReference(reader, (TypeReferenceHandle)reference.Parent, 0),
            HandleKind.TypeSpecification => types.GetTypeFromSpecification(reader, null, (TypeSpecificationHandle)reference.Parent, 0),
            HandleKind.TypeDefinition => types.GetTypeFromDefinition(reader, (TypeDefinitionHandle)reference.Parent, 0),
            _ => null,
        };
        if (parent is null)
        {
            return null;
        }

        string name = reader.GetString(reference.Name);
        if (reference.GetKind() == MemberReferenceKind.Field)
        {
            // A reference does not say whether its field is static; the operation that uses it does.
            return new CodeMember { Type = parent.Name, Name = name, ValueType = reference.DecodeFieldSignature(types, null), IsField = true, IsStatic = false };
        }

        MethodSignature<DeclaredType> signature = reference.DecodeMethodSignature(types, null);
        return new CodeMember
        {
            Type = parent.Name,
            Name = name,
            ValueType = signature.ReturnType,
            Parameters = [.. signature.ParameterTypes.Select(static t => new CodeParameter(string.Empty, t, ParameterAttributes.None))],
            IsField = false,
            IsStatic = !signature.Header.IsInstance,
            IsVirtual = parent.Kind is not ClrElementType.Array,
            OfArray = parent.Kind == ClrElementType.Array,
        };
    }

    // The types that a token of the method's code makes a generic type and a generic method with.
    private static CodeMember WithArguments(CodeMember member, ILMethod from, EntityHandle handle)
    {
        var types = new DeclaredTypes(from.Reader, from.Reader.GetMethodDefinition(from.Handle), from.Module);
        if (handle.Kind == HandleKind.MethodSpecification)
        {
            MethodSpecification specification = from.Reader.GetMethodSpecification((MethodSpecificationHandle)handle);
            member = member with { OfMethod = specification.DecodeSignature(types, null) };
            handle = specification.Method;
        }

        return handle.Kind == HandleKind.MemberReference && from.Reader.GetMemberReference((MemberReferenceHandle)handle).Parent is { Kind: HandleKind.TypeSpecification } parent
            ? member with { OfType = types.GetTypeFromSpecification(from.Reader, null, (TypeSpecificationHandle)parent, 0).Arguments }
            : member;
    }

    // A method or a field, by its definition.
    private static CodeMember Member(ClrModule module, MetadataReader reader, EntityHandle handle)
    {
        if (handle.Kind == HandleKind.FieldDefinition)
        {
            FieldDefinition field = reader.GetFieldDefinition((FieldDefinitionHandle)handle);
            TypeDefinition owner = reader.GetTypeDefinition(field.GetDeclaringType());
            return new CodeMember
            {
                Type = CodeMember.TypeName(reader, field.GetDeclaringType()),
                Name = reader.GetString(field.Name),
                ValueType = field.DecodeSignature(new DeclaredTypes(reader, owner.GetGenericParameters(), default, module), null),
                IsField = true,
                IsStatic = (field.Attributes & FieldAttributes.Static) != 0,
                OfStruct = IsStruct(reader, field.GetDeclaringType()),
                Definition = (module, reader, handle),
            };
        }

        MethodDefinition method = reader.GetMethodDefinition((MethodDefinitionHandle)handle);
        MethodSignature<DeclaredType> signature = method.DecodeSignature(new DeclaredTypes(reader, method, module), null);
        var parameters = new CodeParameter[signature.ParameterTypes.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            parameters[i] = new CodeParameter(string.Empty, signature.ParameterTypes[i], ParameterAttributes.None);
        }

        foreach (Parameter parameter in method.GetParameters().Select(reader.GetParameter))
        {
            if (parameter.SequenceNumber is > 0 and var number && number <= parameters.Length)
            {
                parameters[number - 1] = parameters[number - 1] with { Name = reader.GetString(parameter.Name), Attributes = parameter.Attributes };
            }
        }

        return new CodeMember
        {
            Type = CodeMember.TypeName(reader, method.GetDeclaringType()),
            Name = reader.GetString(method.Name),
            ValueType = signature.ReturnType,
            Parameters = [.. parameters],
            IsField = false,
            IsStatic = (method.Attributes & MethodAttributes.Static) != 0,
            IsVirtual = (method.Attributes & (MethodAttributes.Virtual | MethodAttributes.Final)) == MethodAttributes.Virtual
                && (reader.GetTypeDefinition(method.GetDeclaringType()).Attributes & TypeAttributes.Sealed) == 0,
            OfStruct = IsStruct(reader, method.GetDeclaringType()),
            Definition = (module, reader, handle),
        };
    }

    private bool IsStruct(ClrModule module, MetadataReader reader, EntityHandle type) =>
        _lookup.Definition(module, reader, type) is (var defining, var token) && _lookup.Reader(defining) is { } definingReader
        && IsStruct(definingReader, (TypeDefinitionHandle)MetadataTokens.EntityHandle(token));

    // Every struct derives from System.ValueType, every enum from System.Enum, which itself is a class.
    private static bool IsStruct(MetadataReader reader, TypeDefinitionHandle type) =>
        IsBase(reader, type, "Enum") || (IsBase(reader, type, "ValueType") && !reader.StringComparer.Equals(reader.GetTypeDefinition(type).Name, "Enum"));

    // Whether a type derives from the one of a name in the namespace System.
    private static bool IsBase(MetadataReader reader, TypeDefinitionHandle type, string name)
    {
        EntityHandle above = reader.GetTypeDefinition(type).BaseType;
        (StringHandle space, StringHandle found) = above switch
        {
            { IsNil: true } => default,
            { Kind: HandleKind.TypeReference } => (reader.GetTypeReference((TypeReferenceHandle)above).Namespace, reader.GetTypeReference((TypeReferenceHandle)above).Name),
            { Kind: HandleKind.TypeDefinition } => (reader.GetTypeDefinition((TypeDefinitionHandle)above).Namespace, reader.GetTypeDefinition((TypeDefinitionHandle)above).Name),
            _ => default,
        };
        return !found.IsNil && reader.StringComparer.Equals(space, "System") && reader.StringComparer.Equals(found, name);
    }
}
