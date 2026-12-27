// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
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
/// <param name="runtime">The runtime in the dump.</param>
/// <param name="expressions">Reads the expressions from the dump.</param>
/// <param name="asyncMethods">The async methods that the runtime itself suspends; null when it has none.</param>
/// <param name="fillsGaps">
/// Whether what is not known counts as what fits: how far into an object a field is, which a minidump can lack, and where a
/// method that is not read got what it returns.
/// </param>
internal sealed class OriginMatcher(ClrRuntime runtime, ExpressionReader expressions, RuntimeAsyncMethods? asyncMethods, bool fillsGaps = false)
{
    private const int MaxDepth = 16;

    private const string AsyncHelpers = "System.Runtime.CompilerServices.AsyncHelpers";

    // What stands for a reference type in the names of the code that instantiations over reference types share.
    private const string Canon = "System.__Canon";

    // An object starts with its method table; an array's length comes next, then its elements.
    private const int ObjectHeader = 8;
    private const int LengthOffset = 8;
    private const int ElementsOffset = 16;

    // Where a delegate keeps the object that its method is called on.
    private const int DelegateTarget = 8;

    // What was compared, and at which depth: a large method leads to the same expression and value in many ways.
    private readonly Dictionary<Compared, (Agreement Found, int Depth)> _compared = [];

    private readonly StoredValues _stored = new(expressions);

    // How many bytes a struct has at most that a method returns in registers.
    private readonly int _mostInRegisters = runtime.DataTarget.DataReader.TargetPlatform == OSPlatform.Windows ? sizeof(ulong) : 2 * sizeof(ulong);

    private Agreement Gap => fillsGaps ? Agreement.Fits : Agreement.Unknown;

    /// <summary>Compares an expression with a value.</summary>
    public Agreement Match(CodePlace place, NativeValue value) => Match(place, value, 0);

    /// <summary>Compares the place of a struct with the address that a call got for it.</summary>
    public Agreement MatchAddress(CodePlace place, NativeValue address)
    {
        bool ofObject = place.Expression is ILField { Field.OfStruct: false } or ILElement;
        return address.Slot is { } slot
            ? ofObject ? Agreement.Contradicts
                : place is { Scope: { Caller: null, Frame: var frame }, Expression: ILLocal } && frame.Variable(place.Expression) is { Kind: DumpValueKind.Struct, Bits: var home } ? home == slot ? Agreement.Agrees : Agreement.Contradicts
                : Agreement.Unknown
            : ofObject && address.Kind == NativeValueKind.Computed ? Match(place, address with { Kind = NativeValueKind.Loaded, Now = null })
            : Agreement.Unknown;
    }

    private Agreement Match(CodePlace place, NativeValue value, int depth)
    {
        if (depth > MaxDepth || value.Kind == NativeValueKind.Unknown)
        {
            return Agreement.Unknown;
        }

        // A comparison that started deeper had less room, and may know less.
        var compared = new Compared(place, value);
        if (!_compared.TryGetValue(compared, out (Agreement Found, int Depth) done) || done.Depth > depth)
        {
            done = (Compare(place, value, depth), depth);
            _compared[compared] = done;
        }

        return done.Found;
    }

