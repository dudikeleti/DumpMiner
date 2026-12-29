// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Reads the arguments and local variables of a thread's frames, with their values where the frame stands, as the
/// runtime's data access library reads them for debuggers; names the locals from the module's PDB and the declared
/// types from its metadata.
/// </summary>
internal sealed class FrameVariables(DumpSession session, ClrRuntime runtime, SourceLines sources, CancellationToken cancellationToken) : IDisposable
{
    private const uint RowMask = 0x00FFFFFF;

    private readonly ObjectReader _objects = new(runtime.Heap, new FieldSignatures(session), cancellationToken);
    private readonly Dictionary<ulong, MetadataReaderProvider?> _metadata = [];
    private readonly Dictionary<ulong, Dictionary<int, ulong>> _loaded = [];
    private readonly Dictionary<string, ClrType?> _byName = new(StringComparer.Ordinal);

    /// <summary>
    /// Why no frame of the thread has its arguments and locals read; null when they are read. Sets <paramref name="walk"/>
    /// to the library's frames of the thread, up to <paramref name="outermost"/> when given.
    /// </summary>
    public static string? WhyNotRead(DumpSession session, ClrThread thread, ClrStackFrame? outermost, out IReadOnlyList<DacFrame>? walk)
    {
        walk = null;
        if (session.Dac is not { } dac)
        {
            return $"DumpMiner reads arguments and local variables through the runtime's data access library, which it does not use for this dump. {session.DacFailure}";
        }

        if (session.Target.DataReader.Architecture != System.Runtime.InteropServices.Architecture.X64)
        {
            return "DumpMiner reads arguments and local variables from dumps of x64 processes only.";
        }

        walk = dac.Frames(thread.OSThreadId, outermost is null ? null : (outermost.StackPointer, outermost.InstructionPointer));
        return walk is null ? "The runtime's data access library could not walk this thread's stack, so no arguments or local variables were read." : null;
    }

    /// <summary>The arguments and locals of a frame that runs <paramref name="method"/>, as <paramref name="walked"/> holds them.</summary>
    /// <param name="method">
    /// The method the frame runs; null for a dynamic method, which ClrMD does not name and no metadata declares: its
    /// variables have the library's names and no declared types.
    /// </param>
    /// <param name="ilOffset">The IL offset the frame stands at, which chooses the PDB's names of locals; null when not known.</param>
    /// <param name="walked">The library's frames of methods at the same stack pointer and instruction.</param>
    public (IReadOnlyList<FrameVariable>? Arguments, IReadOnlyList<FrameVariable>? Locals, FrameVariablesNote? Note) Read(
        ClrMethod? method, int? ilOffset, IReadOnlyList<DacFrame> walked)
    {
        if (walked is [])
        {
            return (null, null, FrameVariablesNote.NotWalked);
        }

        if (walked[0] is { Failed: true })
        {
            return (null, null, FrameVariablesNote.VariablesNotRead);
        }

        if (walked[0] is not { Arguments: { } arguments } found)
        {
            return (null, null, FrameVariablesNote.SignatureNotRead);
        }

        MetadataReader? metadata = method is null ? null : MetadataOf(method.Type.Module);
        // A header without a local signature gives its token's table and row 0; no header in the dump gives no IL info.
        uint? localSignature = method?.GetILInfo() is { } il ? il.LocalVarSignatureToken & RowMask : null;
        // A method without metadata, such as an IL stub, has no attributes to say whether it is static; the library names its this.
        bool isStatic = method is not null && (method.MetadataToken & RowMask) != 0 ? (method.Attributes & MethodAttributes.Static) != 0 : arguments is not [{ Name: "this" }, ..];
        bool ofStruct = method?.Type is { IsValueType: true };
        ImmutableArray<DeclaredType> parameters = [];
        ImmutableArray<DeclaredType> locals = [];
        if (metadata is not null && MetadataTokens.EntityHandle(method!.MetadataToken) is { Kind: HandleKind.MethodDefinition } handle)
        {
            try
            {
                MethodDefinition definition = metadata.GetMethodDefinition((MethodDefinitionHandle)handle);
                var types = new DeclaredTypes(metadata, definition, method.Type.Module);
                parameters = definition.DecodeSignature(types, null).ParameterTypes;
                if (localSignature is { } row and not 0)
                {
                    locals = metadata.GetStandaloneSignature(MetadataTokens.StandaloneSignatureHandle((int)row)).DecodeLocalSignature(types, null);
                }
            }
            catch (BadImageFormatException)
            {
                // The variables keep their values; only their declared types are not known.
            }
        }

        List<FrameVariable> args = new(arguments.Count);
        for (int i = 0; i < arguments.Count; i++)
        {
            int parameter = isStatic ? i : i - 1;
            DeclaredType? declared = parameter < 0 ? null : parameter < parameters.Length ? parameters[parameter] : null;
            string? type = parameter < 0 ? method?.Type.DisplayName : declared?.Name;
            string? name = arguments[i].Name is { Length: > 0 } known ? known : null;
            args.Add(Variable(i, name, type, declared, arguments[i], thisOfStruct: parameter < 0 && ofStruct ? method!.Type : null));
        }

        // The library numbers the wrapper's locals, and the method's IL would name and type them as its own.
        if (method is not null && session.AsyncMethods?.IsWrapper(method.MethodDesc) == true)
        {
            return (args, null, FrameVariablesNote.AsyncWrapper);
        }

        if (found.Locals is not { } slots)
        {
            // The library reads the locals from the method's IL header, as debuggers do: a header without a local
            // signature means the method has none.
            return localSignature == 0 ? (args, [], null) : (args, null, FrameVariablesNote.LocalsNotRead);
        }

        IReadOnlyDictionary<int, string>? names = method is null ? null : sources.LocalNames(method, ilOffset);
        List<FrameVariable> read = new(slots.Count);
        for (int i = 0; i < slots.Count; i++)
        {
            DeclaredType? declared = i < locals.Length ? locals[i] : null;
            read.Add(Variable(i, names?.GetValueOrDefault(i), declared?.Name, declared, slots[i], thisOfStruct: null));
        }

        return (args, read, null);
    }

