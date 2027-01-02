// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;

namespace DumpMiner.Code;

/// <summary>
/// Tells which call in the IL is the native call that returned a value. A method can be called many times in one statement,
/// and by code that the compiler put there and the IL does not show.
/// </summary>
internal sealed class ReturningCall(ExpressionReader expressions, OriginMatcher origins, CallSites calls)
{
    private const int MaxHolders = 8;

    /// <summary>
    /// Whether a value, or an object that it was read from, is what the native call returned, by all that the code passes there.
    /// That call can also be one that the method called in the code makes, which the compiler put into this one.
    /// </summary>
    public bool Is(CodePlace place, NativeValue returned) => Holders(place).Any(h => origins.MatchCall(h, returned) == Agreement.Agrees
        || (h.Expression is ILCall or ILWritten && calls.Method(h.Scope.Frame)?.Any(o => o.IsWithinCall(h) && o.Call is { } call && origins.MatchCall(o.Place(call), returned) == Agreement.Agrees) == true));

    /// <summary>Whether the call that a value, or an object that it was read from, is of passes something else than the native call got.</summary>
    public bool IsAnother(CodePlace place, NativeValue returned) => !Is(place, returned) && origins.MatchCall(Holders(place).Last(), returned) == Agreement.Contradicts;

    /// <summary>
    /// Whether the call that returned a value, or the object it was read from, can be another one than the code shows for it. A
    /// check of a type gives back what it was passed. The runtime's own helpers give the places of static fields, which are the
    /// same for all, and a new object is never null.
    /// </summary>
    public bool MayBeAnother(CrashFrame failing, CodePlace place, NativeValue returned)
    {
        if (OriginMatcher.IsCastHelper(returned.Target))
        {
            return failing is { Native: { } code, NativeFlow: { } flow } && code.Argument(1) is { } register && flow.Register(register, returned.At).OfCalls.Any(r => MayBeAnother(failing, place, r));
        }

        return !Is(place, returned) && (MayBeEarlier(failing, place, returned) || Holders(place).Last() switch
        {
            { Expression: ILCall { Creates: true, Method: var constructor } } => MayBeHidden(failing, constructor, returns: true),
            { Expression: ILField } => false,
            var root => returned.Target?.Helper is null && !origins.IsNew(failing, returned) && MayBeHidden(failing, Called() ?? Unnamed(root), returns: true),
        });

        CodeMember? Called() => (calls.Method(failing) ?? []).Where(o => o.Call is { } call && origins.IsMethod(returned.Target, call.Method, o.Scope)).Select(static o => o.Call!.Method).FirstOrDefault();

        static CodeMember? Unnamed(CodePlace root) => root.Expression is ILCall { Method: { Definition: (var module, _, _) } method } && !CodeReader.IsOfProgram(module) ? method : null;
    }

    /// <summary>Whether a call in an expression is of the method that returned a value, or of one that calls it.</summary>
    public bool MayMake(CodePlace place, ILCall call, NativeValue returned) => origins.IsMethod(returned.Target, call.Method, place.Scope)
        || calls.Method(place.Scope.Frame)?.Any(o => o.Call is { } made && origins.IsMethod(returned.Target, made.Method, o.Scope) && o.IsWithinCall(place)) == true;

    // The compiler can put what an earlier statement keeps in a variable to where it is used, and the map then gives the later
    // one all of that code. It can also give the code of several statements to one of them, and where the dump has no map, it
    // can be any of them that ran.
    private bool MayBeEarlier(CrashFrame failing, CodePlace place, NativeValue returned)
    {
        int start = failing.LacksMap ? int.MaxValue : Math.Max(failing.Stopped?.Start ?? 0, Outermost(place) is (var flow, var at) ? flow.StatementStart(at) : 0);
        return calls.Method(failing)?.Any(o => o.Outermost.Index < start && o.Call is { } call && origins.IsMethod(returned.Target, call.Method, o.Scope)
            && origins.MatchCall(o.Place(call), returned) != Agreement.Contradicts && !Holders(place).Any(h => h.Is(o.Place(call)) || o.IsWithin(h))) == true;
    }

