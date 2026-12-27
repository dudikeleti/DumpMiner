// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text;

namespace DumpMiner.Analysis;

/// <summary>
/// Names the tokens and signatures of a module's metadata as IL assembly (ildasm) writes them; without metadata, every
/// name is the token itself.
/// </summary>
internal sealed class ILNames(MetadataReader? metadata, int methodToken) : ISignatureTypeProvider<string, object?>
{
    /// <summary>Most characters of a string literal kept in an operand.</summary>
    public const int MaxStringLength = 1000;

    public static string Token(int token) => $"0x{token:x8}";

    /// <summary>Names the type a type definition, reference or specification token names; the token when the metadata lacks it.</summary>
    public string Type(EntityHandle handle)
    {
        if (metadata is null || handle.IsNil)
        {
            return Token(MetadataTokens.GetToken(handle));
        }

        try
        {
            return handle.Kind switch
            {
                HandleKind.TypeDefinition => DefinitionName((TypeDefinitionHandle)handle),
                HandleKind.TypeReference => ReferenceName((TypeReferenceHandle)handle),
                HandleKind.TypeSpecification => metadata.GetTypeSpecification((TypeSpecificationHandle)handle).DecodeSignature(this, null),
                _ => Token(MetadataTokens.GetToken(handle)),
            };
        }
        catch (BadImageFormatException)
        {
            return Token(MetadataTokens.GetToken(handle));
        }
    }

    /// <summary>Names the operand of an instruction that takes a token, as IL assembly writes it.</summary>
    public string Operand(int token, System.Reflection.Emit.OperandType operandType)
    {
        if (metadata is null)
        {
            return Token(token);
        }

        try
        {
            if (operandType == System.Reflection.Emit.OperandType.InlineString)
            {
                return Quote(metadata.GetUserString(MetadataTokens.UserStringHandle(token & 0xFFFFFF)));
            }

            EntityHandle handle = MetadataTokens.EntityHandle(token);
            return handle.Kind switch
            {
                HandleKind.MethodDefinition or HandleKind.MemberReference or HandleKind.MethodSpecification when operandType == System.Reflection.Emit.OperandType.InlineTok =>
                    IsField(handle) ? $"field {Member(handle)}" : $"method {Member(handle)}",
                HandleKind.FieldDefinition when operandType == System.Reflection.Emit.OperandType.InlineTok => $"field {Member(handle)}",
                HandleKind.MethodDefinition or HandleKind.MemberReference or HandleKind.MethodSpecification or HandleKind.FieldDefinition => Member(handle),
                HandleKind.StandaloneSignature => CallSite(metadata.GetStandaloneSignature((StandaloneSignatureHandle)handle).DecodeMethodSignature(this, null)),
                _ => Type(handle),
            };
        }
        catch (BadImageFormatException)
        {
            return Token(token);
        }
    }

    /// <summary>
    /// The local variables a local signature declares, each with its part of the signature's bytes, and the signature's
    /// bytes in hexadecimal; empty, and null, when it cannot be read.
    /// </summary>
    public (IReadOnlyList<LocalVariable> Locals, string? Bytes) Locals(StandaloneSignatureHandle handle)
    {
        if (metadata is null)
        {
            return ([], null);
        }

        try
        {
            BlobHandle blob = metadata.GetStandaloneSignature(handle).Signature;
            byte[] bytes = metadata.GetBlobBytes(blob);
            return (DecodeLocals(metadata.GetBlobReader(blob), bytes) ?? [], Convert.ToHexStringLower(bytes));
        }
        catch (BadImageFormatException)
        {
            return ([], null);
        }
    }