    private Agreement Compare(CodePlace place, NativeValue value, int depth)
    {
        expressions.Step();

        if (value.Kind == NativeValueKind.Choice)
        {
            // The code can have taken a way that is not followed. Each of the others leads to the instruction as well, so that
            // the expression it uses is one that has all of their values, and one of them alone shows no more than that it can be.
            Agreement[] found = [.. value.Choices.Where(static c => c.Kind != NativeValueKind.Unknown).Select(c => Match(place, c, depth + 1))];
            Agreement best = Best(found);
            return best > Agreement.Unknown && Array.IndexOf(found, Agreement.Contradicts) >= 0 ? Agreement.Unknown : best;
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
            case ILConstant { Value: string }:
                return value.Now is 0 ? Agreement.Contradicts : Agreement.Unknown;
            case ILConstant { Value: long number }:
                // Of a register with a small number, only the lowest byte is sure to be what the code put there.
                return value.Now is { } now && (byte)now != (byte)number ? Agreement.Contradicts : Agreement.Unknown;
            case ILCast { Value: var inner, OrNull: var orNull }:
                // The helper does not tell for which cast it was called.
                return value.Kind == NativeValueKind.Returned && IsCastHelper(value.Target) ? Agreement.Fits
                    : orNull && value is { Kind: NativeValueKind.Constant, Now: 0 } ? Agreement.Agrees
                    : Match(place.With(inner), value, depth + 1);
            case ILCall { Creates: true, Method: var constructor }:
                return Created(constructor, value);
            case ILCall { Arguments: [var given] } conversion when ExpressionReader.IsConversion(conversion.Method):
                return Match(place.With(given), value, depth + 1);
            case ILCall { Method: { Name: "Await", Type: AsyncHelpers }, Arguments: [var awaited] } when value.Kind == NativeValueKind.Returned && ReturnsResult(value.Target) != false:
                return Awaited(place.With(awaited), value, depth);
            case ILCall call:
                return Call(place, call, value, depth);
            case ILWritten { Call: var writer, Argument: var argument }:
                return value.Kind == NativeValueKind.Exposed
                    ? IsMethod(value.Target, writer.Method) ? Agreement.Agrees : Agreement.Unknown
                    : expressions.Enter(place.Scope, writer) is { } writing ? Best(writing.Flow.StoredThrough(writer.Creates ? argument + 1 : argument).Select(s => Match(new CodePlace(writing, s), value, depth + 1)))
                    : Agreement.Unknown;
            case ILIndirect { Address: var address }:
                return PointedTo(place.With(address)) is { } pointed ? Match(pointed, value, depth + 1)
                    : value.Kind == NativeValueKind.Loaded ? Loaded(place.With(address), 0, value, depth)
                    : Agreement.Unknown;
            case ILField { Target: null, Field: var field }:
                return OrStored(Static(place.Scope, field, value), place, value, depth);
            case ILField { Field.OfStruct: false }:
                // What a method returned is not told from what it returns it from.
                return OrStored(Field(place, value, depth), place, value, depth);
            case ILField:
                Agreement read = Field(expressions.Simplify(place), value, depth);
                return OrStored(value.Kind == NativeValueKind.Returned ? Best([read, InReturned(place, 0, value, depth)]) : read, place, value, depth);
            case ILElement element:
                return OrStored(Element(place, element, value, depth), place, value, depth);
            case ILLength { Array: var measured }:
                return value.Kind == NativeValueKind.Loaded ? Loaded(place.With(measured), LengthOffset, value, depth) : Agreement.Unknown;
            default:
                return Agreement.Unknown;
        }
    }

    // Optimized code need not load what it has just stored: it goes on with the value from where that came.
    private Agreement OrStored(Agreement read, CodePlace place, NativeValue value, int depth) =>
        read != Agreement.Contradicts || !place.Scope.Frame.IsOptimized ? read
            : _stored.Before(place) is not { } values ? Agreement.Unknown
            : values.Count == 0 ? read
            : Best(values.Select(v => Match(v, value, depth + 1)));

    // Code that the runtime suspends calls the form of a method that returns the result, not the task: the call returned
    // what was awaited.
    private Agreement Awaited(CodePlace task, NativeValue value, int depth) => task.Expression switch
    {
        _ when depth > MaxDepth => Agreement.Unknown,
        ILCall { Method.Name: "ConfigureAwait", Arguments: [var configured, ..] } => Awaited(task.With(configured), value, depth + 1),
        ILCall call when IsMethod(value.Target, call.Method) => ReturnsResult(value.Target) == true ? Agreement.Agrees : Agreement.Unknown,
        ILCall call when task.Scope.Frame.IsOptimized && expressions.Enter(task.Scope, call) is { } callee => Best(callee.Flow.Method.IsRuntimeAsync
            ? ExpressionReader.Results(callee).Select(r => Match(r, value, depth + 1))
            : ExpressionReader.Returned(callee).Select(r => Awaited(r, value, depth + 1))),
        _ => Agreement.Unknown,
    };

    // Whether a call returns the result of a task that its method declares; null when the dump does not show it.
    private bool? ReturnsResult(CallTarget? target) => asyncMethods is null || target?.Method is not { MethodDesc: { } descriptor } method || method.Name.StartsWith(AsyncHelpers + ".", StringComparison.Ordinal)
        ? false
        : asyncMethods.TakesContinuation(Address(descriptor));

