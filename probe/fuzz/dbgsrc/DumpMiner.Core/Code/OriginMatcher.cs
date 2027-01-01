// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Iced.Intel;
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
/// Whether what is not known counts as what fits: how far into an object a field is or where a static one is, which a
/// minidump can lack, and what a method that is not read returns or stores.
/// </param>
internal sealed class OriginMatcher(ClrRuntime runtime, ExpressionReader expressions, RuntimeAsyncMethods? asyncMethods, bool fillsGaps = false)
{
    private const int MaxDepth = 16;

    private const string AsyncHelpers = "System.Runtime.CompilerServices.AsyncHelpers";

    // What stands for a reference type in the names of the code that instantiations over reference types share.
    private const string Canon = "System.__Canon";

    // What the name of an instantiation has in place of a type that the dump lacks.
    private const char MissingName = '?';

    // The bits of a method table's first number that tell what the instantiation of a generic type is, and their value for one that
    // is not made for the code of others, such as List<int> (methodtable.h).
    private const uint InstantiationKind = 0x30, OwnInstantiation = 0x10;

    // An object starts with its method table; an array's length comes next, then its elements.
    private const int ObjectHeader = 8;
    private const int LengthOffset = 8;
    private const int ElementsOffset = 16;

    // What was compared, and at which depth: a large method leads to the same expression and value in many ways.
    private readonly Dictionary<Compared, (Agreement Found, int Depth)> _compared = [];

    private readonly StoredValues _stored = new(expressions);

    // Whether what is compared is an expression that an earlier run of a method which starts again had: the variables in it are others by now.
    private bool _isOfEarlierRun;

    // Whether what is compared is what a method that was called gave its caller.
    private bool _isHandedOn;

    // How many bytes a struct has at most that a method returns in registers.
    private readonly int _mostInRegisters = runtime.DataTarget.DataReader.TargetPlatform == OSPlatform.Windows ? sizeof(ulong) : 2 * sizeof(ulong);

    /// <summary>Where a delegate keeps the object that its method is called on.</summary>
    public int DelegateTarget { get; } = ClrDelegates.TargetOffset(runtime);

    private Agreement Gap => fillsGaps ? Agreement.Fits : Agreement.Unknown;

    /// <summary>Compares an expression with a value.</summary>
    /// <param name="place">The expression.</param>
    /// <param name="value">The value.</param>
    /// <param name="use">The operation that needs it, in the same method; null for any that the statement where the method stopped has.</param>
    public Agreement Match(CodePlace place, NativeValue value, int? use = null)
    {
        Agreement found = Match(place, value, 0);
        return found == Agreement.Unknown && IsHeld(place, value) ? Agreement.Agrees
            : OrGotBack(found, place.Scope, place.Expression.At, use ?? place.Scope.Frame.Statement?.End - 1, value);
    }

    // Whether the instruction which failed used the register that has the variable.
    private static bool IsHeld(CodePlace place, NativeValue value) => value.HeldIn is { } register && place switch
    {
        { Expression: ILConversion { Boxes: false, Value: var converted } } => IsHeld(place.With(converted), value),
        { Expression: ILArgument or ILLocal, Scope: { Caller: null, Frame: var frame } } => frame.RegisterOf(place.Expression) == register,
        { Expression: ILArgument argument, Scope: var scope } => scope.Passed(argument.Index) is { } passed && IsHeld(passed, value),
        _ => false,
    };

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
        var compared = new Compared(place, value, _isOfEarlierRun, _isHandedOn && value.WasMissing);
        if (!_compared.TryGetValue(compared, out (Agreement Found, int Depth) done) || done.Depth > depth)
        {
            bool dbg = Environment.GetEnvironmentVariable("DMDBG11") is { } name && Top(place.Scope) == name;
            if (dbg) { Console.Error.WriteLine($"  m{new string(' ', depth)}{depth} {place.Expression.GetType().Name}@{place.Expression.At} {(place.Expression as ILCall)?.Method}{(place.Expression as ILField)?.Field} in {place.Scope.Flow.Method.Member.Name} ~ {Short(value)}"); }
            done = (OrPutThere(Compare(place, value, depth), place, value, depth), depth);
            if (dbg) { Console.Error.WriteLine($"  m{new string(' ', depth)}{depth} = {done.Found}"); }
            static string Top(CodeScope s) { while (s.Caller is { } c) { s = c; } return s.Flow.Method.Member.Name; }
            static string Short(NativeValue v, int n = 0) => n > 6 ? "~" : $"{v.Kind}+{v.Displacement:x}{(v.Slot is { } sl ? " slot" : "")}{(v.Now is { } w ? $" now {w:x}" : "")}{(v.Index is null ? "" : " idx")}{(v.Target is null ? "" : $" {v.Target.Method?.Name ?? v.Target.Helper ?? v.Target.Address}")}({(v.Base is { } b ? Short(b, n + 1) : "")}{(v.Kind == NativeValueKind.Choice ? string.Join(" | ", v.Choices.Take(4).Select(c => Short(c, n + 1))) : "")})";
            _compared[compared] = done;
        }

