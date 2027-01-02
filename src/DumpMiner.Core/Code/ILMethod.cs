// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>A method's IL as operations, with what its metadata declares.</summary>
internal sealed class ILMethod
{
    private Dictionary<int, int>? _byOffset;
    private bool? _canReturn;

    /// <summary>The method, as a call names it.</summary>
    public required CodeMember Member { get; init; }

    public required ClrModule Module { get; init; }

    public required MetadataReader Reader { get; init; }

    public required MethodDefinitionHandle Handle { get; init; }

    public required IReadOnlyList<ILOperation> Operations { get; init; }

    /// <summary>The types of its local variables, by slot.</summary>
    public required ImmutableArray<DeclaredType> Locals { get; init; }

    public required ImmutableArray<ExceptionRegion> Regions { get; init; }

    public int Token => MetadataTokens.GetToken(Handle);

    /// <summary>Whether the runtime suspends the method: its IL returns the result of the task that its signature returns.</summary>
    public bool IsRuntimeAsync => (Reader.GetMethodDefinition(Handle).ImplAttributes & MethodImplAttributes.Async) != 0;

    /// <summary>Whether it has an operation to return with: a method that only throws has none.</summary>
    public bool CanReturn => _canReturn ??= Operations.Any(static o => o.Code == OpCodes.Ret);

    /// <summary>Whether code that calls by an object can have a name for the method: its own, or that of one which its class says it implements.</summary>
    public bool IsCalled(string name) => Member.Name == name
        || Reader.GetTypeDefinition(Reader.GetMethodDefinition(Handle).GetDeclaringType()).GetMethodImplementations().Select(Reader.GetMethodImplementation)
            .Any(m => m.MethodBody == Handle && Reader.StringComparer.Equals(DerivedClasses.NameOf(Reader, m.MethodDeclaration), name));

    /// <summary>How many arguments it has, <c>this</c> included.</summary>
    public int ArgumentCount => Member.Parameters.Length + (Member.IsStatic ? 0 : 1);

    /// <summary>How many arguments its code may get, with those that the compiler adds: where to put a struct that it returns, the types that it runs for, and what to go on from.</summary>
    public int NativeArgumentCount => ArgumentCount + (Member.ValueType is { Kind: ClrElementType.Struct } or { Parameter: not null } ? 1 : 0)
        + (Member.MayTakeTypes ? 1 : 0) + (IsRuntimeAsync ? 1 : 0);

    /// <summary>The name of an argument, counting <c>this</c>.</summary>
    public string ArgumentName(int index) => Parameter(index) is { } parameter ? parameter.Name : "this";

    /// <summary>The parameter an argument is for, counting <c>this</c>; null for <c>this</c>.</summary>
    public CodeParameter? Parameter(int index) =>
        (Member.IsStatic ? index : index - 1) is >= 0 and var parameter && parameter < Member.Parameters.Length ? Member.Parameters[parameter] : null;

    /// <summary>The position of the operation at an IL offset, or of the last one before it; -1 before the first.</summary>
    public int IndexOf(int offset)
    {
        _byOffset ??= Operations.Index().ToDictionary(static o => o.Item.Offset, static o => o.Index);
        if (_byOffset.TryGetValue(offset, out int exact))
        {
            return exact;
        }

        int before = -1;
        while (before + 1 < Operations.Count && Operations[before + 1].Offset <= offset)
        {
            before++;
        }

        return before;
    }
}