    // The variable, field or element whose address an expression is, when it is written in the method.
    private static CodePlace? PointedTo(CodePlace address) => address.Expression switch
    {
        ILAddress { Of: var of } => address.With(of),
        ILLocal when ExpressionReader.Sources(address) is [{ Expression: ILAddress { Of: var of } } only] => only.With(of),
        ILArgument argument when ExpressionReader.Sources(address) is [null] && address.Scope.Passed(argument.Index) is { } passed => PointedTo(passed),
        _ => null,
    };

    private Agreement Variable(CodePlace place, NativeValue value, int depth) =>
        Best(ExpressionReader.Sources(place).Select(source => source is { } written ? Match(written, value, depth + 1)
            : place.Expression is not ILArgument argument ? (value is { Kind: NativeValueKind.Constant, Now: 0 } ? Agreement.Agrees : Agreement.Contradicts)
            : place.Scope.Passed(argument.Index) is { } passed ? Best([Match(passed, value, depth + 1), argument.Index == 0 ? Target(place.Scope, value, depth) : Agreement.Contradicts])
            : place.Scope.Caller is not { } caller ? Argument(place.Scope, argument.Index, value)
            : caller.Flow.CallAt(place.Scope.CalledAt) is { Creates: true, Method: { OfStruct: false } constructor } ? Created(constructor, value)
            : Agreement.Unknown));

    // The object of a method that a delegate calls is read out of the delegate, also where the code has just put it there.
    private Agreement Target(CodeScope called, NativeValue value, int depth) =>
        value.Kind == NativeValueKind.Loaded && !called.Flow.Method.Member.IsStatic && called.Caller is { } caller && caller.Flow.CallAt(called.CalledAt) is { ByObject: true, Method.CallsDelegate: true, Arguments: [var function, ..] }
            ? Loaded(new CodePlace(caller, function), DelegateTarget, value, depth, LoadBase.Object)
            : Agreement.Contradicts;

    private static Agreement Argument(CodeScope scope, int index, NativeValue value)
    {
        if (value.Kind != NativeValueKind.Passed)
        {
            return value.Kind is NativeValueKind.Loaded or NativeValueKind.Returned ? Agreement.Contradicts : Agreement.Unknown;
        }

        if (Register(scope, index) is not { } register)
        {
            // Past the last register, arguments come on the stack, whose places are not told apart.
            return value.Register is null && scope.Frame.Native?.Argument(index) is null ? Agreement.Fits : Agreement.Unknown;
        }

        return value.Register is not { } came || came != register ? Agreement.Contradicts : Agreement.Agrees;
    }

    /// <summary>
    /// The register an argument of a method comes in, counting <c>this</c>: null when a struct, a fraction or an argument of
    /// the runtime's own may shift it.
    /// </summary>
    public static int? Register(CodeScope scope, int index)
    {
        ILMethod method = scope.Flow.Method;
        if (scope.Frame.Native is not { } native || Generic(scope) is not (var context, var references) || !IsPlain(method.Member.ValueType))
        {
            return null;
        }

        for (int i = 0; i <= index; i++)
        {
            if (method.Parameter(i) is { Type: var type } && !IsPlain(type))
            {
                return null;
            }
        }

        // The runtime's own arguments come after this.
        int own = (context ? 1 : 0) + (scope.Frame.TakesContinuation ? 1 : 0);
        return native.Argument(method.Member.IsStatic || index > 0 ? index + own : index);

        bool IsPlain(DeclaredType type) => type.Kind is not (ClrElementType.Struct or ClrElementType.Float or ClrElementType.Double)
            && (references || type.Kind is not (ClrElementType.Var or ClrElementType.MVar));
    }