    private static (ILFlow Flow, int At) Outermost(CodePlace place) => new ScopedOperation(place.Scope, Math.Max(place.Expression.At, 0)).Outermost;

    /// <summary>
    /// Whether a call that is not known can call a method as well which the native code calls, so that what that one runs is not
    /// there. Code of .NET calls a method of the program only by an object, and works with whatever its own calls return.
    /// </summary>
    /// <param name="failing">The frame whose code it is.</param>
    /// <param name="method">The method; null when it is not known.</param>
    /// <param name="returns">Whether what the method returned is used after the call that is not known.</param>
    public bool MayBeHidden(CrashFrame failing, CodeMember? method, bool returns = false)
    {
        bool byAny = !returns && (method is not { IsVirtual: false, CallsDelegate: false, Definition: (var module, _, _) } || !CodeReader.IsOfProgram(module));
        return Possible(failing, o => method is not null && o.Call?.Method.Is(method) == true, withMisplaced: returns) is not { } possible
            || StatementOperations.MayHide([.. possible.Where(o => (method is null || !o.IsOf(method)) && (byAny || (o.Call is { } call && expressions.MayCallProgram(call))))], expressions);
    }

    /// <summary>
    /// Whether a value can be of a method that the compiler put there and the code does not name, other than those that the
    /// expression, or a variable in it, has its value from, and those by which the code of .NET reads a collection for it.
    /// </summary>
    /// <param name="failing">The frame whose code it is.</param>
    /// <param name="place">The expression that the value seems to be of.</param>
    /// <param name="by">The operation that needs it; null when that is not known.</param>
    /// <param name="isMissing">Whether the dump shows that the expression has no value.</param>
    public bool MayBeFromHidden(CrashFrame failing, CodePlace place, ScopedOperation? by, bool isMissing = false)
    {
        CodePlace[] own = [.. Holders(place)];
        int? failed = isMissing && by is { Scope: { Caller: null, Flow: var flow }, Index: var index } && place.Expression is ILArgument or ILLocal && flow.HasOneValue(place.Expression) ? index : null;
        return Possible(failing, o => o == by) is not { } possible || StatementOperations.MayHide([.. possible.Where(o => !own.Any(h => h.Expression is ILCall && h.Expression.At == o.Index && o.Scope.Is(h.Scope))
            && !(failed is { } at && IsAfter(o, at)) && (o.Scope.IsProgram || (o.Call is { } call && expressions.MayCallProgram(call)) || !own.Any(o.IsWithin)))], expressions);

        // Whether the code comes to an operation only past the one that failed.
        static bool IsAfter(ScopedOperation operation, int failed) =>
            operation.Outermost is (var flow, var index) && (index == failed || !flow.Reaches(0, index, without: failed));
    }

    /// <summary>
    /// Whether the method can have failed on a way that does not lead to where a value is needed, in one that the compiler put
    /// there and the code does not name: that the value is missing then does not say that the method came to where it is needed.
    /// </summary>
    /// <param name="failing">The frame whose code it is.</param>
    /// <param name="by">The operation that needs the value.</param>
    public bool MayBeElsewhere(CrashFrame failing, ScopedOperation by) =>
        Possible(failing, o => o == by) is not { } possible || StatementOperations.MayHide([.. possible.Where(o => o.IsBeside(by))], expressions);

    /// <summary>
    /// Whether the code can have failed within a call that an expression has its value from: in a method that got the value, or an
    /// object it was read from, and that the compiler can have put there without its code being read.
    /// </summary>
    /// <param name="place">The expression.</param>
    /// <param name="value">What the failing instruction used.</param>
    public bool MayBeWithin(CodePlace place, NativeValue value) => Holders(place).Any(h => h.Expression is ILCall { Creates: false } call
        && (call.IsOpen ? expressions.MayGuess(h.Scope, call.Method) && expressions.Enter(h.Scope, call) is null : expressions.IsUnread(call.Method))
        && call.Arguments.Any(a => origins.Match(h.With(a), value) >= Agreement.Fits));