    public void Dispose()
    {
        foreach (MetadataReaderProvider? provider in _metadata.Values)
        {
            provider?.Dispose();
        }
    }

    private FrameVariable Variable(int index, string? name, string? typeName, DeclaredType? declared, DacVariable variable, ClrType? thisOfStruct)
    {
        ObjectValueKind kind = thisOfStruct is not null ? ObjectValueKind.Struct : KindOf(variable.Flags, declared);
        var empty = new FrameVariable
        {
            Index = index,
            Name = name,
            Type = typeName,
            Kind = kind,
            Available = false,
            Home = variable.Home is { } home ? Hex.Address(home) : null,
            InRegister = variable.InRegister,
            Value = null,
            EnumMember = null,
            Address = null,
            ObjectType = null,
            Fields = null,
        };
        // Of optimized code, the library can name a place for a struct where the process has no memory.
        if (variable.Bytes is not { } bytes || (kind == ObjectValueKind.Struct && variable.Home is { } place && !runtime.DataTarget.DataReader.Read(place, out byte _)))
        {
            return empty with { Home = null, InRegister = false };
        }

        FrameVariable available = empty with { Available = true };
        if (thisOfStruct is not null)
        {
            // The this of a struct's method refers to where the struct lives.
            ulong at = Bits(bytes);
            return available with { Value = Hex.Address(at), Fields = at == 0 ? null : _objects.Fields(thisOfStruct, at, interior: true) };
        }

        switch (kind)
        {
            case ObjectValueKind.Reference:
                ulong reference = Bits(bytes);
                return reference == 0
                    ? available
                    : available with { Address = Hex.Address(reference), ObjectType = ObjectReader.At(runtime.Heap, reference)?.Type.DisplayName };
            case ObjectValueKind.Struct:
                // The library reads the first bytes of a struct only; the whole struct lives at its home on the stack.
                return variable.Home is { } start && TypeOf(declared) is { } structType
                    ? available with { Fields = _objects.Fields(structType, start, interior: true) }
                    : available;
            default:
                if ((variable.Flags & DacValueFlags.Pointer) != 0)
                {
                    return available with { Value = Hex.Address(Bits(bytes)) };
                }

                // A value of a type parameter, or of an enum the runtime has not loaded, reads as its bits.
                (string? value, string? member) = declared is { } type ? _objects.Value(type.Kind, TypeOf(type), bytes) : (null, null);
                return available with { Value = value ?? Hex.Address(Bits(bytes)), EnumMember = member };
        }
    }

