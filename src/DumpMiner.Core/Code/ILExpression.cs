// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection.Emit;
using DumpMiner.Analysis;

namespace DumpMiner.Code;

/// <summary>What an operation of a method's IL computes, from the variables, fields and calls it uses.</summary>
/// <param name="At">The position of the operation in the method; -1 for a value the method starts with.</param>
internal abstract record ILExpression(int At)
{
    /// <summary>The expression under conversions that keep a null null and a zero zero.</summary>
    public ILExpression Unconverted => this is ILConversion { Value: var value } ? value.Unconverted : this;

    /// <summary>Whether two expressions compute the same from the same places, wherever they are in the method.</summary>
    public static bool Same(ILExpression? left, ILExpression? right) => (left, right) switch
    {
        (null, null) => true,
        (ILArgument a, ILArgument b) => a.Index == b.Index,
        (ILLocal a, ILLocal b) => a.Index == b.Index,
        (ILAddress a, ILAddress b) => Same(a.Of, b.Of),
        (ILIndirect a, ILIndirect b) => Same(a.Address, b.Address),
        (ILField a, ILField b) => a.Field.Is(b.Field) && Same(a.Target, b.Target),
        (ILElement a, ILElement b) => Same(a.Array, b.Array) && Same(a.Indexes, b.Indexes),
        (ILLength a, ILLength b) => Same(a.Array, b.Array),
        (ILCall a, ILCall b) => a.Method.Is(b.Method) && Same(a.Arguments, b.Arguments),
        (ILCast a, ILCast b) => a.Type == b.Type && a.OrNull == b.OrNull && Same(a.Value, b.Value),
        (ILConversion a, ILConversion b) => Same(a.Value, b.Value),
        (ILArithmetic a, ILArithmetic b) => a.Operation == b.Operation && Same(a.Left, b.Left) && Same(a.Right, b.Right),
        (ILConstant a, ILConstant b) => Equals(a.Value, b.Value),
        (ILChoice a, ILChoice b) => Same(a.Values, b.Values),
        (ILFunction a, ILFunction b) => a.Method.Is(b.Method) && a.ByObject == b.ByObject,
        (ILWritten a, ILWritten b) => a.At == b.At && a.Argument == b.Argument,
        (ILOther a, ILOther b) => a.At == b.At,
        _ => false,
    };

    /// <summary>The expressions that this one is computed from.</summary>
    public IEnumerable<ILExpression> Parts => this switch
    {
        ILAddress address => [address.Of],
        ILIndirect indirect => [indirect.Address],
        ILField { Target: { } target } => [target],
        ILElement element => [element.Array, .. element.Indexes],
        ILLength length => [length.Array],
        ILCall call => call.Arguments,
        ILCast cast => [cast.Value],
        ILConversion conversion => [conversion.Value],
        ILArithmetic { Left: var left, Right: var right } => right is null ? [left] : [left, right],
        ILChoice choice => choice.Values,
        _ => [],
    };

    /// <summary>The arguments and local variables that the expression reads, or takes the address of.</summary>
    public IEnumerable<ILExpression> Variables => this is ILArgument or ILLocal ? [this] : Parts.SelectMany(static p => p.Variables);

    /// <summary>Whether it is computed from what the call at an operation returned.</summary>
    public bool NeedsCall(int at) => (this is ILCall && At == at) || Parts.Any(p => p.NeedsCall(at));

    private static bool Same(ImmutableArray<ILExpression> left, ImmutableArray<ILExpression> right) =>
        left.Length == right.Length && left.Zip(right).All(static p => Same(p.First, p.Second));
}

/// <summary>An argument, <c>this</c> being the first of an instance method.</summary>
internal sealed record ILArgument(int At, int Index) : ILExpression(At);

/// <summary>A local variable, by its slot.</summary>
internal sealed record ILLocal(int At, int Index) : ILExpression(At);

/// <summary>The address of a variable, a field or an element.</summary>
internal sealed record ILAddress(int At, ILExpression Of) : ILExpression(At);

/// <summary>What an address points to.</summary>
internal sealed record ILIndirect(int At, ILExpression Address) : ILExpression(At);