    /// <summary>
    /// The calls that an expression has its value from, those before them which these have it from where their code can be part of
    /// the method's, and those that run the operation which needs the expression.
    /// </summary>
    public IEnumerable<CodePlace> CallsBefore(CodePlace place, ScopedOperation? by)
    {
        foreach (CodePlace call in CallsBefore(place, MaxHolders))
        {
            yield return call;
        }

        for (CodeScope? scope = by?.Scope; scope?.Caller is { } caller; scope = caller)
        {
            if (caller.Flow.CallAt(scope.CalledAt) is { } call)
            {
                yield return new CodePlace(caller, call);
            }
        }
    }

    private IEnumerable<CodePlace> CallsBefore(CodePlace place, int steps)
    {
        foreach (CodePlace holder in Holders(place, steps, isSame: true))
        {
            var written = holder.Expression as ILWritten;
            if ((written?.Call ?? holder.Expression) is not ILCall call)
            {
                continue;
            }

            yield return holder.With(call);
            if (steps > 1 && expressions.Enter(holder.Scope, call) is { } called)
            {
                // What a struct is made of can be in it.
                IEnumerable<CodePlace> given = written is not null ? ExpressionReader.Written(called, written)
                    : call.Creates ? call.Arguments.Select(holder.With)
                    : ExpressionReader.Returned(called);
                foreach (CodePlace before in given.SelectMany(g => CallsBefore(g, steps / 2)))
                {
                    yield return before;
                }
            }
        }
    }

    /// <summary>
    /// The operations that can have been the first to need the object that one needs, with what each had it from: the operation
    /// itself, or, where the compiler moves such checks, an earlier call by the same object, whose method gave it back, put it where
    /// the code reads it, or has the operation.
    /// </summary>
    /// <param name="operation">The operation.</param>
    /// <param name="missing">Where the native code had the missing object from, if known.</param>
    public IReadOnlyList<(ScopedOperation By, CodePlace Object)> FirstUses(ScopedOperation operation, NativeValue? missing = null)
    {
        HashSet<CodePlace> seen = [];
        CodePlace own = operation.Place(operation.Inputs[0]);
        bool isNotNamed = missing is { Choices: var ways } && (missing.Kind == NativeValueKind.Choice ? ways : [missing])
            .Any(static v => v is { Kind: NativeValueKind.Returned, Target: null or { Method: null, Helper: null } });
        return operation.Scope.Frame.IsOptimized ? [.. Uses(operation, own)] : [(operation, own)];

        IEnumerable<(ScopedOperation, CodePlace)> Uses(ScopedOperation by, CodePlace used)
        {
            expressions.Step();
            if (!seen.Add(used))
            {
                return [];
            }

            switch (used.Expression)
            {
                case ILArgument { Index: var index }:
                    return ExpressionReader.Sources(used).SelectMany(s => s is { } written ? Uses(by, written) : used.Scope.Passed(index) is { } passed ? Uses(CalledOn(used) ?? by, passed) : [(by, used)]);
                // What a method gave to a task, and the code took out of it again.
                case ILCall { Method.TakesResult: true } taken when !StaysCall(taken, used.Scope) && expressions.GivenToTask(used, IsKeptApart) is { } given:
                    return given.SelectMany(g => Uses(by, g)).Concat(isNotNamed ? [(by, used)] : []);
                // The object of a call was checked before it, unless the compiler wrote the method here and knew what it gives back.
                case ILCall { ByObject: true } call when IsKeptApart(call, used.Scope):
                    return [(by, used)];
                // A cast can have made it null.
                case ILCast { OrNull: true, Value: var value }:
                    return Uses(by, used.With(value)).Append((by, used));
            }

            // What a field of an object holds can also be what it held before the code stored something there. Where the dump lacks
            // which method the native code called for the object, that can be the one that hands it on, which then needed it first.
            return expressions.HandedOnFrom(used) is { Count: > 0 } from ? from.SelectMany(f => Uses(by, f)).Concat(isNotNamed ? [(by, used)] : [])
                : origins.StoredBefore(used).SelectMany(s => Uses(by, s)).Append((by, used));
        }

        // Another method can run than the one that is read, and one can find its way to what it gives back only as it runs.
        bool IsKeptApart(ILCall call, CodeScope scope) => StaysCall(call, scope) || (expressions.Enter(scope, call) is { } called && expressions.IsDecidedAsItRuns(called));

        bool StaysCall(ILCall call, CodeScope scope) => expressions.MayOverride(call.Method) || !call.Method.MayInline
            || (missing is { Kind: NativeValueKind.Returned, Displacement: 0, Target: var target } && origins.IsMethod(target, call.Method, scope));

        // The call that led to a method, when it needed the object that the method runs on.
        static ScopedOperation? CalledOn(CodePlace place) =>
            place is { IsThis: true, Scope: { Caller: { } caller, CalledAt: var at } } && caller.Flow.CallAt(at) is { ByObject: true } ? new(caller, at) : null;
    }