    /// <summary>The local variables of a local signature's blob, each with its bytes; null when the blob is another signature.</summary>
    /// <exception cref="BadImageFormatException">The blob is no signature.</exception>
    public IReadOnlyList<LocalVariable>? DecodeLocals(BlobReader reader, byte[] bytes)
    {
        if (reader.ReadSignatureHeader().Kind != SignatureKind.LocalVariables)
        {
            return null;
        }

        var decoder = new SignatureDecoder<string, object?>(this, metadata!, null);
        int count = reader.ReadCompressedInteger();
        List<LocalVariable> locals = new(Math.Min(count, bytes.Length));
        for (int index = 0; index < count; index++)
        {
            int start = reader.Offset;
            string type = decoder.DecodeType(ref reader);
            bool pinned = type.EndsWith(" pinned", StringComparison.Ordinal);
            string unpinned = pinned ? type[..^" pinned".Length] : type;
            locals.Add(new LocalVariable(index, unpinned, pinned, unpinned.EndsWith('&'), Convert.ToHexStringLower(bytes.AsSpan(start, reader.Offset - start))));
        }

        return locals;
    }

    /// <summary>The name of argument <paramref name="index"/> of the method, counting <c>this</c>, as IL assembly writes it.</summary>
    public string Argument(int index)
    {
        if (metadata is not null && MetadataTokens.EntityHandle(methodToken) is { Kind: HandleKind.MethodDefinition } handle)
        {
            MethodDefinition method = metadata.GetMethodDefinition((MethodDefinitionHandle)handle);
            bool instance = (method.Attributes & System.Reflection.MethodAttributes.Static) == 0;
            if (instance && index == 0)
            {
                return "this";
            }

            int sequence = instance ? index : index + 1;
            foreach (ParameterHandle parameterHandle in method.GetParameters())
            {
                Parameter parameter = metadata.GetParameter(parameterHandle);
                if (parameter.SequenceNumber == sequence && !parameter.Name.IsNil)
                {
                    return metadata.GetString(parameter.Name);
                }
            }
        }

        return $"A_{index}";
    }

    /// <summary>A property as IL assembly writes it: <c>instance int32 Namespace.Type::Name()</c>.</summary>
    public string Property(PropertyDefinitionHandle handle, TypeDefinitionHandle declaringType)
    {
        PropertyDefinition property = metadata!.GetPropertyDefinition(handle);
        return Method(property.DecodeSignature(this, null), DefinitionName(declaringType), metadata.GetString(property.Name), typeArguments: null);
    }

    /// <summary>A call-site signature, as <c>calli</c> takes it: <c>instance int32(string)</c>.</summary>
    public string CallSite(StandaloneSignatureHandle handle) => CallSite(metadata!.GetStandaloneSignature(handle).DecodeMethodSignature(this, null));

    private bool IsField(EntityHandle handle) =>
        handle.Kind == HandleKind.MemberReference && metadata!.GetMemberReference((MemberReferenceHandle)handle).GetKind() == MemberReferenceKind.Field;

    private string Member(EntityHandle handle)
    {
        MetadataReader reader = metadata!;
        switch (handle.Kind)
        {
            case HandleKind.MethodDefinition:
                {
                    MethodDefinition method = reader.GetMethodDefinition((MethodDefinitionHandle)handle);
                    return Method(method.DecodeSignature(this, null), DefinitionName(method.GetDeclaringType()), reader.GetString(method.Name), typeArguments: null);
                }

            case HandleKind.FieldDefinition:
                {
                    FieldDefinition field = reader.GetFieldDefinition((FieldDefinitionHandle)handle);
                    return $"{field.DecodeSignature(this, null)} {DefinitionName(field.GetDeclaringType())}::{reader.GetString(field.Name)}";
                }

            case HandleKind.MemberReference:
                {
                    MemberReference member = reader.GetMemberReference((MemberReferenceHandle)handle);
                    string parent = Parent(member.Parent);
                    string name = reader.GetString(member.Name);
                    return member.GetKind() == MemberReferenceKind.Field
                        ? $"{member.DecodeFieldSignature(this, null)} {parent}::{name}"
                        : Method(member.DecodeMethodSignature(this, null), parent, name, typeArguments: null);
                }

            case HandleKind.MethodSpecification:
                {
                    MethodSpecification specification = reader.GetMethodSpecification((MethodSpecificationHandle)handle);
                    ImmutableArray<string> arguments = specification.DecodeSignature(this, null);
                    return specification.Method.Kind == HandleKind.MethodDefinition
                        ? WithTypeArguments(reader.GetMethodDefinition((MethodDefinitionHandle)specification.Method), arguments)
                        : WithTypeArguments(reader.GetMemberReference((MemberReferenceHandle)specification.Method), arguments);
                }

            default:
                return Token(MetadataTokens.GetToken(handle));
        }
    }

