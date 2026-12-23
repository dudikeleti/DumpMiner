// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>Whether two readings of the same statement can both be right.</summary>
internal enum Agreement
{
    /// <summary>They cannot.</summary>
    Contradicts,

    /// <summary>One of them does not say enough.</summary>
    Unknown,

    /// <summary>Both name a place as far into an object, which one of them does not name.</summary>
    Fits,

    /// <summary>Both name the same place.</summary>
    Agrees,
}

/// <summary>
/// Compares an expression of a method's IL with a value that its native code used: whether the code got the value from the
/// place the expression reads.
/// </summary>
internal sealed class OriginMatcher(ClrRuntime runtime, ExpressionReader expressions)
{
    private const int MaxDepth = 16;

    // An object starts with its method table; an array's length comes next, then its elements.
    private const int ObjectHeader = 8;
    private const int LengthOffset = 8;
    private const int ElementsOffset = 16;

    /// <summary>Compares an expression with a value.</summary>
    public Agreement Match(CodePlace place, NativeValue value) => Match(place, value, 0);

    private Agreement Match(CodePlace place, NativeValue value, int depth)
    {
        if (depth > MaxDepth || value.Kind == NativeValueKind.Unknown)
        {
            return Agreement.Unknown;
        }

        if (value.Kind == NativeValueKind.Choice)
        {
            return Best(value.Choices.Select(c => Match(place, c, depth + 1)));
        }

        switch (place.Expression)
        {
            case ILConversion { Boxes: false, Value: var converted }:
                return Match(place.With(converted), value, depth + 1);
            case ILArgument or ILLocal:
                return Variable(place, value, depth);
            case ILChoice { Values: var values }:
                return Best(values.Select(v => Match(place.With(v), value, depth + 1)));
            case ILConstant { Value: null }:
                return value is { Kind: NativeValueKind.Constant, Now: 0 } ? Agreement.Agrees : Agreement.Contradicts;
            case ILCast { Value: var inner, OrNull: var orNull }:
                return (value.Kind == NativeValueKind.Returned && IsCastHelper(value.Target)) || (orNull && value is { Kind: NativeValueKind.Constant, Now: 0 })
                    ? Agreement.Agrees
                    : Match(place.With(inner), value, depth + 1);
            case ILCall { Creates: true, Method: var constructor }:
                return Created(constructor, value);
            case ILCall { Arguments: [var given] } conversion when ExpressionReader.IsConversion(conversion.Method):
                return Match(place.With(given), value, depth + 1);
            case ILCall call:
                return Call(place, call, value, depth);
            case ILWritten { Call: var writer, Argument: var argument }:
                return value.Kind == NativeValueKind.Exposed
                    ? IsMethod(value.Target, writer.Method) ? Agreement.Agrees : Agreement.Unknown
                    : expressions.Enter(place.Scope, writer) is { } writing ? Best(writing.Flow.StoredThrough(writer.Creates ? argument + 1 : argument).Select(s => Match(new CodePlace(writing, s), value, depth + 1)))
                    : Agreement.Unknown;
            case ILIndirect { Address: var address }:
                return value.Kind == NativeValueKind.Loaded ? Loaded(place.With(address), 0, value, depth) : Agreement.Unknown;
            case ILField { Target: null, Field: var field }:
                return Static(field, value);
            case ILField field:
                return Field(place, field, value, depth);
            case ILElement element:
                return Element(place, element, value, depth);
            case ILLength { Array: var measured }:
                return value.Kind == NativeValueKind.Loaded ? Loaded(place.With(measured), LengthOffset, value, depth) : Agreement.Unknown;
            default:
                return Agreement.Unknown;
        }
    }

    private Agreement Variable(CodePlace place, NativeValue value, int depth) =>
        Best(ExpressionReader.Sources(place).Select(source => source is { } written ? Match(written, value, depth + 1)
            : place.Expression is not ILArgument argument ? (value is { Kind: NativeValueKind.Constant, Now: 0 } ? Agreement.Agrees : Agreement.Contradicts)
            : place.Scope.Passed(argument.Index) is { } passed ? Match(passed, value, depth + 1)
            : Argument(place.Scope, argument.Index, value)));