/// <summary>A field, of an object, of a struct by its address or its value, or static when <paramref name="Target"/> is null.</summary>
internal sealed record ILField(int At, ILExpression? Target, CodeMember Field) : ILExpression(At);

/// <summary>An element of an array.</summary>
internal sealed record ILElement(int At, ILExpression Array, ImmutableArray<ILExpression> Indexes) : ILExpression(At);

/// <summary>The length of an array.</summary>
internal sealed record ILLength(int At, ILExpression Array) : ILExpression(At);

/// <summary>What a method returns, or for a constructor, the object it makes. The object the method is called on is its first argument.</summary>
internal sealed record ILCall(int At, CodeMember Method, ImmutableArray<ILExpression> Arguments) : ILExpression(At)
{
    /// <summary>Whether it makes an object, which the arguments then lack.</summary>
    public bool Creates { get; init; }

    /// <summary>Whether the object decides which override runs.</summary>
    public bool ByObject { get; init; }

    /// <summary>Whether what it runs depends on the object: an override of a virtual method, or the method of a delegate.</summary>
    public bool IsOpen => ByObject && (Method.IsVirtual || Method.CallsDelegate);

    /// <summary>
    /// The call as what makes an object or a struct; null when it makes none. A struct's constructor can be called on the variable
    /// that it fills.
    /// </summary>
    public ILCall? Making => Creates ? this : Method.IsConstructor && Arguments is [ILAddress, ..] ? this with { Creates = true, Arguments = Arguments.RemoveAt(0) } : null;

    /// <summary>What the call passes as an argument of the method, counting <c>this</c>; null for the object a constructor makes.</summary>
    public ILExpression? Argument(int index) => (Creates ? index - 1 : index) is >= 0 and var at && at < Arguments.Length ? Arguments[at] : null;
}

/// <summary>What a call leaves in a variable passed by reference.</summary>
/// <param name="At">The position of the call.</param>
/// <param name="Call">The call.</param>
/// <param name="Argument">Which of its arguments the variable is.</param>
internal sealed record ILWritten(int At, ILCall Call, int Argument) : ILExpression(At);

/// <summary>An object as another type: null when it is not one and <paramref name="OrNull"/>, as C#'s <c>as</c>.</summary>
internal sealed record ILCast(int At, ILExpression Value, DeclaredType Type, bool OrNull) : ILExpression(At)
{
    /// <summary>Whether the type is a class that is no instantiation, so that its name tells whether an object is one.</summary>
    public bool ToPlainClass { get; init; }

    /// <summary>Whether the type is an interface that is no instantiation.</summary>
    public bool ToPlainInterface { get; init; }
}

/// <summary>A value as another representation of it: boxed, unboxed, wider or narrower.</summary>
internal sealed record ILConversion(int At, ILExpression Value) : ILExpression(At)
{
    /// <summary>Whether it makes an object of a struct's value.</summary>
    public bool Boxes { get; init; }

    /// <summary>Whether it reads a struct out of such an object.</summary>
    public bool Unboxes { get; init; }
}

/// <summary>The result of an arithmetic operation or a comparison; <paramref name="Right"/> is null for one that takes a single value.</summary>
internal sealed record ILArithmetic(int At, OpCode Operation, ILExpression Left, ILExpression? Right) : ILExpression(At);

/// <summary>A constant: null, a number or a string.</summary>
internal sealed record ILConstant(int At, object? Value) : ILExpression(At);

/// <summary>One of several values, by the way the method took to an operation.</summary>
/// <param name="At">The operation.</param>
/// <param name="Values">The values.</param>
/// <param name="From">For each of them, the operation that control came from; -1 when it can have come from several.</param>
internal sealed record ILChoice(int At, ImmutableArray<ILExpression> Values, ImmutableArray<int> From) : ILExpression(At);

/// <summary>The address of a method's code, as a delegate is made of.</summary>
/// <param name="At">The operation.</param>
/// <param name="Method">The method that the code names.</param>
/// <param name="ByObject">Whether it is the method that the object runs, which can be an override of the one named.</param>
internal sealed record ILFunction(int At, CodeMember Method, bool ByObject) : ILExpression(At);

/// <summary>Anything else: a new array, a caught exception, a token.</summary>
internal sealed record ILOther(int At) : ILExpression(At);