    // What the library says the value is; when it could not load the declared type, what the signature says.
    private static ObjectValueKind KindOf(DacValueFlags flags, DeclaredType? declared)
    {
        if ((flags & (DacValueFlags.Reference | DacValueFlags.String | DacValueFlags.Array)) != 0)
        {
            return ObjectValueKind.Reference;
        }

        if ((flags & DacValueFlags.Pointer) != 0 || (flags & (DacValueFlags.Primitive | DacValueFlags.Enum)) != 0)
        {
            return ObjectValueKind.Value;
        }

        if ((flags & DacValueFlags.ValueType) != 0)
        {
            return ObjectValueKind.Struct;
        }

        return declared?.Kind switch
        {
            ClrElementType.Class or ClrElementType.String or ClrElementType.Object or ClrElementType.Array or ClrElementType.SZArray => ObjectValueKind.Reference,
            ClrElementType.Struct => ObjectValueKind.Struct,
            _ => ObjectValueKind.Value,
        };
    }

    private static ulong Bits(ReadOnlySpan<byte> bytes)
    {
        Span<byte> padded = stackalloc byte[sizeof(ulong)];
        padded.Clear();
        bytes[..Math.Min(bytes.Length, sizeof(ulong))].CopyTo(padded);
        return BinaryPrimitives.ReadUInt64LittleEndian(padded);
    }

    // The runtime's type of a struct or enum the signature names by a token of the method's module; null for other
    // types, and for one the runtime has not loaded.
    private ClrType? TypeOf(DeclaredType? declared)
    {
        if (declared is not { Kind: ClrElementType.Struct, Token: not 0 } type)
        {
            return null;
        }

        if (!_loaded.TryGetValue(type.Module.Address, out Dictionary<int, ulong>? tokens))
        {
            tokens = [];
            foreach ((ulong methodTable, int token) in type.Module.EnumerateTypeDefToMethodTableMap().Concat(type.Module.EnumerateTypeRefToMethodTableMap()))
            {
                tokens.TryAdd(token, methodTable);
            }

            _loaded.Add(type.Module.Address, tokens);
        }

        if (tokens.TryGetValue(type.Token, out ulong found) && runtime.GetTypeByMethodTable(found) is { } loaded)
        {
            return loaded;
        }

        // A type another module defines is in this module's map once this module's code has used it.
        if (!_byName.TryGetValue(type.Name, out ClrType? named))
        {
            named = runtime.EnumerateModules().Select(m => m.GetTypeByName(type.Name)).FirstOrDefault(t => t is not null);
            _byName.Add(type.Name, named);
        }

        return named;
    }

    private MetadataReader? MetadataOf(ClrModule module)
    {
        if (!_metadata.TryGetValue(module.Address, out MetadataReaderProvider? provider))
        {
            provider = module.IsDynamic ? null : new ModuleSources(session, module).Metadata()?.Provider;
            _metadata.Add(module.Address, provider);
        }

        try
        {
            return provider?.GetMetadataReader();
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }
}

/// <summary>A type a signature declares, named as the runtime names types.</summary>
/// <param name="Name">The type's name: <c>System.Int32</c>, <c>Shop.Order+Line[]</c>, <c>System.Collections.Generic.List&lt;System.String&gt;</c>, <c>T</c>.</param>
/// <param name="Kind">What it holds; <see cref="ClrElementType.Struct"/> or <see cref="ClrElementType.Class"/> for a generic instantiation.</param>
/// <param name="Module">The module whose metadata declares it.</param>
/// <param name="Token">The TypeDef or TypeRef token that names a struct, an enum or a class, of a generic class its definition; 0 for any other type.</param>
internal sealed record DeclaredType(string Name, ClrElementType Kind, ClrModule Module, int Token)
{
    /// <summary>Whether it is an instantiation of a generic type over reference types alone, which all have the layout of the definition.</summary>
    public bool OverReferences { get; init; }