        return done.Found;
    }

    // What optimized code reads from an object that it has just made is what it has put there itself, wherever it had that from:
    // the object that a new delegate calls its method on, for one.
    // That object itself is not in one of its own fields.
    private Agreement OrPutThere(Agreement found, CodePlace place, NativeValue value, int depth) =>
        found == Agreement.Contradicts && place.Scope.Frame is { IsOptimized: true } frame && value is { Kind: NativeValueKind.Loaded, Base: { } made } && IsNew(frame, made)
            && Match(place, made, depth + 1) != Agreement.Agrees ? Gap : found;

    // The code can have taken a way that is not followed. Each of the others leads to the instruction as well, so that the
    // expression it uses is one that has all of their values, and one of them alone shows no more than that it can be.
    private Agreement OfChoices(CodePlace place, NativeValue value, Func<NativeValue, Agreement> match)
    {
        NativeValue[] known = [.. value.Choices.Where(static c => c.Kind != NativeValueKind.Unknown)];
        Agreement[] found = [.. known.Select(match)];
        Agreement best = Best(found);
        return (best > Agreement.Unknown && Array.IndexOf(found, Agreement.Contradicts) >= 0) || (known is not [] && Array.TrueForAll(known, static k => k.IsUnsure) && expressions.MayThrow(place.Scope.Frame)) ? Agreement.Unknown : best;
    }

    // The same for what the code has read from.
    private Agreement OfBases(CodePlace place, NativeValue start, Func<NativeValue, Agreement> match)
    {
        Agreement found = OfChoices(place, start, match);
        return found <= Agreement.Unknown || WithoutNull(start) is not { } followed ? found
            : followed.Kind == NativeValueKind.Choice ? OfChoices(place, followed, match)
            : match(followed);
    }

    // The object that the code has read from, without the ways that give null: it did not come by one of those. That an expression
    // has such a way too tells nothing of the object. Null where the code shows no such way, or no other one.
    private static NativeValue? WithoutNull(NativeValue start) => start.Choices.RemoveAll(IsNull) is [_, ..] others && others.Length < start.Choices.Length
        ? others is [var only] ? only : start with { Choices = others }
        : null;

    private static bool IsNull(NativeValue value) => value is { Kind: NativeValueKind.Constant, Now: 0 };

    private Agreement Compare(CodePlace place, NativeValue value, int depth)
    {
        expressions.Step();

        if (value.Kind == NativeValueKind.Choice)
        {
            Agreement found = OfChoices(place, value, c => Match(place, c, depth + 1));
            return found == Agreement.Fits && IsOfEachRun(place, value, depth) ? Agreement.Agrees : found;
        }

        if (value.Kind == NativeValueKind.Exposed && !place.Scope.Frame.IsOptimized && IsReadInPlace(place.Expression))
        {
            return Agreement.Contradicts;
        }

        if (value is { Kind: NativeValueKind.Returned, Displacement: 0, Target: null or { Method: null, Helper: null } } && place.Expression is ILField or ILElement && IsGivenBack(place, byObject: value.Target is null))
        {
            return Gap;
        }

        switch (place.Expression)
        {
            case ILConversion { Unboxes: true, Value: var box }:
                return InBox(place.With(box), 0, value, depth);
            case ILConversion { Boxes: false, Value: var converted }:
                return Part(place, converted, value, depth);
            case ILArgument when _isHandedOn && value.WasMissing && expressions.WasCalledOn(place):
                return Agreement.Contradicts;
            case ILArgument or ILLocal:
                return Variable(place, value, depth);
            case ILChoice { Values: var values }:
                return Best(values.Select(v => Part(place, v, value, depth)));
            case ILConstant { Value: null }:
                return IsNull(value) ? Agreement.Agrees : Agreement.Contradicts;
            case ILConstant { Value: string }:
                return value.Now is 0 ? Agreement.Contradicts : Agreement.Unknown;
            case ILConstant { Value: long number }:
                // Of a register with a small number, only the lowest byte is sure to be what the code put there.
                return value.Now is { } now && (byte)now != (byte)number ? Agreement.Contradicts : Agreement.Unknown;
            case ILCast { Value: var inner, OrNull: var orNull }:
                // The helper does not tell for which cast it was called, and the dump can lack what the call leads to.
                return value.Kind == NativeValueKind.Returned && (IsCastHelper(value.Target) || value.Target is { Method: null, Helper: null }) ? Agreement.Fits
                    : orNull && IsNull(value) ? Agreement.Agrees
                    : Part(place, inner, value, depth);
            case ILCall { Creates: true, Method: var constructor }:
                return Created(place.Scope, constructor, value);
            case ILCall { Method: { Type: "System.Activator", Name: "CreateInstance" }, Arguments: [] } when IsNull(value):
                // new T() for a class: only the part of the method that is for structs starts from null.
                return Agreement.Contradicts;
            case ILCall { Arguments: [var given] } conversion when ExpressionReader.IsConversion(conversion.Method):
                return Part(place, given, value, depth);
            case ILCall { Method: { Name: "Await", Type: AsyncHelpers }, Arguments: [var awaited] } when value.Kind == NativeValueKind.Returned && ReturnsResult(value.Target) != false:
                return Awaited(place.With(awaited), value, depth);
            case ILCall { Method: { Name: "Await", Type: AsyncHelpers } } when IsGotBack(place.Scope, value):
                return Gap;
            case ILCall { Method.IsPlainRead: true, Arguments: [var reference] } given:
                // The compiler can write the read in place of the call also where it does not optimize, and it can leave the call.
                return Best([Through(place.With(reference), value, depth), value.Kind == NativeValueKind.Returned ? Call(place, given, value, depth) : Agreement.Contradicts]);
            case ILCall call:
                return Call(place, call, value, depth);
            case ILWritten { Call: var writer } stored:
                return value.Kind == NativeValueKind.Exposed
                    ? IsMethod(value.Target, writer.Method, place.Scope) ? Agreement.Agrees : Agreement.Unknown
                    : expressions.Enter(place.Scope, writer) is { } writing ? MatchHandedOn(ExpressionReader.Written(writing, stored), value, depth)
                    : Gap;
            case ILIndirect { Address: var address }:
                return Through(place.With(address), value, depth);
            case ILField { Target: null, Field: var field }:
                return OrStored(Static(place.Scope, field, value), place, value, depth);
            case ILField { Field.OfStruct: false }:
                // What a method returned is not told from what it returns it from.
                return OrStored(Field(place, value, depth), place, value, depth);
            case ILField when !place.Scope.Frame.IsOptimized && IsOfReturned(place.Expression):
                return value.Kind switch
                {
                    NativeValueKind.Returned => InReturned(place, 0, value, depth),
                    NativeValueKind.Loaded when value.Base is { Slot: not null } => Agreement.Unknown,
                    NativeValueKind.Exposed => Agreement.Unknown,
                    _ => Agreement.Contradicts,
                };
            case ILField:
                // The code can also call the getter that an indexer is, whose body the simple form has instead.
                Agreement read = Field(place, value, depth) is > Agreement.Unknown and var written ? written : Field(expressions.Simplify(place), value, depth);
                return OrStored(value.Kind == NativeValueKind.Returned ? Best([read, InReturned(place, 0, value, depth)]) : read, place, value, depth);
            case ILElement element:
                return OrStored(Element(place, element, value, depth), place, value, depth);
            case ILLength { Array: var measured }:
                return value.Kind == NativeValueKind.Loaded ? Loaded(place, measured, LengthOffset, value, depth) : Agreement.Unknown;
            default:
                return Agreement.Unknown;
        }
    }

    // Whether the code can have a field or an element from a method that it calls, such as a getter, and not read it itself.
    private bool IsGivenBack(CodePlace place, bool byObject)
    {
        CodePlace simple = expressions.Simplify(place);
        int at = place.Expression.At;
        for (CodeScope? scope = place.Scope; scope is not null; at = scope.CalledAt, scope = scope.Caller)
        {
            if (scope.Flow.CallAt(at) is { } call && (call.Method.IsLookedUp || !byObject) && expressions.Simplify(new CodePlace(scope, call)).Is(simple))
            {
                return true;
            }
        }

        return false;
    }

    // Code that is not optimized reads a field of an object, or an element of an array, right where the expression needs it: only
    // variables are in a place whose address a call can have.
    private static bool IsReadInPlace(ILExpression expression) => expression switch
    {
        ILElement or ILField { Target: null } or ILField { Field.OfStruct: false } => true,
        ILField { Target: { } target } => IsReadInPlace(target),
        _ => false,
    };

    // A struct that a method returned comes in registers, or in the place on the stack that the call was given for it. Only code
    // that has the method's code in it can read the struct where the method has it.
    private static bool IsOfReturned(ILExpression expression) => expression is ILField { Field.OfStruct: true, Target: { } target } && (target is ILCall { Creates: false } || IsOfReturned(target));

    /// <summary>What the code can have put where an expression reads a field or an element, and go on with; empty when it put nothing there, or that is not known.</summary>
    public IReadOnlyList<CodePlace> StoredBefore(CodePlace place) => expressions.Simplify(place) is { Expression: ILField or ILElement } read ? _stored.Before(read) ?? [] : [];

    // Optimized code need not load what it has just stored: it goes on with the value from where that came.
    private Agreement OrStored(Agreement read, CodePlace place, NativeValue value, int depth) =>
        read != Agreement.Contradicts || !place.Scope.Frame.IsOptimized ? read
            : _stored.Before(place) is not { } values ? Gap
            : values.Count == 0 ? read
            : MatchHandedOn(values, value, depth);

    // Code that the runtime suspends calls the form of a method that returns the result, not the task: the call returned
    // what was awaited.
    private Agreement Awaited(CodePlace task, NativeValue value, int depth) => task.Expression switch
    {
        _ when depth > MaxDepth => Agreement.Unknown,
        ILCall { Method.Name: "ConfigureAwait", Arguments: [var configured, ..] } => Awaited(task.With(configured), value, depth + 1),
        ILCall call when IsMethod(value.Target, call.Method, task.Scope) => ReturnsResult(value.Target) == true ? Agreement.Agrees : Agreement.Unknown,
        ILCall call when task.Scope.Frame.IsOptimized && expressions.Enter(task.Scope, call) is { } callee => Best(callee.Flow.Method.IsRuntimeAsync
            ? ExpressionReader.Results(callee).Select(r => Match(r, value, depth + 1))
            : ExpressionReader.Returned(callee).Select(r => Awaited(r, value, depth + 1))),
        _ => Agreement.Unknown,
    };

    // Whether a call returns the result of a task that its method declares; null when the dump does not show it.
    private bool? ReturnsResult(CallTarget? target) => asyncMethods is null || target?.Method is not { MethodDesc: { } descriptor } method || method.Name.StartsWith(AsyncHelpers + ".", StringComparison.Ordinal)
        ? false
        : asyncMethods.TakesContinuation(Address(descriptor));

    // What the code reads through a reference. A method that gave the reference back can have become a part of this one.
    private Agreement Through(CodePlace address, NativeValue value, int depth)
    {
        if (PointedTo(address) is { } pointed)
        {
            // The code can have the address of a field, and read by that alone.
            Agreement found = Match(pointed, value, depth + 1);
            return found != Agreement.Contradicts || depth > MaxDepth || value is not { Kind: NativeValueKind.Loaded, Index: null, Base: { } start } ? found
                : start.Kind == NativeValueKind.Choice ? OfBases(address, start, c => Through(address, value with { Base = c }, depth + 1))
                : start is { Kind: NativeValueKind.Computed, Index: null, Base: { } inside } ? Match(pointed, value with { Base = inside, Displacement = value.Displacement + start.Displacement }, depth + 1)
                : found;
        }

        if (depth > MaxDepth || value.Kind != NativeValueKind.Loaded)
        {
            return Agreement.Unknown;
        }

        Agreement read = Loaded(address, address.Expression, 0, value, depth, LoadBase.Pointer);
        return read > Agreement.Unknown || !(address.Scope.Frame.IsOptimized || address.Expression is ILCall { Method.IsIntrinsic: true }) ? read : Best([read, address.Expression switch
        {
            ILLocal => Best(ExpressionReader.Sources(address).Select(s => s is { } source ? Through(source, value, depth + 1) : Agreement.Contradicts)),
            ILCall { Method.MayInline: true } call => expressions.Enter(address.Scope, call) is { } callee && ExpressionReader.Returned(callee).ToList() is [_, ..] returned
                ? Best(returned.Select(r => Through(r, value, depth + 1)))
                : Unread(address.Scope, call.Method),

            // A field of a struct can have the address. The code goes on with the one that it put there, and needs no field.
            ILField => _stored.Before(address) is { Count: > 0 } kept ? Best(kept.Select(k => Through(k, value, depth + 1))) : Agreement.Unknown,
            ILChoice { Values: var values } => Best(values.Select(v => Through(address.With(v), value, depth + 1))),
            ILArithmetic or ILOther => Agreement.Unknown,
            _ => read,
        }]);
    }

    // The variable, field or element whose address an expression is, when it is written in the method.
    private static CodePlace? PointedTo(CodePlace address) => address.Expression switch
    {
        ILAddress { Of: var of } => address.With(of),
        ILLocal when ExpressionReader.Sources(address) is [{ Expression: ILAddress { Of: var of } } only] => only.With(of),
        ILArgument argument when ExpressionReader.Sources(address) is [null] && address.Scope.Passed(argument.Index) is { } passed => PointedTo(passed),
        _ => null,
    };

    private Agreement Variable(CodePlace place, NativeValue value, int depth)
    {
        Agreement found = Best(ExpressionReader.Sources(place).Select(source => source is { } written ? OrGotBack(Match(written, value, depth + 1), written.Scope, written.Expression.At, place.Expression.At, value)
            : place.Expression is not ILArgument argument ? (IsNull(value) ? Agreement.Agrees : Agreement.Contradicts)
            : place.Scope.Passed(argument.Index) is { } passed ? Best([OrGotBack(Match(passed, value, depth + 1), passed.Scope, passed.Expression.At, place.Scope.CalledAt, value), argument.Index == 0 ? Target(place.Scope, value, depth) : Agreement.Contradicts])
            : place.Scope.Caller is not { } caller ? OrGotBack(OrLater(Argument(place.Scope, argument.Index, value), place.Scope, argument.Index, value, depth), place.Scope, null, place.Expression.At, value)
            : caller.Flow.CallAt(place.Scope.CalledAt) is { Creates: true, Method: { OfStruct: false } constructor } ? Created(caller, constructor, value)
            : Agreement.Unknown));

        // Code that took over from other code has what that left of the variable, whatever wrote it before.
        if (value is { Kind: NativeValueKind.Passed or NativeValueKind.Exposed, Home: { } home } && place.Scope.Caller is null)
        {
            found = Best([found, place.Scope.Frame.IsHome(home, place.Expression) switch { true => Agreement.Agrees, false => Agreement.Contradicts, null => Agreement.Unknown }]);
        }

        // A call that has the address of the variable can have written it, or not: which of its values it has now is not told.
        return found == Agreement.Contradicts && value.Kind == NativeValueKind.Exposed && place.Scope.Flow.IsAddressed(place.Expression) ? Agreement.Unknown : found;
    }

    // Compares a part of an expression, which the method can have got ready before it waited for a task.
    private Agreement Part(CodePlace place, ILExpression part, NativeValue value, int depth) =>
        OrGotBack(Match(place.With(part), value, depth + 1), place.Scope, part.At, place.Expression.At, value);

    // What a method that the runtime suspends still needs after an await, it gets back from an object that the runtime kept it
    // in: that it was read from there does not contradict what the code had put into it.
    private Agreement OrGotBack(Agreement found, CodeScope scope, int? from, int? to, NativeValue value) =>
        found == Agreement.Contradicts && IsGotBack(scope, value) && scope.Frame.CanWait(from, to) ? Gap : found;

    // Whether a value can come from the object that the runtime kept what a method still needs in, and what it had waited for,
    // on one of the ways to the instruction at least.
    private static bool IsGotBack(CodeScope scope, NativeValue value) => scope is { Caller: null, Frame.TakesContinuation: true }
        && (value.Kind == NativeValueKind.Choice ? value.Choices.Any(c => IsGotBack(scope, c))
            : value is { Kind: NativeValueKind.Loaded, Index: null, Base: var kept } && (kept is null or { Kind: NativeValueKind.Unknown } || IsContinuation(scope, kept)));

    // Whether a value is what the runtime gives a method to go on from. The caller passes it after where the method is to put
    // a struct that it returns.
    private static bool IsContinuation(CodeScope scope, NativeValue value)
    {
        CodeMember method = scope.Flow.Method.Member;
        return value is { Kind: NativeValueKind.Passed, Register: { } register } && Generic(scope) is (var context, _) && (method.IsStatic ? 0 : 1) + (context ? 1 : 0) is var position
            && (scope.Frame.Native?.Argument(position) == register || (method.ValueType.Arguments is [{ IsReference: false }] && scope.Frame.Native?.Argument(position + 1) == register));
    }

    // The object of a method that a delegate calls is read out of the delegate, also where the code has just put it there.
    private Agreement Target(CodeScope called, NativeValue value, int depth) =>
        value.Kind == NativeValueKind.Loaded && !called.Flow.Method.Member.IsStatic && called.Caller is { } caller && caller.Flow.CallAt(called.CalledAt) is { ByObject: true, Method.CallsDelegate: true, Arguments: [var function, ..] } call
            ? Loaded(new CodePlace(caller, call), function, DelegateTarget, value, depth, LoadBase.Object)
            : Agreement.Contradicts;

    // A method that calls itself last starts again with other arguments, and an instruction of it then runs with what each run got.
    // What came as an argument is one of the first run, so where a later one can get something else as that, it only can be this.
    private Agreement OrLater(Agreement found, CodeScope scope, int index, NativeValue value, int depth)
    {
        if (found is not (Agreement.Contradicts or Agreement.Agrees) || !scope.HasFrame || !scope.Frame.IsOptimized)
        {
            return found;
        }

        (IReadOnlySet<int> arguments, IReadOnlyList<CodePlace> written) = expressions.Later(scope, index);
        if (found == Agreement.Agrees)
        {
            return arguments.Count > 1 || written.Count > 0 ? Agreement.Fits : found;
        }

        bool isOfEarlierRun = _isOfEarlierRun;
        _isOfEarlierRun = true;
        try
        {
            Agreement later = Best([.. arguments.Select(a => Argument(scope, a, value)), .. written.Select(w => Match(w, value, depth + 1))]);
            return later > Agreement.Fits ? Agreement.Fits : later;
        }
        finally
        {
            _isOfEarlierRun = isOfEarlierRun;
        }
    }

    // Whether what an expression is now can differ from what it was: the run before computed it, from what that got as its arguments.
    private bool IsOutdated(CodePlace place) => _isOfEarlierRun && !(place.Scope.Caller is null
        && place.Expression.Variables.All(v => v is ILArgument { Index: var index } && expressions.Later(place.Scope, index) is ({ Count: 1 }, [])));

    // Whether the whole code shows both what an argument came as and what it is when the method starts again: then it is the one
    // that has each of the values.
    private bool IsOfEachRun(CodePlace place, NativeValue value, int depth) =>
        place is { Expression: ILArgument { Index: var index }, Scope: { HasFrame: true, Caller: null, Frame.Native.IsWhole: true } scope }
        && value.Choices.All(static c => c.Kind != NativeValueKind.Unknown) && value.Choices.Any(c => Argument(scope, index, c) == Agreement.Agrees)
        && value.Choices.Any(c => Argument(scope, index, c) != Agreement.Agrees && Match(place, c, depth + 1) == Agreement.Fits);

    private static Agreement Argument(CodeScope scope, int index, NativeValue value)
    {
        if (value is not { Kind: NativeValueKind.Passed, Home: null })
        {
            return IsFound(value) || value.Home is not null ? Agreement.Contradicts : Agreement.Unknown;
        }

        if (Register(scope, index) is not { } register)
        {
            // Past the last register, arguments come on the stack, whose places are not told apart.
            return value.Register is null && scope.Frame.Native?.Argument(index) is null ? Agreement.Fits : Agreement.Unknown;
        }

        return value.Register is not { } came || came != register ? Agreement.Contradicts : Agreement.Agrees;
    }

    // Whether the method got a value, or the object that it is an address in, out of memory or from a call.
    private static bool IsFound(NativeValue value) => value is { Kind: NativeValueKind.Loaded or NativeValueKind.Returned } || (value is { Kind: NativeValueKind.Computed, Base: { } from } && IsFound(from));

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

        ClrMethod running = scope.Frame.Method;
        if (scope.Caller is not null || ArgumentsOf(MethodArguments(running.Name), ofMethod) is not { } methodArguments || ArgumentsOf(TypeArguments(running.Type.DisplayName), ofType) is not { } typeArguments)
        {
            return null;
        }

        bool context = methodArguments.Any(IsShared) || (typeArguments.Any(IsShared) && (method.Member.IsStatic || method.Member.OfStruct));
        return (context, methodArguments.Concat(typeArguments).All(static a => a == Canon));

        static string[]? ArgumentsOf(string[]? names, int count) => count == 0 ? [] : names?.Length == count && !names.Any(static n => n.Contains(MissingName)) ? names : null;

        static bool IsShared(string argument) => argument.Contains(Canon, StringComparison.Ordinal);
    }

    private Agreement Call(CodePlace place, ILCall call, NativeValue value, int depth)
    {
        if (value.Kind == NativeValueKind.Returned && value.Displacement == 0 && value.Target is not null
            && Reaches(value.Target, call.Method, place.Scope) is not Agreement.Contradicts and var reaches)
        {
            return ReturnsResult(value.Target) switch
            {
                false => reaches,
                true => Agreement.Contradicts,
                null => Agreement.Unknown,
            };
        }

        // The compiler puts a short method's code into its caller, and knows some without their IL.
        bool inlined = (place.Scope.Frame.IsOptimized && call.Method.MayInline) || call.Method.IsIntrinsic;
        if (value is { Kind: NativeValueKind.Returned, Target: null or { Method: null, Helper: null } })
        {
            // A call through a cell that the dump lacks is of one method always. Code that is not optimized makes no such call
            // where the object, or the delegate, decides.
            bool always = value.Target is not null;
            bool found = call.IsOpen;
            bool isOther = IsOfRuntime(value.Target) && call.Method is { HasCode: true, IsIntrinsic: false } && !found;
            if (!isOther && (always ? inlined || !found : call.Method.IsLookedUp))
            {
                return Agreement.Fits;
            }

            if (!always && !value.LooksUp)
            {
                return Unread(place.Scope, call.Method);
            }
        }

        return !inlined ? Agreement.Contradicts
            : expressions.Enter(place.Scope, call) is not { } callee ? Unread(place.Scope, call.Method)
            : value.WasMissing && expressions.Simplify(place.With(call)).Expression is ILCall { Method: var simple } && simple.Is(call.Method) ? MatchHandedOn(ExpressionReader.Returned(callee), value, depth)
            : Best(ExpressionReader.Returned(callee).Select(r => Match(r, value, depth + 1)));
    }

    // What a method called gave its caller. That is not the object it was called on, if it was missing: the call fails then, and
    // what the compiler leaves of the check can be the first use of what the caller got.
    private Agreement MatchHandedOn(IEnumerable<CodePlace> values, NativeValue value, int depth)
    {
        bool isHandedOn = _isHandedOn;
        _isHandedOn |= value.WasMissing;
        try
        {
            return Best([.. values.Select(v => Match(v, value, depth + 1))]);
        }
        finally
        {
            _isHandedOn = isHandedOn;
        }
    }

    // What a method that is not read returns can come from anywhere. What the framework's own code gets from its static methods is there.
    private Agreement Unread(CodeScope scope, CodeMember method) =>
        !scope.IsProgram && method is { IsStatic: true, ValueType.Kind: not (ClrElementType.Var or ClrElementType.MVar), Definition: (var module, _, _) } && !CodeReader.IsOfProgram(module) ? Agreement.Unknown : Gap;

    // A new object: the helper that makes it returns it, or the compiler gives it a place on the stack when nothing else keeps
    // it, and it is of the constructor's type.
    private Agreement Created(CodeScope scope, CodeMember constructor, NativeValue value)
    {
        if (value is not ({ Kind: NativeValueKind.Returned } or { Slot: not null }) || IsOfOtherMethod(scope, value))
        {
            return Agreement.Contradicts;
        }

        return value.Now is not { } now || expressions.TypeAt(now) is not { } type || constructor.Definition is not ({ } module, { } reader, { Kind: HandleKind.MethodDefinition } handle) ? Agreement.Unknown
            : type.Module.Address == module.Address && type.MetadataToken == MetadataTokens.GetToken(reader.GetMethodDefinition((MethodDefinitionHandle)handle).GetDeclaringType()) ? Agreement.Agrees
            : Agreement.Contradicts;
    }

    // Whether a method of the program gave the value back that is not among those that make the object.
    private bool IsOfOtherMethod(CodeScope scope, NativeValue value)
    {
        if (value.Target?.Method?.MethodDesc is not { } descriptor || runtime.GetMethodByHandle(Address(descriptor)) is not { } method || !CodeReader.IsOfProgram(method.Type.Module))
        {
            return false;
        }

        for (CodeScope? at = scope; at is not null; at = at.Caller)
        {
            if (at.Flow.Method.Member.Is(method))
            {
                return false;
            }
        }

        return true;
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
            : !IsShared(scope.Frame) && IsOfArgument(scope, value) ? Agreement.Contradicts
            : Gap;
    }

    // Whether a value was read out of an object that the method was given: a static field is only found that way in code
    // that instantiations share, from what it is given of its type parameters, and in code that got the place of the field back
    // after it waited.
    private static bool IsOfArgument(CodeScope scope, NativeValue value)
    {
        CodeScope outermost = scope;
        while (outermost.Caller is { } caller)
        {
            outermost = caller;
        }

        NativeValue at = value;
        while (at is { Kind: NativeValueKind.Loaded or NativeValueKind.Computed, Base: { } inner })
        {
            if (IsGotBack(outermost, at))
            {
                return false;
            }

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

        // The code can call the getter where the expression, with what it goes by left out, has the field.
        if (value is { Kind: NativeValueKind.Returned, Displacement: 0, Target.Method.MethodDesc: { } getter } && runtime.GetMethodByHandle(Address(getter)) is { } called && expressions.GivenBackBy(called)?.Is(field.Field) == true)
        {
            return Agreement.Agrees;
        }

        // The field of a struct is inside whatever holds the struct.
        long offset = 0;
        ILField at = field;
        while (at.Field.OfStruct)
        {
            if (value.Kind == NativeValueKind.Loaded && InElements(place, at, offset, value, depth) is { } found)
            {
                return found;
            }

            if (expressions.OffsetOf(place, at) is not { } inside)
            {
                return value.Kind is NativeValueKind.Loaded or NativeValueKind.Passed ? Gap : Agreement.Unknown;
            }

            offset += inside;
            if (at.Target is ILArgument passed && place.Scope.Caller is null && place.Scope.Flow.Method.Parameter(passed.Index)?.Type.Kind is null or ClrElementType.ByRef)
            {
                // The method of a struct has the struct's address, as one that takes it by reference.
                return value.Kind == NativeValueKind.Loaded ? Loaded(place, passed, offset, value, depth) : Agreement.Contradicts;
            }

            if (at.Target is ILField { Target: null } kept)
            {
                return value.Kind == NativeValueKind.Loaded && Address(value) is { } from && expressions.Read(place.With(kept)) is { Kind: DumpValueKind.Struct, Bits: var start } && from == start + (ulong)offset
                    ? Agreement.Agrees : Agreement.Unknown;
            }

            if (at.Target is ILConversion { Unboxes: true, Value: var box })
            {
                // The box of a nullable value has the value alone.
                return at.Field.Type.StartsWith("System.Nullable<", StringComparison.Ordinal) ? Agreement.Unknown : InBox(place.With(box), offset, value, depth);
            }

            if (at.Target is not ILField { Target: not null } outer)
            {
                return InVariable(place.With(at), offset, value, depth);
            }

            if (outer.Field.ValueType.Kind == ClrElementType.ByRef)
            {
                // That field has the address of the struct, which is somewhere else.
                return Agreement.Unknown;
            }

            at = outer;
        }

        return value.Kind != NativeValueKind.Loaded || (at == field && value.Base?.Now is { } now && expressions.TypeAt(now) is { } type && ExpressionReader.Declares(type, at.Field) == false) ? Agreement.Contradicts
            : Loaded(place, at.Target!, offset + (expressions.OffsetOf(place, at) ?? expressions.OffsetIn(value.Base?.Now, at.Field)) + ObjectHeader, value, depth, at != field ? LoadBase.Inside : field.Field.ValueType.Kind == ClrElementType.Struct ? LoadBase.Any : LoadBase.Object);
    }

    // What is in a box, which the code reads as a field of that object, or by the address that the runtime's own code gave back
    // when it checked the type.
    private Agreement InBox(CodePlace box, long offset, NativeValue value, int depth)
    {
        if (value is not { Kind: NativeValueKind.Loaded, Index: null, Base: { Slot: null } start })
        {
            // The code can have copied the struct before.
            return value.Kind == NativeValueKind.Passed ? Gap : Agreement.Unknown;
        }

        if (start.Kind == NativeValueKind.Choice)
        {
            return OfBases(box, start, c => InBox(box, offset, value with { Base = c }, depth + 1));
        }

        if (start.Kind == NativeValueKind.Returned && IsUnboxHelper(start.Target))
        {
            return value.Displacement != offset ? Agreement.Contradicts
                : box.Scope.Frame is { Native: { } native, NativeFlow: { } flow } && native.Argument(1) is { } register
                    && Match(box, flow.Register(register, start.At), depth + 1) is var passed and not Agreement.Unknown ? passed
                : Agreement.Fits;
        }

        // The dump can lack the name of the method that was called.
        Agreement read = Loaded(box, box.Expression, offset + ObjectHeader, value, depth, LoadBase.Inside);
        return read == Agreement.Contradicts && ((start is { Kind: NativeValueKind.Returned, Target: null or { Method: null } } && value.Displacement == offset) || (box.Scope.Frame.IsOptimized && MayMakeBox(box, depth)))
            ? Agreement.Unknown : read;
    }

    // Whether an object can be a box that the code has made itself: optimized code then goes on with what it has put there.
    private bool MayMakeBox(CodePlace place, int depth) => depth > MaxDepth || place.Expression switch
    {
        ILConversion { Boxes: var boxes, Value: var value } => boxes || MayMakeBox(place.With(value), depth + 1),
        ILCast { Value: var value } => MayMakeBox(place.With(value), depth + 1),
        ILChoice { Values: var values } => values.Any(v => MayMakeBox(place.With(v), depth + 1)),
        ILLocal or ILArgument => ExpressionReader.Sources(place).Any(s => (s ?? (place.Expression is ILArgument given ? place.Scope.Passed(given.Index) : null)) is { } from && MayMakeBox(from, depth + 1)),
        ILField or ILElement => _stored.Before(place) is not { } values || values.Any(v => MayMakeBox(v, depth + 1)),
        ILCall { Method: var method } => method.MayInline,
        _ => true,
    };

    // The field of a struct that is an element of an array, also where a local reference leads to it; null when it is of none.
    private Agreement? InElements(CodePlace place, ILField field, long offset, NativeValue value, int depth) => field.Target switch
    {
        ILElement element => InElement(place, field, element, offset, value, depth),
        ILLocal reference when ExpressionReader.Sources(place.With(reference)) is var sources && sources.Any(static s => s is { Expression: ILAddress { Of: ILElement } }) => Best(sources.Select(s => s switch
        {
            { Expression: ILAddress { Of: ILElement element } } => InElement(place, field, element, offset, value, depth),
            { Expression: ILCall { Method: { Type: "System.Runtime.CompilerServices.Unsafe", Name: "NullRef" } } } => Agreement.Contradicts,
            _ => Agreement.Unknown,
        })),
        _ => null,
    };

    private Agreement InElement(CodePlace place, ILField field, ILElement element, long offset, NativeValue value, int depth)
    {
        long distance = value.Displacement;
        bool isCounted = value.Index is not null;
        NativeValue? start = value.Base;
        for (; start is { Kind: NativeValueKind.Computed, Base: { } inner }; start = inner)
        {
            distance += start.Displacement;
            isCounted |= start.Index is not null;
        }

        if (start is null || !isCounted)
        {
            return Agreement.Unknown;
        }

        ILField moved = field with { Target = element };
        return Holder(place, element.Array, start, depth) is not (> Agreement.Contradicts and var held) ? Agreement.Contradicts
            : expressions.OffsetOf(place, moved) is not { } inside ? Gap
            : distance - StartOf(element) - offset - inside is not 0 and var away ? expressions.SizeOf(place, moved) is { } size && away % size != 0 ? Agreement.Contradicts : Agreement.Unknown
            : held;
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
        || target?.Method?.MethodDesc is not { } descriptor || TypeArguments(runtime.GetMethodByHandle(Address(descriptor))?.Type.DisplayName) is not { } arguments
        || arguments.Contains(type) || arguments.Any(static a => a.Contains(MissingName));

    // The types in the name of an instantiation. Null when it has none, and when the dump lacks its module's metadata: ClrMD then
    // numbers them, as in List<T1>.
    private static string[]? TypeArguments(string? name) => Arguments(name, 1);

    // Those in the name of a generic method, which has the assembly of each: Find[[Shop.Order, Shop],[System.Int32, System.Private.CoreLib]].
    private static string[]? MethodArguments(string? name) => Arguments(name, 2);

    private static string[]? Arguments(string? name, int level)
    {
        List<string> arguments = [];
        int depth = 0;
        int start = -1;
        for (int i = 0; i < name?.Length; i++)
        {
            char at = name[i];
            if (at is ',' or '>' or ']' && depth == level && start >= 0)
            {
                arguments.AddRange(i > start ? [name[start..i].Trim()] : []);
                start = at == ',' && level == 1 ? i + 1 : -1;
            }

            depth += at switch { '<' or '[' => 1, '>' or ']' => -1, _ => 0 };
            start = at is '<' or '[' && depth == level ? i + 1 : start;
        }

        return arguments.Count > 0 && !arguments.Exists(static a => a is ['T', >= '0' and <= '9', ..]) ? [.. arguments] : null;
    }

    // The field of a struct in a local variable, whose fields the compiler may keep in registers: what was stored there.
    private Agreement InVariable(CodePlace place, long offset, NativeValue value, int depth)
    {
        // The struct can also have been copied as a whole: the field is then as far into other memory as it is into the struct.
        // A method that was suspended gets its variables back from wherever the runtime kept them. One that the method was given
        // came in registers or on the stack, where the places of the arguments are not told apart.
        return expressions.StoresOf(place) is not { Count: > 0 } stores ? value.Kind == NativeValueKind.Passed ? Gap : Agreement.Unknown
            : Best(stores.Select(s => Match(s, value, depth + 1))) is var best and > Agreement.Contradicts ? best
            : value is { Kind: NativeValueKind.Loaded, Base: { } start, Index: null } && value.Displacement != offset && !IsComputed(start) && !place.Scope.Frame.TakesContinuation ? Agreement.Contradicts
            : Agreement.Unknown;
    }

    private Agreement Element(CodePlace place, ILElement element, NativeValue value, int depth)
    {
        if (value.Kind is not NativeValueKind.Loaded)
        {
            return value.Kind switch
            {
                // The runtime makes a method of each type of array with several dimensions, which reads an element. Not every dump says
                // which method was called, or what it is named.
                NativeValueKind.Returned when element.Indexes.Length > 1 => value.Target?.Method?.Name switch
                {
                    null or ['?', '.', ..] or [.., ']', '.', '?'] => Agreement.Fits,
                    var name when name.EndsWith("].Get", StringComparison.Ordinal) => Agreement.Agrees,
                    _ => Agreement.Contradicts,
                },
                NativeValueKind.Passed or NativeValueKind.Returned => Agreement.Contradicts,
                _ => Agreement.Unknown,
            };
        }

        if (value is { Index: null, Base: { Kind: NativeValueKind.Computed, Index: not null } address })
        {
            // Code that is not optimized computes where the element is before it loads it.
            value = value with { Base = address.Base, Index = address.Index, Scale = address.Scale, Displacement = address.Displacement + value.Displacement };
        }

        if (value.Index is null && value.Displacement < ElementsOffset && Start(value.Base) is ({ } array, >= ElementsOffset))
        {
            // A loop moves a pointer from element to element.
            return Holder(place, element.Array, array, depth) == Agreement.Contradicts ? Agreement.Contradicts : Agreement.Fits;
        }

        if (value.Index is null && value.Displacement < StartOf(element))
        {
            // A field of an object; but a loop may move a pointer from element to element.
            return value is { Displacement: > 0, Base.Kind: NativeValueKind.Loaded or NativeValueKind.Passed or NativeValueKind.Returned } ? Agreement.Contradicts : Agreement.Unknown;
        }

        return value.Base is not { } start || value.Displacement < ElementsOffset ? Agreement.Unknown
            : (start.Now is { } now && expressions.TypeAt(now) is { IsArray: false }) || (value.Index is null && !IsInside(start) && IsOther()) ? Agreement.Contradicts
            : Holder(place, element.Array, start, depth);

        // Whether the code loads another element than the one whose number the IL has. All are of one size, which only a
        // reference tells here.
        bool IsOther() => element.Indexes is [var index] && expressions.Simplify(place.With(index)).Expression is ILConstant { Value: long number } && value.Displacement - ElementsOffset is var distance
            && (place.Scope.Flow.Method.Operations[element.At].Code == OpCodes.Ldelem_Ref ? distance != number * sizeof(ulong) : number == 0 ? distance != 0 : distance == 0 || distance % number != 0);
    }

    // How far into an array its elements start: one of several dimensions has the length and the first number of each before them.
    private static int StartOf(ILElement element) => ElementsOffset + (element.Indexes.Length > 1 ? element.Indexes.Length * 2 * sizeof(int) : 0);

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
                    // What the last round left is the same pointer, further on. Any other way has to start at the same object.
                    (NativeValue From, long Distance)?[] starts = [.. choices.Where(static c => !IsNotFollowed(c)).Select(Start)];
                    return starts is [{ } first, ..] && Array.TrueForAll(starts, s => ReferenceEquals(s?.From, first.From)) ? first : null;
                case { Kind: NativeValueKind.Loaded or NativeValueKind.Passed or NativeValueKind.Returned }:
                    return (pointer, distance);
                default:
                    return null;
            }
        }

        return null;
    }

    private static bool IsNotFollowed(NativeValue pointer) => pointer switch
    {
        { Kind: NativeValueKind.Unknown } => true,
        { Kind: NativeValueKind.Computed, Base: { } inner, Index: null } => IsNotFollowed(inner),
        { Kind: NativeValueKind.Choice, Choices: var choices } => choices.All(IsNotFollowed),
        _ => false,
    };

    // Whether a value was loaded from a distance into the object or struct that a part of an expression reads. A minidump can
    // lack the distance; that it was loaded from another object then still shows.
    private Agreement Loaded(CodePlace place, ILExpression holder, long? offset, NativeValue value, int depth, LoadBase from = LoadBase.Any)
    {
        bool ofObject = from == LoadBase.Object;
        if (value.Base is not { } start || value.Index is not null)
        {
            return value.Base is null || (offset is null && !ofObject) ? Agreement.Unknown : Agreement.Contradicts;
        }

        // The compiler may have computed part of the distance before; but optimized code adds all of a field's distance from
        // the start of its object where it loads the field.
        long distance = value.Displacement;
        while (start is { Kind: NativeValueKind.Computed, Base: { } inner, Index: null } && !(ofObject && place.Scope.Frame.IsOptimized))
        {
            distance += start.Displacement;
            start = inner;
        }

        return ofObject && IsInside(start) ? Agreement.Contradicts
            : offset is null ? ofObject && Holder(place, holder, start, depth) == Agreement.Contradicts ? Agreement.Contradicts : Gap
            : distance == offset ? Holder(place, holder, start, depth, from == LoadBase.Pointer)
            : ofObject || IsDefinite(start) || (from == LoadBase.Inside && distance > offset) ? Agreement.Contradicts
            : Agreement.Unknown;

        static bool IsDefinite(NativeValue from) => from.Kind == NativeValueKind.Choice ? from.Choices.All(IsDefinite) : from.Kind is not (NativeValueKind.Computed or NativeValueKind.Unknown);
    }

    private static bool IsComputed(NativeValue from) => from.Kind == NativeValueKind.Choice ? from.Choices.Any(IsComputed) : from.Kind == NativeValueKind.Computed;

    // Whether a pointer can be to the inside of an object. One to the method's own stack can be to the start of an object there.
    private static bool IsInside(NativeValue from) => from.Kind == NativeValueKind.Choice ? from.Choices.Any(IsInside) : from is { Kind: NativeValueKind.Computed, Slot: null };

    // The place inside the object fits: only an object that is certainly another one contradicts it.
    private Agreement Holder(CodePlace place, ILExpression holder, NativeValue value, int depth, bool isPointer = false)
    {
        // The address of a variable that refers to an object is read as that object.
        if (value.Now is { } now && !IsOutdated(place.With(holder)) && expressions.Read(place.With(holder)) is { Kind: DumpValueKind.Reference or DumpValueKind.Struct, Bits: not 0 and var address } read && !(isPointer && read.Kind == DumpValueKind.Reference))
        {
            // The program may have stored another object there since.
            return now == address || Match(place.With(holder), value, depth + 1) == Agreement.Agrees ? Agreement.Agrees : Agreement.Contradicts;
        }

        Agreement held = Part(place, holder, value, depth);
        if (held == Agreement.Agrees && WithoutNull(value) is { } followed)
        {
            held = Part(place, holder, followed, depth);
        }

        return held is Agreement.Unknown ? Agreement.Fits : held;
    }

    private static ulong? Address(NativeValue loaded) => loaded.Base is null && loaded.Index is null ? (ulong)loaded.Displacement
        : loaded.Base?.Now is { } start && loaded.Index is null ? start + (ulong)loaded.Displacement
        : null;

    /// <summary>
    /// Compares what a call in the IL passes with what the native call got that returned a value: whether they are the same
    /// call, or at least one of the same method with the same arguments.
    /// </summary>
    public Agreement MatchCall(CodePlace place, NativeValue value) => MatchCall(place, value, 0);

    private Agreement MatchCall(CodePlace place, NativeValue value, int depth)
    {
        expressions.Step();
        if (depth > MaxDepth || place is not { Expression: ILCall { Creates: false, Method: var method, Arguments: var arguments } call, Scope: { Frame: { Native: { } native, NativeFlow: { } flow } } scope }
            || value is not { Kind: NativeValueKind.Returned, At: >= 0 and var at })
        {
            return Agreement.Unknown;
        }

        if (!IsMethod(value.Target, method, scope))
        {
            // The compiler can have put a method here that gives back what another one returned.
            return scope.Frame.IsOptimized && method.MayInline && expressions.Enter(scope, call) is { } callee
                ? Best(ExpressionReader.Returned(callee).Select(r => MatchCall(expressions.Simplify(r), value, depth + 1))) : Agreement.Unknown;
        }

        // The object comes first, then what the runtime itself passes: the types that shared code runs for, and what an async
        // method goes on from. A struct or a fraction shifts what follows it, and so does the place for a struct that is returned,
        // which a small one does not need. Then only that all is the same tells something.
        int own = method.IsStatic ? 0 : 1;
        int? added = (!method.MayTakeTypes || (method.OfType.AddRange(method.OfMethod) is [_, ..] types && types.All(static t => t.IsNumber)) ? 0
                : value.Target!.Method!.Name.Contains("System.__Canon", StringComparison.Ordinal) ? 1 : null as int?)
            + ReturnsResult(value.Target) switch { true => 1, false => 0, null => null as int? };
        int known = added is null ? own : own + method.NamedParameters.TakeWhile(IsPlain).Count();
        bool mayShift = MayBeStruct(method.NamedType) || method.NamedParameters.Any(MayBeStruct);

        Agreement all = known == arguments.Length ? Agreement.Agrees : Agreement.Unknown;
        for (int i = 0; i < Math.Min(known, arguments.Length); i++)
        {
            if (native.Argument(i < own ? i : i + (added ?? 0)) is not { } register)
            {
                return Agreement.Unknown;
            }

            NativeValue got = flow.Register(register, at);
            CodePlace given = place.With(arguments[i]);
            CodePlace passed = expressions.Simplify(given);
            Agreement found = passed.Expression is ILConstant { Value: { } constant } ? Constant(constant, got)
                : Match(given, got, use: call.At) switch
                {
                    Agreement.Agrees when got.OfCalls.Any() => MatchCall(passed, got, depth + 1),
                    var direct => direct,
                };
            if (found == Agreement.Contradicts)
            {
                return i >= own && mayShift ? Agreement.Unknown : found;
            }

            all = found == Agreement.Agrees ? all : Agreement.Unknown;
        }

        return all;

        // A number is written into the code, and so is where the runtime keeps a string of the program's.
        Agreement Constant(object constant, NativeValue got) => got is not { Kind: NativeValueKind.Constant, Now: { } now } ? Agreement.Unknown
            : constant switch { long number => (int)now == (int)number, string text => IsText(now, text), _ => null as bool? } switch
            {
                true => Agreement.Agrees,
                false => Agreement.Contradicts,
                null => Agreement.Unknown,
            };

        static bool MayBeStruct(DeclaredType type) => type.Kind is ClrElementType.Struct or ClrElementType.Var or ClrElementType.MVar;

        static bool IsPlain(DeclaredType type) => type.Kind is not (ClrElementType.Struct or ClrElementType.Float or ClrElementType.Double);
    }

    // Whether the string at an address is a text; null when what the dump has of it does not tell. ClrMD gives the characters that
    // are there, as if they were all.
    private bool? IsText(ulong address, string text)
    {
        IMemoryReader memory = runtime.DataTarget.DataReader;
        ulong start = address + (ulong)memory.PointerSize;
        if (runtime.Heap.GetObject(address) is not { IsValid: true, Type.IsString: true } || !memory.Read(start, out int length))
        {
            return null;
        }

        if (length != text.Length)
        {
            return false;
        }

        ReadOnlySpan<byte> expected = MemoryMarshal.AsBytes(text.AsSpan());
        Span<byte> there = new byte[expected.Length];
        int read = memory.Read(start + sizeof(int), there);
        return !expected[..read].SequenceEqual(there[..read]) ? false : read == there.Length ? true : null;
    }

    /// <summary>Whether a call in the native code made an object: one that reached the runtime's own code, and passed it nothing but a type first.</summary>
    /// <param name="frame">The frame whose native code it is.</param>
    /// <param name="returned">What the call returned.</param>
    public bool IsNew(CrashFrame frame, NativeValue returned) => returned.At is >= 0 and var at && IsOfRuntime(returned.Target)
        && frame is { Native: { } native, NativeFlow: { } flow } && native.Argument(0) is { } register
        && flow.Register(register, at) is { Kind: NativeValueKind.Constant, Now: { } type } && runtime.GetTypeByMethodTable(type) is not null;

    // Whether a call reached the runtime's own library, which has no code of the methods that a file has the code of.
    private bool IsOfRuntime(CallTarget? target) => target is { Method: null, Address: { } address }
        && ClrCode.InRuntime(runtime, Address(address));

    /// <summary>Whether a call in the native code reaches the method that one in the IL names.</summary>
    /// <param name="target">What the call in the native code reaches.</param>
    /// <param name="method">The method that the code names.</param>
    /// <param name="scope">Where the code names it.</param>
    public bool IsMethod(CallTarget? target, CodeMember method, CodeScope scope) => Reaches(target, method, scope) != Agreement.Contradicts;

    private Agreement Reaches(CallTarget? target, CodeMember method, CodeScope scope) =>
        target?.Method is not { MethodDesc: { } descriptor } reached ? Agreement.Contradicts
        : method.OfArray && reached.Name.EndsWith("]." + method.Name, StringComparison.Ordinal) ? Agreement.Agrees
        : runtime.GetMethodByHandle(Address(descriptor)) is { } found && method.Is(found) ? IsForSame(found, method, scope)
        : method.IsVirtual && RuntimeAsyncCalls.WithoutInstantiation(reached.Name).EndsWith("." + method.Name, StringComparison.Ordinal) ? Agreement.Agrees
        : Agreement.Contradicts;

    // Whether a method runs for the types that the code names. For each struct the runtime makes code of its own, and in the
    // name of what all classes share it writes System.__Canon for each of them.
    private Agreement IsForSame(ClrMethod reached, CodeMember method, CodeScope scope)
    {
        Agreement ofType = Compare(TypeArguments(reached.Type.DisplayName), method.OfType, IsOfStructs());
        Agreement ofMethod = Compare(MethodArguments(reached.Name), method.OfMethod, areStructs: false);
        return ofType < ofMethod ? ofType : ofMethod;

        // The code that an object runs belongs to the type that is shared, when it is, so this tells structs whose names the dump
        // lacks. A static method, and one of a struct or an interface, which has no base class, can be reached through a stub of
        // the very type that the code names.
        bool IsOfStructs() => !method.OfType.IsEmpty && !method.IsStatic && !method.OfStruct && reached.Type is { BaseType: not null, MethodTable: var type }
            && runtime.DataTarget.DataReader.Read(type, out uint flags) && (flags & InstantiationKind) == OwnInstantiation;

        Agreement Compare(string[]? names, ImmutableArray<DeclaredType> types, bool areStructs)
        {
            bool isKnown = true;
            for (int i = 0; i < types.Length; i++)
            {
                DeclaredType type = ExpressionReader.Named(types[i], scope);
                if (type.Kind is ClrElementType.Var or ClrElementType.MVar)
                {
                    continue;
                }

                string? name = names?.Length == types.Length ? names[i] : null;
                if ((areStructs && type.IsReference) || (name is not null && IsOther(name, type, isShared: names!.Contains(Canon))))
                {
                    return Agreement.Contradicts;
                }

                isKnown &= name?.Contains(MissingName) == false;
            }

            return isKnown || !IsCalledForOthers() ? Agreement.Agrees : Gap;
        }

        // Whether the frame's method can call the same one for other types as well.
        bool IsCalledForOthers() => expressions.Operations(scope.Frame)?.Any(o => o.Call is { Method: var called } && called.Is(method)
            && !(Names(called.OfType, o.Scope).SequenceEqual(Names(method.OfType, scope)) && Names(called.OfMethod, o.Scope).SequenceEqual(Names(method.OfMethod, scope)))) == true;

        static IEnumerable<string> Names(ImmutableArray<DeclaredType> types, CodeScope scope) => types.Select(t => ExpressionReader.Named(t, scope).Name);

        static bool IsOther(string name, DeclaredType type, bool isShared) =>
            name == Canon ? !type.IsReference : (isShared && type.IsReference) || (IsPlain(name) && IsPlain(type.Name) && name != type.Name);

        static bool IsPlain(string name) => !name.AsSpan().ContainsAny([MissingName, '<', '[', '`']);
    }

    /// <summary>The method that the native code of a frame called where the frame stopped; null when it does not tell.</summary>
    public ClrMethod? Called(CrashFrame caller) => caller is not { Faulted: false, Native: { } native, Stop: >= 0 and var stop } || !native.IsCall(stop) ? null
        : native.Target(stop)?.Method is { MethodDesc: { } descriptor } ? runtime.GetMethodByHandle(Address(descriptor))
        : native.Instructions[stop] is { Op0Kind: OpKind.Register, Op0Register: var held } && NativeCode.Number(held) is { } register
            && caller.NativeFlow?.Register(register, stop) is { Kind: NativeValueKind.Constant, Now: { } code } ? ClrCode.MethodAt(runtime, code)
        : null;

    private static ulong Address(string hexadecimal) => ulong.Parse(hexadecimal.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    /// <summary>Whether a call is of the runtime's own code that checks which type an object is of.</summary>
    public static bool IsCastHelper(CallTarget? target) => target?.Method?.Name.StartsWith("System.Runtime.CompilerServices.CastHelpers.", StringComparison.Ordinal) == true
        || (target?.Helper is { } helper && (helper.Contains("ISINSTANCEOF", StringComparison.OrdinalIgnoreCase) || helper.Contains("CHKCAST", StringComparison.OrdinalIgnoreCase)));

    // Of those, the one that gives the address of the struct in a box.
    private static bool IsUnboxHelper(CallTarget? target) => target is { Method.Name: "System.Runtime.CompilerServices.CastHelpers.Unbox" }
        || target?.Helper?.EndsWith("UNBOX", StringComparison.OrdinalIgnoreCase) == true;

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

        // What points to it.
        Pointer,
    }

    // An expression and a value, by identity: their contents can be as large as the method.
    private readonly struct Compared(CodePlace place, NativeValue value, bool isOfEarlierRun, bool isHandedOn) : IEquatable<Compared>
    {
        private readonly CodeScope _scope = place.Scope;
        private readonly ILExpression _expression = place.Expression;
        private readonly NativeValue _value = value;
        private readonly bool _isOfEarlierRun = isOfEarlierRun;
        private readonly bool _isHandedOn = isHandedOn;

        public bool Equals(Compared other) =>
            ReferenceEquals(_scope, other._scope) && ReferenceEquals(_expression, other._expression) && ReferenceEquals(_value, other._value)
            && _isOfEarlierRun == other._isOfEarlierRun && _isHandedOn == other._isHandedOn;

        public override bool Equals(object? obj) => obj is Compared other && Equals(other);

        public override int GetHashCode() =>
            HashCode.Combine(RuntimeHelpers.GetHashCode(_scope), RuntimeHelpers.GetHashCode(_expression), RuntimeHelpers.GetHashCode(_value));
    }
}