    private Agreement Argument(CodeScope scope, int index, NativeValue value)
    {
        if (value.Kind != NativeValueKind.Passed)
        {
            return value.Kind is NativeValueKind.Loaded or NativeValueKind.Returned ? Agreement.Contradicts : Agreement.Unknown;
        }

        if (Register(scope, index) is not { } register || value.Register is not { } came)
        {
            return Agreement.Unknown;
        }

        if (came == register && value.Now is { } now && scope.Flow.Method.Parameter(index)?.Type.Kind is null or ClrElementType.Class or ClrElementType.Object or ClrElementType.String
            or ClrElementType.SZArray && !scope.Flow.Method.Member.OfStruct)
        {
            expressions.Learn(scope.Frame, index, now);
        }

        return came == register ? Agreement.Agrees : Agreement.Contradicts;
    }

    /// <summary>
    /// The register an argument of a method comes in, counting <c>this</c>: null when a struct, a fraction or an argument of
    /// the runtime's own may shift it.
    /// </summary>
    public static int? Register(CodeScope scope, int index)
    {
        ILMethod method = scope.Flow.Method;
        bool shifted = scope.Frame.Native is null || method.Member.ValueType.Kind is ClrElementType.Struct or ClrElementType.GenericInstantiation or ClrElementType.Var or ClrElementType.MVar
            || method.Reader.GetMethodDefinition(method.Handle).GetGenericParameters().Count > 0 || (method.Member.IsStatic && method.Member.Type.Contains('<', StringComparison.Ordinal));
        for (int i = 0; i <= index && !shifted; i++)
        {
            shifted = method.Parameter(i)?.Type.Kind is ClrElementType.Struct or ClrElementType.Float or ClrElementType.Double or ClrElementType.GenericInstantiation
                or ClrElementType.Var or ClrElementType.MVar;
        }

        return shifted ? null : scope.Frame.Native!.Argument(index);
    }

    private Agreement Call(CodePlace place, ILCall call, NativeValue value, int depth)
    {
        if (value.Kind == NativeValueKind.Returned && value.Target is not null && IsMethod(value.Target, call.Method))
        {
            return Agreement.Agrees;
        }

        // The compiler puts a short method's code into its caller, and knows some without their IL.
        bool inlined = place.Scope.Frame.IsOptimized;
        if (value.Kind == NativeValueKind.Returned && value.Target?.Method is null && value.Target?.Helper is null)
        {
            return Agreement.Unknown;
        }

        return !inlined ? Agreement.Contradicts
            : expressions.Enter(place.Scope, call) is { } callee ? Best(ExpressionReader.Returned(callee).Select(r => Match(r, value, depth + 1)))
            : Agreement.Unknown;
    }

    // A new object: the helper that makes it returns it, and it is of the constructor's type.
    private Agreement Created(CodeMember constructor, NativeValue value)
    {
        if (value.Kind != NativeValueKind.Returned)
        {
            return Agreement.Contradicts;
        }

        return value.Now is not { } now || expressions.TypeAt(now) is not { } type || constructor.Definition is not ({ } module, { } reader, { Kind: HandleKind.MethodDefinition } handle) ? Agreement.Unknown
            : type.Module.Address == module.Address && type.MetadataToken == MetadataTokens.GetToken(reader.GetMethodDefinition((MethodDefinitionHandle)handle).GetDeclaringType()) ? Agreement.Agrees
            : Agreement.Contradicts;
    }

    private Agreement Static(CodeMember field, NativeValue value)
    {
        if (value.Kind == NativeValueKind.Constant)
        {
            // The compiler writes the value of an initialized readonly field into the code.
            return Agreement.Unknown;
        }

        if (value.Kind != NativeValueKind.Loaded)
        {
            return Agreement.Contradicts;
        }

        return Address(value) is { } from && expressions.AddressOf(field) is { } address ? from == address ? Agreement.Agrees : Agreement.Contradicts : Agreement.Unknown;
    }