    /// <summary>Whether it is an instantiation over reference types and type parameters alone.</summary>
    public bool OverParameters { get; init; }

    /// <summary>The type of its elements; null for one that is not an array.</summary>
    public DeclaredType? Element { get; init; }

    /// <summary>The types that a generic type is made with; empty for any other type.</summary>
    public ImmutableArray<DeclaredType> Arguments { get; init; } = [];

    /// <summary>Which type parameter of the type or the method it is, from 0; null for any other type.</summary>
    public int? Parameter { get; init; }

    /// <summary>Whether it is a type parameter, or is made from one, so that its name says less than the type of a value does.</summary>
    public bool NamesParameter { get; init; }

    /// <summary>Whether a value of the type is a reference to an object.</summary>
    public bool IsReference => Kind is ClrElementType.Class or ClrElementType.Object or ClrElementType.String or ClrElementType.SZArray or ClrElementType.Array;

    /// <summary>Whether it is a number, a character or a <c>bool</c>.</summary>
    public bool IsNumber => Kind is >= ClrElementType.Boolean and <= ClrElementType.Double;
}

/// <summary>Decodes signatures into the types they declare.</summary>
/// <param name="metadata">The metadata of the module.</param>
/// <param name="ofType">The type parameters of the type the signature is used in.</param>
/// <param name="ofMethod">The type parameters of the method the signature is used in.</param>
/// <param name="module">The module.</param>
internal sealed class DeclaredTypes(MetadataReader metadata, GenericParameterHandleCollection ofType, GenericParameterHandleCollection ofMethod, ClrModule module) : ISignatureTypeProvider<DeclaredType, object?>
{
    public DeclaredTypes(MetadataReader metadata, MethodDefinition method, ClrModule module)
        : this(metadata, metadata.GetTypeDefinition(method.GetDeclaringType()).GetGenericParameters(), method.GetGenericParameters(), module)
    {
    }

    public DeclaredType GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode switch
    {
        PrimitiveTypeCode.Boolean => Primitive("System.Boolean", ClrElementType.Boolean),
        PrimitiveTypeCode.Char => Primitive("System.Char", ClrElementType.Char),
        PrimitiveTypeCode.SByte => Primitive("System.SByte", ClrElementType.Int8),
        PrimitiveTypeCode.Byte => Primitive("System.Byte", ClrElementType.UInt8),
        PrimitiveTypeCode.Int16 => Primitive("System.Int16", ClrElementType.Int16),
        PrimitiveTypeCode.UInt16 => Primitive("System.UInt16", ClrElementType.UInt16),
        PrimitiveTypeCode.Int32 => Primitive("System.Int32", ClrElementType.Int32),
        PrimitiveTypeCode.UInt32 => Primitive("System.UInt32", ClrElementType.UInt32),
        PrimitiveTypeCode.Int64 => Primitive("System.Int64", ClrElementType.Int64),
        PrimitiveTypeCode.UInt64 => Primitive("System.UInt64", ClrElementType.UInt64),
        PrimitiveTypeCode.Single => Primitive("System.Single", ClrElementType.Float),
        PrimitiveTypeCode.Double => Primitive("System.Double", ClrElementType.Double),
        PrimitiveTypeCode.IntPtr => Primitive("System.IntPtr", ClrElementType.NativeInt),
        PrimitiveTypeCode.UIntPtr => Primitive("System.UIntPtr", ClrElementType.NativeUInt),
        PrimitiveTypeCode.String => Primitive("System.String", ClrElementType.String),
        PrimitiveTypeCode.Object => Primitive("System.Object", ClrElementType.Object),
        PrimitiveTypeCode.TypedReference => Primitive("System.TypedReference", ClrElementType.Struct),
        _ => Primitive("System.Void", ClrElementType.Void),
    };

    public DeclaredType GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
    {
        TypeDefinition type = reader.GetTypeDefinition(handle);
        string name = type.GetDeclaringType() is { IsNil: false } outer
            ? $"{GetTypeFromDefinition(reader, outer, 0).Name}+{reader.GetString(type.Name)}"
            : Qualified(reader.GetString(type.Namespace), reader.GetString(type.Name));
        return Named(name, rawTypeKind, MetadataTokens.GetToken(handle));
    }