    private string WithTypeArguments(MethodDefinition method, ImmutableArray<string> arguments) =>
        Method(method.DecodeSignature(this, null), DefinitionName(method.GetDeclaringType()), metadata!.GetString(method.Name), arguments);

    private string WithTypeArguments(MemberReference member, ImmutableArray<string> arguments) =>
        Method(member.DecodeMethodSignature(this, null), Parent(member.Parent), metadata!.GetString(member.Name), arguments);

    private static string Method(MethodSignature<string> signature, string declaringType, string name, ImmutableArray<string>? typeArguments)
    {
        var text = new StringBuilder();
        if (signature.Header.IsInstance)
        {
            text.Append("instance ");
        }

        text.Append(signature.ReturnType).Append(' ').Append(declaringType).Append("::").Append(name);
        if (typeArguments is { } arguments)
        {
            text.Append('<').AppendJoin(", ", arguments).Append('>');
        }

        return text.Append('(').AppendJoin(", ", signature.ParameterTypes).Append(')').ToString();
    }

    private static string CallSite(MethodSignature<string> signature) =>
        $"{(signature.Header.IsInstance ? "instance " : string.Empty)}{signature.ReturnType}({string.Join(", ", signature.ParameterTypes)})";

    private string Parent(EntityHandle parent) => parent.Kind switch
    {
        HandleKind.TypeDefinition or HandleKind.TypeReference or HandleKind.TypeSpecification => Type(parent),
        HandleKind.MethodDefinition => DefinitionName(metadata!.GetMethodDefinition((MethodDefinitionHandle)parent).GetDeclaringType()),
        HandleKind.ModuleReference => $"[.module {metadata!.GetString(metadata.GetModuleReference((ModuleReferenceHandle)parent).Name)}]",
        _ => Token(MetadataTokens.GetToken(parent)),
    };

    private string DefinitionName(TypeDefinitionHandle handle)
    {
        TypeDefinition type = metadata!.GetTypeDefinition(handle);
        string name = metadata.GetString(type.Name);
        return type.GetDeclaringType() is { IsNil: false } outer
            ? $"{DefinitionName(outer)}/{name}"
            : type.Namespace.IsNil ? name : $"{metadata.GetString(type.Namespace)}.{name}";
    }

    private string ReferenceName(TypeReferenceHandle handle)
    {
        TypeReference type = metadata!.GetTypeReference(handle);
        string name = type.Namespace.IsNil ? metadata.GetString(type.Name) : $"{metadata.GetString(type.Namespace)}.{metadata.GetString(type.Name)}";
        return type.ResolutionScope.Kind switch
        {
            HandleKind.TypeReference => $"{ReferenceName((TypeReferenceHandle)type.ResolutionScope)}/{name}",
            HandleKind.AssemblyReference => $"[{metadata.GetString(metadata.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name)}]{name}",
            HandleKind.ModuleReference => $"[.module {metadata.GetString(metadata.GetModuleReference((ModuleReferenceHandle)type.ResolutionScope).Name)}]{name}",
            _ => name,
        };
    }