    private Agreement Field(CodePlace place, ILField field, NativeValue value, int depth)
    {
        if (value.Kind is NativeValueKind.Exposed or NativeValueKind.Constant)
        {
            return Agreement.Unknown;
        }

        // The field of a struct is inside whatever holds the struct.
        long offset = 0;
        ILField at = field;
        while (at.Field.OfStruct)
        {
            if (expressions.OffsetOf(place, at) is not { } inside)
            {
                return Agreement.Unknown;
            }

            offset += inside;
            if (at.Target is ILArgument { Index: 0 } self && !place.Scope.Flow.Method.Member.IsStatic && place.Scope.Caller is null)
            {
                // The method of a struct has the struct's address.
                return value.Kind == NativeValueKind.Loaded ? Loaded(place.With(self), offset, value, depth) : Agreement.Contradicts;
            }

            if (at.Target is not ILField { Target: not null } outer)
            {
                // A struct in a variable, in an array or behind a pointer: the compiler may keep its fields in registers.
                return Agreement.Unknown;
            }

            at = outer;
        }

        return value.Kind != NativeValueKind.Loaded ? Agreement.Contradicts
            : expressions.OffsetOf(place, at) is { } start ? Loaded(place.With(at.Target!), offset + start + ObjectHeader, value, depth)
            : Agreement.Unknown;
    }

    private Agreement Element(CodePlace place, ILElement element, NativeValue value, int depth)
    {
        if (value.Kind is not NativeValueKind.Loaded)
        {
            return value.Kind is NativeValueKind.Passed or NativeValueKind.Returned ? Agreement.Contradicts : Agreement.Unknown;
        }

        if (value.Index is null && value.Displacement < ElementsOffset)
        {
            // A field of an object; but a loop may move a pointer from element to element.
            return value is { Displacement: > 0, Base.Kind: NativeValueKind.Loaded or NativeValueKind.Passed or NativeValueKind.Returned } ? Agreement.Contradicts : Agreement.Unknown;
        }

        return value.Base is { } start && value.Displacement >= ElementsOffset ? Holder(place.With(element.Array), start, depth) : Agreement.Unknown;
    }

    // Whether a value was loaded from a distance into the object that an expression reads.
    private Agreement Loaded(CodePlace holder, long offset, NativeValue value, int depth)
    {
        if (value.Base is not { } start || value.Index is not null)
        {
            return value.Base is null ? Agreement.Unknown : Agreement.Contradicts;
        }

        // The compiler may have computed part of the distance before.
        long distance = value.Displacement;
        while (start is { Kind: NativeValueKind.Computed, Base: { } inner, Index: null })
        {
            distance += start.Displacement;
            start = inner;
        }

        return distance != offset ? start.Kind is NativeValueKind.Computed or NativeValueKind.Unknown or NativeValueKind.Choice ? Agreement.Unknown : Agreement.Contradicts : Holder(holder, start, depth);
    }

    // The place inside the object fits: only an object that is certainly another one contradicts it.
    private Agreement Holder(CodePlace holder, NativeValue value, int depth)
    {
        if (value.Now is { } now && expressions.Read(holder) is { Kind: DumpValueKind.Reference or DumpValueKind.Struct, Bits: not 0 and var address })
        {
            // The program may have stored another object there since.
            return now == address || Match(holder, value, depth + 1) == Agreement.Agrees ? Agreement.Agrees : Agreement.Contradicts;
        }

        return Match(holder, value, depth + 1) switch
        {
            Agreement.Contradicts => Agreement.Contradicts,
            Agreement.Agrees => Agreement.Agrees,
            _ => Agreement.Fits,
        };
    }

    private static ulong? Address(NativeValue loaded) => loaded.Base is null && loaded.Index is null ? (ulong)loaded.Displacement
        : loaded.Base?.Now is { } start && loaded.Index is null ? start + (ulong)loaded.Displacement
        : null;

    private bool IsMethod(CallTarget? target, CodeMember method) => target?.Method is { MethodDesc: { } descriptor } reached
        && ((runtime.GetMethodByHandle(ulong.Parse(descriptor.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)) is { } found && method.Is(found))
            || (method.IsVirtual && reached.Name.EndsWith("." + method.Name, StringComparison.Ordinal)));

    private static bool IsCastHelper(CallTarget? target) => target?.Method?.Name.StartsWith("System.Runtime.CompilerServices.CastHelpers.", StringComparison.Ordinal) == true
        || (target?.Helper is { } helper && (helper.Contains("ISINSTANCEOF", StringComparison.OrdinalIgnoreCase) || helper.Contains("CHKCAST", StringComparison.OrdinalIgnoreCase)));

    private static Agreement Best(IEnumerable<Agreement> found)
    {
        Agreement best = Agreement.Contradicts;
        bool any = false;
        foreach (Agreement agreement in found)
        {
            any = true;
            best = agreement > best ? agreement : best;
        }

        return any ? best : Agreement.Unknown;
    }
}