    public DeclaredType GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
    {
        TypeReference type = reader.GetTypeReference(handle);
        string name = type.ResolutionScope.Kind == HandleKind.TypeReference
            ? $"{GetTypeFromReference(reader, (TypeReferenceHandle)type.ResolutionScope, 0).Name}+{reader.GetString(type.Name)}"
            : Qualified(reader.GetString(type.Namespace), reader.GetString(type.Name));
        return Named(name, rawTypeKind, MetadataTokens.GetToken(handle));
    }

    public DeclaredType GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
        reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);

    public DeclaredType GetSZArrayType(DeclaredType elementType) => new($"{elementType.Name}[]", ClrElementType.SZArray, module, 0) { Element = elementType, NamesParameter = elementType.NamesParameter };

    public DeclaredType GetArrayType(DeclaredType elementType, ArrayShape shape) => new($"{elementType.Name}[{new string(',', shape.Rank - 1)}]", ClrElementType.Array, module, 0) { Element = elementType, NamesParameter = elementType.NamesParameter };

    public DeclaredType GetByReferenceType(DeclaredType elementType) => new($"{elementType.Name}&", ClrElementType.ByRef, module, 0) { NamesParameter = elementType.NamesParameter };

    public DeclaredType GetPointerType(DeclaredType elementType) => new($"{elementType.Name}*", ClrElementType.Pointer, module, 0) { NamesParameter = elementType.NamesParameter };

    public DeclaredType GetPinnedType(DeclaredType elementType) => elementType;

    public DeclaredType GetModifiedType(DeclaredType modifier, DeclaredType unmodifiedType, bool isRequired) => unmodifiedType;

    public DeclaredType GetFunctionPointerType(MethodSignature<DeclaredType> signature) => new("function pointer", ClrElementType.FunctionPointer, module, 0);

    // The runtime names an instantiation by its generic type with each arity replaced by its arguments in angle
    // brackets: a type nested in a generic one takes the outer type's arguments first. The fields of a struct depend
    // on the arguments, so no token names it.
    public DeclaredType GetGenericInstantiation(DeclaredType genericType, ImmutableArray<DeclaredType> typeArguments)
    {
        string[] parts = genericType.Name.Split('+');
        int next = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            int tick = parts[i].LastIndexOf('`');
            if (tick > 0 && int.TryParse(parts[i].AsSpan(tick + 1), out int arity))
            {
                int count = i == parts.Length - 1 ? typeArguments.Length - next : Math.Min(arity, typeArguments.Length - next);
                parts[i] = $"{parts[i][..tick]}<{string.Join(", ", typeArguments.Skip(next).Take(count).Select(t => t.Name))}>";
                next += count;
            }
        }

        return new(string.Join('+', parts), genericType.Kind, module, genericType.Kind == ClrElementType.Class ? genericType.Token : 0)
        {
            Arguments = typeArguments,
            OverReferences = typeArguments.All(static a => a.IsReference),
            OverParameters = typeArguments.All(static a => a.IsReference || a.Kind is ClrElementType.Var or ClrElementType.MVar),
            NamesParameter = typeArguments.Any(static a => a.NamesParameter),
        };
    }

    public DeclaredType GetGenericTypeParameter(object? genericContext, int index) =>
        Parameter(ofType, index, ClrElementType.Var);

    public DeclaredType GetGenericMethodParameter(object? genericContext, int index) =>
        Parameter(ofMethod, index, ClrElementType.MVar);

    private DeclaredType Parameter(GenericParameterHandleCollection parameters, int index, ClrElementType kind) =>
        new(index < parameters.Count ? metadata.GetString(metadata.GetGenericParameter(parameters[index]).Name) : $"!{index}", kind, module, 0) { Parameter = index, NamesParameter = true };

    private DeclaredType Primitive(string name, ClrElementType kind) => new(name, kind, module, 0);

    // ECMA-335 II.23.1.16: ELEMENT_TYPE_VALUETYPE.
    private DeclaredType Named(string name, byte rawTypeKind, int token) =>
        new(name, rawTypeKind == 0x11 ? ClrElementType.Struct : ClrElementType.Class, module, token);

    private static string Qualified(string ns, string name) => ns.Length == 0 ? name : $"{ns}.{name}";
}