    // Whether the runtime passes the code of a method what its type parameters are, as it does to code that instantiations
    // over reference types share, and whether all of them are reference types there. Null when that is not known.
    private static (bool Context, bool References)? Generic(CodeScope scope)
    {
        ILMethod method = scope.Flow.Method;
        MethodDefinition definition = method.Reader.GetMethodDefinition(method.Handle);
        int ofMethod = definition.GetGenericParameters().Count;
        int ofType = method.Reader.GetTypeDefinition(definition.GetDeclaringType()).GetGenericParameters().Count;
        if (ofMethod == 0 && ofType == 0)
        {
            return (false, false);
        }

        if (scope.Caller is not null)
        {
            return null;
        }

        int sharedOfMethod = ofMethod == 0 ? 0 : Count(scope.Frame.Method.Name);
        int sharedOfType = ofType == 0 ? 0 : Count(scope.Frame.Method.Type.Name);
        bool context = sharedOfMethod > 0 || (sharedOfType > 0 && (method.Member.IsStatic || method.Member.OfStruct));
        return (context, sharedOfMethod == ofMethod && sharedOfType == ofType);

        static int Count(string? name) => name is null ? 0 : (name.Length - name.Replace(Canon, string.Empty, StringComparison.Ordinal).Length) / Canon.Length;
    }

    private Agreement Call(CodePlace place, ILCall call, NativeValue value, int depth)
    {
        if (value.Kind == NativeValueKind.Returned && value.Displacement == 0 && value.Target is not null && IsMethod(value.Target, call.Method))
        {
            return ReturnsResult(value.Target) switch
            {
                false => Agreement.Agrees,
                true => Agreement.Contradicts,
                null => Agreement.Unknown,
            };
        }

        // The compiler puts a short method's code into its caller, and knows some without their IL.
        bool inlined = place.Scope.Frame.IsOptimized && call.Method.MayInline;
        if (value is { Kind: NativeValueKind.Returned, Target: null or { Method: null, Helper: null } })
        {
            // A call through a cell that the dump lacks is of one method always. Code that is not optimized makes no such call
            // where the object, or the delegate, decides.
            bool always = value.Target is not null;
            if (always ? inlined || !(call.ByObject && (call.Method.IsVirtual || call.Method.CallsDelegate)) : call.Method.IsLookedUp)
            {
                return Agreement.Fits;
            }

            if (!always && !value.LooksUp)
            {
                return Unread(place.Scope, call.Method);
            }
        }

        return !inlined ? Agreement.Contradicts
            : expressions.Enter(place.Scope, call) is { } callee ? Best(ExpressionReader.Returned(callee).Select(r => Match(r, value, depth + 1)))
            : Unread(place.Scope, call.Method);
    }

    // What a method that is not read returns can come from anywhere. What the framework's own code gets from its static methods is there.
    private Agreement Unread(CodeScope scope, CodeMember method) =>
        !scope.IsProgram && method is { IsStatic: true, ValueType.Kind: not (ClrElementType.Var or ClrElementType.MVar), Definition: (var module, _, _) } && !CodeReader.IsOfProgram(module) ? Agreement.Unknown : Gap;

    // A new object: the helper that makes it returns it, or the compiler gives it a place on the stack when nothing else keeps
    // it, and it is of the constructor's type.
    private Agreement Created(CodeMember constructor, NativeValue value)
    {
        if (value is not ({ Kind: NativeValueKind.Returned } or { Slot: not null }))
        {
            return Agreement.Contradicts;
        }

        return value.Now is not { } now || expressions.TypeAt(now) is not { } type || constructor.Definition is not ({ } module, { } reader, { Kind: HandleKind.MethodDefinition } handle) ? Agreement.Unknown
            : type.Module.Address == module.Address && type.MetadataToken == MetadataTokens.GetToken(reader.GetMethodDefinition((MethodDefinitionHandle)handle).GetDeclaringType()) ? Agreement.Agrees
            : Agreement.Contradicts;
    }

    private Agreement Static(CodeScope scope, CodeMember field, NativeValue value)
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