    /// <summary>The text as C# writes it in a string literal, on one line, cut to its first <paramref name="most"/> characters.</summary>
    internal static string Quote(string text, int most = MaxStringLength)
    {
        var quoted = new StringBuilder("\"");
        foreach (char c in text.Length > most ? text[..most] : text)
        {
            quoted.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                < ' ' or (>= '\u007f' and < ' ') or (>= '\ud800' and <= '\udfff') => $"\\u{(int)c:x4}",
                _ => c.ToString(),
            });
        }

        return quoted.Append(text.Length > most ? "\"..." : "\"").ToString();
    }

    /// <summary>
    /// The name as an expression in C# can hold it. Metadata holds any text as a name, with spaces too; what no name in
    /// C# has is written as the decompiler writes it, such as <c>unit_0020price</c> for <c>unit price</c>.
    /// </summary>
    /// <param name="name">The name of a member, a variable or a type, with its type arguments.</param>
    internal static string Identifier(string name)
    {
        if (name.All(IsOfName))
        {
            return name;
        }

        var written = new StringBuilder();
        int depth = 0;
        foreach (char c in name)
        {
            depth += c is '<' or '[' ? 1 : c is '>' or ']' ? -1 : 0;
            // Type arguments are apart, as in Dictionary<TKey, TValue>, and so are the dimensions of an array, as in int[,].
            _ = IsOfName(c) || (depth > 0 && (c == ',' || (c == ' ' && written[^1] == ','))) ? written.Append(c) : written.Append(CultureInfo.InvariantCulture, $"_{(int)c:X4}");
        }

        return written.ToString();

        // Besides the letters: the characters of a type's name, and those of the names that compilers make.
        static bool IsOfName(char c) => char.IsLetterOrDigit(c) || "_.<>[]`*&@$".Contains(c, StringComparison.Ordinal);
    }

    public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode switch
    {
        PrimitiveTypeCode.Void => "void",
        PrimitiveTypeCode.Boolean => "bool",
        PrimitiveTypeCode.Char => "char",
        PrimitiveTypeCode.SByte => "int8",
        PrimitiveTypeCode.Byte => "uint8",
        PrimitiveTypeCode.Int16 => "int16",
        PrimitiveTypeCode.UInt16 => "uint16",
        PrimitiveTypeCode.Int32 => "int32",
        PrimitiveTypeCode.UInt32 => "uint32",
        PrimitiveTypeCode.Int64 => "int64",
        PrimitiveTypeCode.UInt64 => "uint64",
        PrimitiveTypeCode.Single => "float32",
        PrimitiveTypeCode.Double => "float64",
        PrimitiveTypeCode.IntPtr => "native int",
        PrimitiveTypeCode.UIntPtr => "native uint",
        PrimitiveTypeCode.String => "string",
        PrimitiveTypeCode.Object => "object",
        PrimitiveTypeCode.TypedReference => "typedref",
        _ => typeCode.ToString(),
    };

    public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => Kind(rawTypeKind) + DefinitionName(handle);

    public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => Kind(rawTypeKind) + ReferenceName(handle);

    public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
        reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);

    public string GetSZArrayType(string elementType) => $"{elementType}[]";

    public string GetArrayType(string elementType, ArrayShape shape) => $"{elementType}[{new string(',', shape.Rank - 1)}]";

    public string GetByReferenceType(string elementType) => $"{elementType}&";

    public string GetPointerType(string elementType) => $"{elementType}*";

    public string GetPinnedType(string elementType) => $"{elementType} pinned";

    public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) => $"{genericType}<{string.Join(", ", typeArguments)}>";

    public string GetGenericTypeParameter(object? genericContext, int index) => $"!{index.ToString(CultureInfo.InvariantCulture)}";

    public string GetGenericMethodParameter(object? genericContext, int index) => $"!!{index.ToString(CultureInfo.InvariantCulture)}";

    public string GetFunctionPointerType(MethodSignature<string> signature) => $"method {signature.ReturnType} *({string.Join(", ", signature.ParameterTypes)})";

    public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) =>
        $"{unmodifiedType} {(isRequired ? "modreq" : "modopt")}({(modifier.StartsWith("class ", StringComparison.Ordinal) ? modifier["class ".Length..] : modifier)})";

    // ECMA-335 II.23.1.16: ELEMENT_TYPE_VALUETYPE and ELEMENT_TYPE_CLASS.
    private static string Kind(byte rawTypeKind) => rawTypeKind switch
    {
        0x11 => "valuetype ",
        0x12 => "class ",
        _ => string.Empty,
    };
}