    /// <summary>The operations that the failing instruction can be of: those of the whole method where the statement lacks what it is of; null when they are not known.</summary>
    /// <param name="failing">The frame whose instruction it is.</param>
    /// <param name="isNeeded">Tells what the instruction is of.</param>
    /// <param name="withMisplaced">Whether to add those of other statements that the map can have given to this one.</param>
    public IReadOnlyList<ScopedOperation>? Possible(CrashFrame failing, Func<ScopedOperation, bool> isNeeded, bool withMisplaced = false)
    {
        IReadOnlyList<ScopedOperation> statement = calls.Statement(failing);
        bool isOfStatement = statement.Any(isNeeded);
        return (isOfStatement && !withMisplaced ? statement : calls.Method(failing)) is not { } known || StatementOperations.LacksCalled(known, expressions) ? null
            : isOfStatement && withMisplaced ? [.. statement, .. known.Where(static o => o.IsMisplaced)]
            : known;
    }

    // A value and the objects that it was read from, one from the other. The last is a static field, what a call returned, or what
    // has one of several values, a variable or an expression such as x ?? y, after those of each of these. The value of a struct's
    // field also leads to the call that returned the struct. Those that are the same object end where a value was read from another
    // one.
    private IEnumerable<CodePlace> Holders(CodePlace place, int steps = MaxHolders, bool isSame = false)
    {
        for (; steps > 0; steps--)
        {
            yield return place;

            // A call that stays one is told from others by what the code passes it, where the simple form has an element for list[0].
            CodePlace simple = expressions.Simplify(place);
            place = simple.Expression is ILCall && place.Expression is ILCall && simple.Expression.At == place.Expression.At && simple.Scope.Is(place.Scope) ? place : simple;
            if (expressions.StoresOf(place) is [var stored])
            {
                foreach (CodePlace at in Holder(place, isSame) is { } holder ? Holders(holder, steps / 2, isSame) : [])
                {
                    yield return at;
                }

                place = expressions.Simplify(stored);
            }

            if (Holder(place, isSame) is not { } next)
            {
                break;
            }

            place = next;
        }

        foreach (CodePlace? value in place.Expression is ILChoice { Values: var values } ? values.Select(v => (CodePlace?)place.With(v)) : ExpressionReader.Sources(place))
        {
            foreach (CodePlace at in value is { } written ? Holders(written, steps / 2, isSame) : [])
            {
                yield return at;
            }
        }

        yield return place;
    }

    // What a value was read from, or where the code gives a variable its only value.
    private static CodePlace? Holder(CodePlace place, bool isSame) => place.Expression switch
    {
        ILField { Field: { OfStruct: false, Definition: not null } } or ILElement or ILLength when isSame => null,
        ILField { Target: { } target } => place.With(target),
        ILElement { Array: var array } => place.With(array),
        ILLength { Array: var array } => place.With(array),
        ILAddress { Of: var of } => place.With(of),
        ILIndirect { Address: var address } => place.With(address),
        ILCast { Value: var value } => place.With(value),
        _ => ExpressionReader.Sources(place) is [{ } only] ? only : null,
    };
}