        return Address(value) is { } from && expressions.AddressOf(field) is { } address ? from == address ? Agreement.Agrees : Agreement.Contradicts
            : !IsShared(scope.Frame) && IsOfArgument(value) ? Agreement.Contradicts
            : Agreement.Unknown;
    }

    // Whether a value was read out of an object that the method was given: a static field is only found that way in code
    // that instantiations share, from what it is given of its type parameters.
    private static bool IsOfArgument(NativeValue value)
    {
        NativeValue at = value;
        while (at is { Kind: NativeValueKind.Loaded or NativeValueKind.Computed, Base: { } inner })
        {
            at = inner;
        }

        return at.Kind == NativeValueKind.Passed;
    }

    private static bool IsShared(CrashFrame frame) =>
        FieldSignatures.IsShared(frame.Method.Type) || frame.Method.Name?.Contains(Canon, StringComparison.Ordinal) == true;

    private Agreement Field(CodePlace place, NativeValue value, int depth)
    {
        if (place.Expression is not ILField { Target: not null } field)
        {
            return Match(place, value, depth + 1);
        }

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
                return value.Kind == NativeValueKind.Loaded ? Gap : Agreement.Unknown;
            }

            offset += inside;
            if (at.Target is ILArgument passed && place.Scope.Caller is null && place.Scope.Flow.Method.Parameter(passed.Index)?.Type.Kind is null or ClrElementType.ByRef)
            {
                // The method of a struct has the struct's address, as one that takes it by reference.
                return value.Kind == NativeValueKind.Loaded ? Loaded(place.With(passed), offset, value, depth) : Agreement.Contradicts;
            }

            if (at.Target is ILField { Target: null } kept)
            {
                return value.Kind == NativeValueKind.Loaded && Address(value) is { } from && expressions.Read(place.With(kept)) is { Kind: DumpValueKind.Struct, Bits: var start } && from == start + (ulong)offset
                    ? Agreement.Agrees : Agreement.Unknown;
            }

            if (at.Target is not ILField { Target: not null } outer)
            {
                return InVariable(place.With(at), offset, value, depth);
            }

            at = outer;
        }

        return value.Kind != NativeValueKind.Loaded || (at == field && value.Base?.Now is { } now && expressions.TypeAt(now) is { } type && ExpressionReader.Declares(type, at.Field) == false) ? Agreement.Contradicts
            : Loaded(place.With(at.Target!), offset + expressions.OffsetOf(place, at) + ObjectHeader, value, depth, at != field ? LoadBase.Inside : field.Field.ValueType.Kind == ClrElementType.Struct ? LoadBase.Any : LoadBase.Object);
    }

    // The field of a struct that a method returned: registers bring a small one back.
    private Agreement InReturned(CodePlace place, long offset, NativeValue value, int depth, CodePlace? part = null)
    {
        if (depth > MaxDepth)
        {
            return Agreement.Unknown;
        }

        switch (place.Expression)
        {
            case ILField { Target: { } target, Field.OfStruct: true } field:
                return expressions.OffsetOf(place, field) is { } inside ? InReturned(place.With(target), offset + inside, value, depth + 1, place) : Gap;
            case ILAddress { Of: var of }:
                return InReturned(place.With(of), offset, value, depth + 1, part);
            case ILCall { Creates: false } call when part is { Expression: ILField outer } whole:
                Agreement found = expressions.SizeOf(whole, outer) > _mostInRegisters || !CanReturn(value.Target, call.Method, outer.Field.Type) ? Agreement.Contradicts : Match(place, value with { Displacement = 0 }, depth + 1);
                // A number with a fraction comes in a register of its own, and then the first of these has what is behind it.
                return value.Displacement == offset || found == Agreement.Contradicts ? found : Agreement.Unknown;
            case ILArgument or ILLocal:
                return Best(ExpressionReader.Sources(place).Select(s => (s ?? (place.Expression is ILArgument given ? place.Scope.Passed(given.Index) : null)) is { } from ? InReturned(from, offset, value, depth + 1, part) : Agreement.Contradicts));
            case ILChoice { Values: var values }:
                return Best(values.Select(v => InReturned(place.With(v), offset, value, depth + 1, part)));
            default:
                return Agreement.Contradicts;
        }
    }

    // Whether what a call reached can have returned the struct where the code calls a method of a generic type: instantiations
    // over structs share no code, so that the name of the type has the struct.
    private bool CanReturn(CallTarget? target, CodeMember called, string type) => called.ValueType.Kind != ClrElementType.Var || type.Contains('<')
        || target?.Method?.MethodDesc is not { } descriptor || runtime.GetMethodByHandle(Address(descriptor))?.Type.Name is not { } name
        || !name.Contains('<') || Array.IndexOf(name.Split(['<', '>', ','], StringSplitOptions.TrimEntries), type) >= 0;

    // The field of a struct in a local variable, whose fields the compiler may keep in registers: what was stored there.
    private Agreement InVariable(CodePlace place, long offset, NativeValue value, int depth)
    {
        // The struct can also have been copied as a whole: the field is then as far into other memory as it is into the struct.
        // A method that was suspended gets its variables back from wherever the runtime kept them.
        return expressions.StoresOf(place) is not { Count: > 0 } stores ? Agreement.Unknown
            : Best(stores.Select(s => Match(s, value, depth + 1))) is var best and > Agreement.Contradicts ? best
            : value is { Kind: NativeValueKind.Loaded, Base: { } start, Index: null } && value.Displacement != offset && !IsComputed(start) && !place.Scope.Frame.TakesContinuation ? Agreement.Contradicts
            : Agreement.Unknown;
    }

    private Agreement Element(CodePlace place, ILElement element, NativeValue value, int depth)
    {
        if (value.Kind is not NativeValueKind.Loaded)
        {
            // The runtime makes a method of each type of array with several dimensions, which reads an element.
            return value.Kind == NativeValueKind.Returned && element.Indexes.Length > 1 && value.Target?.Method?.Name.EndsWith("].Get", StringComparison.Ordinal) != false ? Agreement.Agrees
                : value.Kind is NativeValueKind.Passed or NativeValueKind.Returned ? Agreement.Contradicts
                : Agreement.Unknown;
        }

        if (value is { Index: null, Base: { Kind: NativeValueKind.Computed, Index: not null } address })
        {
            // Code that is not optimized computes where the element is before it loads it.
            value = value with { Base = address.Base, Index = address.Index, Scale = address.Scale, Displacement = address.Displacement + value.Displacement };
        }

        if (value.Index is null && value.Displacement < ElementsOffset && Start(value.Base) is ({ } array, >= ElementsOffset))
        {
            // A loop moves a pointer from element to element.
            return Holder(place.With(element.Array), array, depth) == Agreement.Contradicts ? Agreement.Contradicts : Agreement.Fits;
        }

        if (value.Index is null && value.Displacement < ElementsOffset)
        {
            // A field of an object; but a loop may move a pointer from element to element.
            return value is { Displacement: > 0, Base.Kind: NativeValueKind.Loaded or NativeValueKind.Passed or NativeValueKind.Returned } ? Agreement.Contradicts : Agreement.Unknown;
        }

        return value.Base is not { } start || value.Displacement < ElementsOffset ? Agreement.Unknown
            : (start.Now is { } now && expressions.TypeAt(now) is { IsArray: false }) || (value.Index is null && !IsInside(start) && IsOther()) ? Agreement.Contradicts
            : Holder(place.With(element.Array), start, depth);

        // Whether the code loads another element than the one whose number the IL has. All are of one size, which only a
        // reference tells here.
        bool IsOther() => element.Indexes is [var index] && expressions.Simplify(place.With(index)).Expression is ILConstant { Value: long number } && value.Displacement - ElementsOffset is var distance
            && (place.Scope.Flow.Method.Operations[element.At].Code == OpCodes.Ldelem_Ref ? distance != number * sizeof(ulong) : number == 0 ? distance != 0 : distance == 0 || distance % number != 0);
    }

    // Where a pointer that a loop moves started: an object and how far into it.
    private static (NativeValue From, long Distance)? Start(NativeValue? pointer)
    {
        long distance = 0;
        for (int depth = 0; pointer is not null && depth < MaxDepth; depth++)
        {
            switch (pointer)
            {
                case { Kind: NativeValueKind.Computed, Base: { } inner, Index: null }:
                    distance += pointer.Displacement;
                    pointer = inner;
                    break;
                case { Kind: NativeValueKind.Choice, Choices: var choices }:
                    // What the last round left is the same pointer, further on.
                    (NativeValue From, long Distance)[] starts = [.. choices.Select(Start).OfType<(NativeValue, long)>()];
                    return starts is [var only] || (starts.Length > 1 && starts.All(s => ReferenceEquals(s.From, starts[0].From))) ? (starts[0].From, starts[0].Distance) : null;
                case { Kind: NativeValueKind.Loaded or NativeValueKind.Passed or NativeValueKind.Returned }:
                    return (pointer, distance);
                default:
                    return null;
            }
        }

        return null;
    }

    // Whether a value was loaded from a distance into the object or struct that an expression reads. A minidump can lack the
    // distance; that it was loaded from another object then still shows.
    private Agreement Loaded(CodePlace holder, long? offset, NativeValue value, int depth, LoadBase from = LoadBase.Any)
    {
        bool ofObject = from == LoadBase.Object;
        if (value.Base is not { } start || value.Index is not null)
        {
            return value.Base is null || (offset is null && !ofObject) ? Agreement.Unknown : Agreement.Contradicts;
        }

        // The compiler may have computed part of the distance before; but optimized code adds all of a field's distance from
        // the start of its object where it loads the field.
        long distance = value.Displacement;
        while (start is { Kind: NativeValueKind.Computed, Base: { } inner, Index: null } && !(ofObject && holder.Scope.Frame.IsOptimized))
        {
            distance += start.Displacement;
            start = inner;
        }

        return ofObject && IsInside(start) ? Agreement.Contradicts
            : offset is null ? ofObject && Holder(holder, start, depth) == Agreement.Contradicts ? Agreement.Contradicts : Gap
            : distance == offset ? Holder(holder, start, depth)
            : ofObject || IsDefinite(start) || (from == LoadBase.Inside && distance > offset) ? Agreement.Contradicts
            : Agreement.Unknown;

        static bool IsDefinite(NativeValue from) => from.Kind == NativeValueKind.Choice ? from.Choices.All(IsDefinite) : from.Kind is not (NativeValueKind.Computed or NativeValueKind.Unknown);
    }

    private static bool IsComputed(NativeValue from) => from.Kind == NativeValueKind.Choice ? from.Choices.Any(IsComputed) : from.Kind == NativeValueKind.Computed;

    // Whether a pointer can be to the inside of an object. One to the method's own stack can be to the start of an object there.
    private static bool IsInside(NativeValue from) => from.Kind == NativeValueKind.Choice ? from.Choices.Any(IsInside) : from is { Kind: NativeValueKind.Computed, Slot: null };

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

    /// <summary>Whether a call in the native code reaches the method that one in the IL names.</summary>
    public bool IsMethod(CallTarget? target, CodeMember method) => target?.Method is { MethodDesc: { } descriptor } reached
        && ((method.OfArray && reached.Name.EndsWith("]." + method.Name, StringComparison.Ordinal))
            || (runtime.GetMethodByHandle(Address(descriptor)) is { } found && method.Is(found))
            || (method.IsVirtual && reached.Name.EndsWith("." + method.Name, StringComparison.Ordinal)));

    private static ulong Address(string hexadecimal) => ulong.Parse(hexadecimal.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    /// <summary>Whether a call is of the runtime's own code that checks which type an object is of.</summary>
    public static bool IsCastHelper(CallTarget? target) => target?.Method?.Name.StartsWith("System.Runtime.CompilerServices.CastHelpers.", StringComparison.Ordinal) == true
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

    // What the pointer is that the code loads through, when that is known of the expression.
    private enum LoadBase
    {
        // It can be anything.
        Any,

        // The object that holds what is loaded.
        Object,

        // The object, or the struct inside it that holds what is loaded: never before the object.
        Inside,
    }

    // An expression and a value, by identity: their contents can be as large as the method.
    private readonly struct Compared(CodePlace place, NativeValue value) : IEquatable<Compared>
    {
        private readonly CodeScope _scope = place.Scope;
        private readonly ILExpression _expression = place.Expression;
        private readonly NativeValue _value = value;

        public bool Equals(Compared other) =>
            ReferenceEquals(_scope, other._scope) && ReferenceEquals(_expression, other._expression) && ReferenceEquals(_value, other._value);

        public override bool Equals(object? obj) => obj is Compared other && Equals(other);

        public override int GetHashCode() =>
            HashCode.Combine(RuntimeHelpers.GetHashCode(_scope), RuntimeHelpers.GetHashCode(_expression), RuntimeHelpers.GetHashCode(_value));
    }
}
