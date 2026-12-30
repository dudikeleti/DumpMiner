// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection.Emit;
using DumpMiner.Analysis;
using Iced.Intel;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>What the caller of a frame passed as an argument.</summary>
/// <param name="Place">The expression.</param>
/// <param name="Frame">The position of the caller's frame.</param>
/// <param name="Native">The value in the caller's native code; null when it was not read.</param>
internal readonly record struct PassedValue(CodePlace Place, int Frame, NativeValue? Native);

/// <summary>Finds what a frame of the stack was called with, in the code of its caller.</summary>
internal sealed class CallSites(CrashStack stack, ExpressionReader expressions, OriginMatcher origins)
{
    private readonly Dictionary<CrashFrame, IReadOnlyList<ScopedOperation>> _statements = [];
    private readonly Dictionary<(CrashFrame, CrashFrame?), IReadOnlyList<ScopedOperation>> _stops = [];
    private readonly Dictionary<(int Frame, int Argument, bool IsNow), PassedValue?> _passed = [];
    private readonly Dictionary<(int Frame, bool IsNow), ulong?> _kept = [];

    /// <summary>The operations of the statement a frame stopped in.</summary>
    public IReadOnlyList<ScopedOperation> Statement(CrashFrame frame)
    {
        if (!_statements.TryGetValue(frame, out IReadOnlyList<ScopedOperation>? found))
        {
            found = StatementOperations.Of(frame, expressions);
            _statements.Add(frame, found);
        }

        return found;
    }

    /// <summary>The operations of the whole method of a frame; null when its IL is not read.</summary>
    public IReadOnlyList<ScopedOperation>? Method(CrashFrame frame) => expressions.Operations(frame);

    /// <summary>
    /// The operations of the statement that the frame at a position called or threw from. When the call can stand for others,
    /// or the dump does not map the frame's machine code to its IL, the ones it can have stopped at, each after the calls
    /// whose code it is in.
    /// </summary>
    public IReadOnlyList<ScopedOperation> Stopped(int frame) => Stopped(stack.Frames[frame], stack[frame - 1]);

    /// <summary>
    /// Whether the call that the frame at a position stopped at can stand for others of its method. Of several calls that
    /// never return and pass the same, the compiler keeps one when it optimizes, and the runtime maps that to the statement
    /// of only one of them.
    /// </summary>
    public bool IsShared(int frame) => IsShared(stack.Frames[frame], stack[frame - 1]);

    private static bool IsShared(CrashFrame frame, CrashFrame? called) =>
        called is not null && frame is { IsOptimized: true, Faulted: false } && !Returns(called) && (frame.NativeFlow?.Ways() is not [_] || frame.IsReachedFromElsewhere);

    private static bool Returns(CrashFrame called) => called.Flow is { Method: var method } ? method.CanReturn : called.Method.Name?.StartsWith("Throw", StringComparison.Ordinal) != true;

    /// <summary>Whether the code of a frame can hold a method that is not known from its IL; optionally, only one that the program's own code calls.</summary>
    public bool MayHide(CrashFrame frame, bool byProgram = false) => Method(frame) is not { } method || StatementOperations.LacksCalled(method, expressions) || StatementOperations.MayHide(method, expressions, byProgram);

    private IReadOnlyList<ScopedOperation> Stopped(CrashFrame frame, CrashFrame? called)
    {
        bool shared = IsShared(frame, called);
        bool inStatement = !shared && (!frame.LacksMap || frame.Faulted || (called is null && stack.Stop != CrashStop.Throw));
        if (inStatement && called is null)
        {
            return Statement(frame);
        }

        if (!_stops.TryGetValue((frame, called), out IReadOnlyList<ScopedOperation>? found))
        {
            found = inStatement ? InStatement(frame, called!) is [_, ..] made ? made : [.. Statement(frame), .. LeftOut(frame, called!)]
                : shared ? Stops(frame, called) is [_, ..] stops ? stops : Method(frame) ?? []
                : MayHide(frame) ? []
                : Stops(frame, called);
            _stops.Add((frame, called), found);
        }

        return found;
    }

    // The call of a statement that a frame stopped at, after the calls whose code it is in, where the machine code tells it from
    // the others of the method called. Of instantiations that this does not tell apart, one each. Empty when it says nothing.
    private List<ScopedOperation> InStatement(CrashFrame frame, CrashFrame called)
    {
        if (frame.AmongCalls is not (var position, var count))
        {
            return [];
        }

        IReadOnlyList<ScopedOperation> statement = Statement(frame);
        ILookup<bool, ScopedOperation> calls = statement.Where(static o => o.Scope.Flow.CallAt(o.Index) is not null).ToLookup(o => o.Scope.Flow.CallAt(o.Index)!.Method.Is(called.Method));
        if (calls[true].ToArray() is not [var first, ..] made)
        {
            return [];
        }

        // A method that ends with a call can leave the stack before it, and the one called is then not the one that the frame names.
        if (frame.Native!.Target(frame.Stop) is { Method: not null } target ? !origins.IsMethod(target, first.Call!.Method, first.Scope) : calls[false].Any(o => MayEndWith(o, called)))
        {
            return [];
        }

        if (made.Length == count)
        {
            return frame.IsOptimized && (StatementOperations.MayLack(statement) || LeftOut(frame, called).Count > 0) ? [] : [.. Within(made[position]).Reverse()];
        }

        // Each instantiation of a generic method has a token of its own in the code of a method, and a place of its own.
        return frame.IsOptimized ? [] : [.. made.GroupBy(static o => o.Operation.Operand).Where(g => g.Count() == count).Select(g => g.ElementAt(position))];
    }

    private static IEnumerable<ScopedOperation> Within(ScopedOperation operation)
    {
        yield return operation;
        for (CodeScope at = operation.Scope; at.Caller is { } caller; at = caller)
        {
            yield return new ScopedOperation(caller, at.CalledAt);
        }
    }

    private bool MayEndWith(ScopedOperation operation, CrashFrame called) => expressions.Enter(operation.Scope, operation.Scope.Flow.CallAt(operation.Index)!) is not { Flow: var flow }
        || Enumerable.Range(0, flow.Method.Operations.Count).Any(i => flow.CallAt(i)?.Method.Is(called.Method) == true);

    // The calls outside the statement that a frame stopped in which it can have stopped at all the same, each after the calls
    // whose code it is in.
    private List<ScopedOperation> LeftOut(CrashFrame frame, CrashFrame called)
    {
        if (frame is not { IsOptimized: true, Stopped: (var start, var end) })
        {
            return [];
        }

        List<ScopedOperation> outside = [.. Stops(frame, called).Where(o => Within(o).Last().Index is var at && (at < start || at >= end))];
        List<ScopedOperation> found = [.. outside.Where(o => MayStopAt(frame, called, Within(o).Last().Index))];

        // The statement has no call of the method, so that the map is wrong about the code there. The compiler can also have made
        // a second copy of another statement, which the map gives to whatever comes before it.
        return found.Count > 0 && CallsTo(called, Statement(frame)) is [] ? outside : found;
    }

    // Whether the map can give the call at an operation to another statement. Of what the compiler takes out of a loop, only the
    // question for an object's type calls a method that needs the object.
    private static bool MayStopAt(CrashFrame frame, CrashFrame called, int operation) =>
        frame.IsLeftOut(operation) || (called.Method is { Name: "GetType", Type.Name: "System.Object" } && frame.IsBeforeLoopOf(operation));

    private List<ScopedOperation> Stops(CrashFrame frame, CrashFrame? called)
    {
        // Above the frame of a method can be a handler of its own, which no call of it reaches.
        if ((called is not null && called.Method.MethodDesc == frame.Method.MethodDesc) || Method(frame) is not { } method)
        {
            return [];
        }

        List<ScopedOperation> found = [];
        Stack<ScopedOperation> within = [];
        foreach (ScopedOperation operation in method)
        {
            while (within.TryPeek(out ScopedOperation outer) && operation.Scope.Caller != outer.Scope)
            {
                within.Pop();
            }

            ILCall? call = operation.Scope.Flow.CallAt(operation.Index);
            if (called is null ? operation.Code == OpCodes.Throw : call is not null && IsCallTo(call, called))
            {
                found.AddRange(within.Reverse().Append(operation).Except(found));
            }

            if (call is not null)
            {
                within.Push(operation);
            }
        }

        return found;
    }

    /// <summary>The calls in the statement that the frame at a position called or threw from, in the order they run.</summary>
    public IEnumerable<(ScopedOperation Operation, ILCall Call)> Calls(int frame) => Calls(Stopped(frame));

    private static IEnumerable<(ScopedOperation Operation, ILCall Call)> Calls(IReadOnlyList<ScopedOperation> operations) =>
        operations.Select(static o => (Operation: o, Call: o.Scope.Flow.CallAt(o.Index)!)).Where(static c => c.Call is not null);

    /// <summary>
    /// Where the native code got what it passed as an argument of the call that the frame at a position stopped at; null when
    /// that call is not to the method of the next frame, or the code does not tell.
    /// </summary>
    public NativeValue? Given(int frame, ScopedOperation made, ILExpression passed) => stack[frame] is { } caller && stack[frame - 1] is { } called && made.Call is { } call && call.Method.Is(called.Method)
        ? Native(caller, called, (made, call), call.Arguments.IndexOf(passed)) : null;

    /// <summary>
    /// The expression that the caller of a frame passed as one of its arguments, counting <c>this</c>; null when the caller's
    /// code is not read, or more than one call may have made it.
    /// </summary>
    public PassedValue? Passed(int frame, int argument)
    {
        // What a frame got is asked for again with each of those that it leads to.
        if (!_passed.TryGetValue((frame, argument, expressions.IsNow), out PassedValue? passed))
        {
            passed = FindPassed(frame, argument);
            _passed[(frame, argument, expressions.IsNow)] = passed;
        }

        return passed;
    }

    private static string Sh17(NativeValue? v, int d) => v is null ? "-" : d > 5 ? ".." : $"{v.Kind}({v.Now:x} r{v.Register} +{v.Displacement:x} {(v.Slot is null ? "" : "slot")} {v.Target?.Method?.Name} {(v.Base is null ? "" : Sh17(v.Base, d + 1))}{(v.Index is null ? "" : " idx")}{string.Join(" | ", v.Choices.Select(q => Sh17(q, d + 1)))})";

    private PassedValue? FindPassed(int frame, int argument)
    {
        int at = stack.CallerOf(frame);
        if (Environment.GetEnvironmentVariable("DMDBG17") is { } o17 && stack.Frames.Any(f => f.Method.Type.Name?.Contains(o17) == true))
        {
            var f17 = stack.Frames[frame]; var c17 = stack[at];
            Console.Error.WriteLine($"passed arg{argument} of frame {frame} {f17.Method.Name} by {at} {c17?.Method.Type.Name}.{c17?.Method.Name} now {expressions.IsNow} optimized {c17?.IsOptimized} lacks {c17?.LacksMap} statement {c17?.Statement} stopped {c17?.Stopped} at {c17?.Stop} of {c17?.Native?.Instructions.Count}");
            if (c17 is not null)
            {
                for (int i = Math.Max(0, c17.Stop - 12); c17.Native is not null && i < Math.Min(c17.Stop + 3, c17.Native.Instructions.Count); i++) Console.Error.WriteLine($"  {(i == c17.Stop ? ">" : " ")} {c17.Native.Instructions[i].IP:x} {c17.Native.Instructions[i]}");
                var m17 = Made(c17, f17, argument);
                Console.Error.WriteLine($"  made {(m17 is { } q17 ? $"{q17.Call.Method.Name}@{q17.Call.At}" : "none")} gone {IsGone(c17, f17)} called {origins.Called(c17)?.Name}");
                if (m17 is { } z17) Console.Error.WriteLine($"  match {Match(c17, f17, z17, argument)} another {MayRunAnother(c17, f17, z17)} hidden {MayComeFromHidden(c17, f17, z17.Operation)} native {Sh17(Native(c17, f17, z17, argument), 0)} read {(Expression(z17.Call, f17, argument) is { } e17 ? expressions.Read(z17.Operation.Place(e17)) : default)}");
            }
        }

        CrashFrame called = stack.Frames[frame];
        return stack[at] is { } caller && Made(caller, called, argument) is (var operation, var call) one && Expression(call, called, argument) is { } expression && IsPassed(one) && !MayBePassedOn(one)
            ? new PassedValue(operation.Place(expression), at, Native(caller, called, one, argument))
            : null;

        // That a delegate and the method of the frame got the same object says that the delegate runs that method, and not that both got null.
        bool IsPassed((ScopedOperation Operation, ILCall Call) by) => Match(caller, called, by, argument) switch
        {
            Agreement.Agrees when !by.Call.Method.CallsDelegate || Native(caller, called, by, argument)?.Now is not (null or 0) => true,
            var match => !MayRunAnother(caller, called, by) && (match == Agreement.Agrees || !MayComeFromHidden(caller, called, by.Operation)),
        };

        // The same object is what the caller passed, also when a run in between passed it on; two nulls need not be the same one.
        bool MayBePassedOn((ScopedOperation Operation, ILCall Call) by) => expressions.MayPassOn(by.Operation.Scope, by.Call, called.Method, argument)
            && !(Got(called, argument) is > 0 and var got && Native(caller, called, by, argument)?.Now == got);
    }

    /// <summary>
    /// What an argument of a frame is, by its caller: what the caller's native code passed, when it still has that somewhere, or
    /// else what the expression has that it passed; and <c>this</c> of a method that a delegate runs, by what the delegate keeps.
    /// </summary>
    /// <param name="frame">The frame.</param>
    /// <param name="argument">The argument, counting <c>this</c>.</param>
    /// <param name="read">Reads an expression of the caller.</param>
    public DumpValue Read(CrashFrame frame, int argument, Func<CodePlace, DumpValue> read)
    {
        int at = stack.Frames.Index().Where(f => ReferenceEquals(f.Item, frame)).Select(static f => f.Index).DefaultIfEmpty(-1).First();
        return at < 0 ? DumpValue.Unknown
            : Passed(at, argument) is not { } passed ? argument == 0 && Kept(at) is { } kept ? DumpValue.Reference(kept) : DumpValue.Unknown
            : (passed.Native?.Now ?? (expressions.IsOneValue(passed.Place) ? passed.Native?.OnShownWays : null)) is { } now && frame.Argument(argument, now) is { Kind: not DumpValueKind.Unknown } value ? value
            : read(passed.Place);
    }

    private ulong? Kept(int frame)
    {
        if (!_kept.TryGetValue((frame, expressions.IsNow), out ulong? kept))
        {
            _kept[(frame, expressions.IsNow)] = kept = FindKept(frame);
        }

        return kept;
    }

    // The object that a delegate keeps by which the caller of a frame ran its method; null when none did, or it is not known.
    private ulong? FindKept(int frame) => stack.Frames[frame] is { Flow.Method.Member.IsStatic: false } called && stack[stack.CallerOf(frame)] is { } caller
        && Made(caller, called, 0) is (var operation, var call) && IsThroughDelegate(call, called) && !MayComeFromHidden(caller, called, operation)
            && !expressions.MayPassOn(operation.Scope, call, called.Method, argument: 0)
            ? expressions.KeptFor(operation.Scope, call, called.Method) : null;

    // The call in the caller's code that ran the method of a frame; null when more than one may have.
    private (ScopedOperation Operation, ILCall Call)? Made(CrashFrame caller, CrashFrame called, int argument)
    {
        List<(ScopedOperation Operation, ILCall Call)> made = CallsTo(called, InStatement(caller, called) is [_, ..] told ? told : [.. Statement(caller), .. LeftOut(caller, called)]);
        if (IsGone(caller, called) || made.TrueForAll(c => expressions.Runs(c.Operation.Scope, c.Call, called.Method) == false))
        {
            // A method that ends with a call can leave the stack before it, and the compiler of the library puts short ones into others.
            made = CallsTo(called, caller.LacksMap ? Stopped(caller, called) : StatementOperations.WithCalled(caller, expressions));
        }

        // A method that calls its own base with the same arguments passes the same.
        List<(ScopedOperation Operation, ILCall Call)> reaching = [.. made.Where(c => Reaches(caller, called, c))];
        made = made.Count > 1 && made.TrueForAll(c => PassesSame(c, made[0])) ? [made[0]]
            : reaching is [var last] ? [made.Find(c => c.Operation == last.Operation || (Within(last.Operation).Contains(c.Operation) && PassesSame(c, last)))]
            : reaching;

        if (Environment.GetEnvironmentVariable("DMDBG6") is { } o6 && $"{caller.Method.Type.Name}.{caller.Method.Name}".EndsWith(o6)) { Console.Error.WriteLine($"passed {argument} of {called.Method.Name} type {called.Method.Type.Name} statement {caller.Statement} stopped {caller.Stopped} made {made.Count}"); foreach (var o in Stops(caller, called)) { var at9 = Within(o).Last().Index; Console.Error.WriteLine($"   stop {o.Scope.Flow.Method.Member.Name}@{o.Index} at {at9} leftout {caller.IsLeftOut(at9)} loop {caller.IsBeforeLoopOf(at9)}"); } foreach (var c in made) { Console.Error.WriteLine($"   {c.Operation.Scope.Flow.Method.Member.Name}@{c.Call.At} scope {c.Operation.Scope.CalledAt} match {(Expression(c.Call, called, 0) is { } e2 && Native(caller, called, c, 0) is { } n2 ? origins.Match(c.Operation.Place(e2), n2) : null)}"); } }
        if (caller.IsOptimized || made is not [var only] || !only.Call.Method.Is(called.Method))
        {
            // Of several calls that can be to the method, one that passes what the code did not is not the one. Neither is the
            // only one through a delegate or an interface: the compiler can have put another method there, which calls this one.
            made = [.. made.Where(c => Passes(caller, called, c))];
        }

        // What the code passes can be sure to come from where one of them has it, and not say it of the others.
        if (made.Count > 1 && made.Where(c => Match(caller, called, c, argument) == Agreement.Agrees).ToList() is [var sure])
        {
            made = [sure];
        }

        return made is [var one] ? one : null;

        bool PassesSame((ScopedOperation, ILCall) first, (ScopedOperation, ILCall) second) => Given(first) is { } one && Given(second) is { } other && one.Is(other);

        CodePlace? Given((ScopedOperation Operation, ILCall Call) by) => Expression(by.Call, called, argument) is { } given ? expressions.Simplify(by.Operation.Place(given)) : null;
    }

    private static List<(ScopedOperation Operation, ILCall Call)> CallsTo(CrashFrame called, IReadOnlyList<ScopedOperation> operations) =>
        [.. Calls(operations).Where(c => IsCallTo(c.Call, called)).DistinctBy(static c => (c.Operation.Scope, c.Call.At))];

    // Whether everything the caller's native code left in the registers of the call can be what the IL's call passes.
    private bool Passes(CrashFrame caller, CrashFrame called, (ScopedOperation Operation, ILCall Call) made) =>
        called.Flow is not { Method.ArgumentCount: var count } || Enumerable.Range(0, count).All(i => Match(caller, called, made, i) != Agreement.Contradicts);

    private Agreement Match(CrashFrame caller, CrashFrame called, (ScopedOperation Operation, ILCall Call) made, int argument) =>
        Native(caller, called, made, argument) is not { } native || Expression(made.Call, called, argument) is not { } expression ? Agreement.Unknown
            : native.Now is { } now && Got(called, argument) is { } got && (got == 0) != (now == 0) ? Agreement.Contradicts
            : origins.Match(made.Operation.Place(expression), native, made.Call.At);

    // The object that a method got as an argument, when its frame still has what came in the register.
    private static ulong? Got(CrashFrame called, int argument) => called.Flow is { } flow && OriginMatcher.Register(new CodeScope(called, flow), argument) is { } register
        && called.Passed(register, new ILArgument(0, argument)) is { Kind: DumpValueKind.Reference, Bits: var got } ? got : null;

    // Whether a method that is not known may have made the call that seems to reach a frame's, and with something else: one of
    // the object, whose code the compiler put into the caller's, or the one of a delegate, which can also end with that call and
    // leave the stack before it.
    private bool MayRunAnother(CrashFrame caller, CrashFrame called, (ScopedOperation Operation, ILCall Call) made) => made.Call.ByObject
        && (made.Call.Method.CallsDelegate || (caller.IsOptimized && expressions.MayOverride(made.Call.Method))) && expressions.Runs(made.Operation.Scope, made.Call, called.Method) is null;

    // Whether the method that the native code of a frame called is not the one that runs above it, but one that ended with a
    // call of that and left the stack before it.
    private bool IsGone(CrashFrame caller, CrashFrame called) => origins.Called(caller) is { } first && !IsSame(first, called);

    // An object's class can have a method of its own in place of the one that the code names.
    private static bool IsSame(ClrMethod first, CrashFrame second) => (first.MetadataToken == second.Method.MetadataToken && first.Type.Module.Address == second.Method.Type.Module.Address)
        || (ClrMapping.OwnName(first) is { } name && (second.Flow is { Method: var method } ? method.IsCalled(name) : ClrMapping.OwnName(second.Method) == name));

    // Whether a call can be the one that led to the method of a frame, by what the native code called.
    private bool Reaches(CrashFrame caller, CrashFrame called, (ScopedOperation Operation, ILCall Call) made) => expressions.Runs(made.Operation.Scope, made.Call, called.Method) != false
        && (origins.Called(caller) is not { } first || IsSame(first, called)
            || Within(made.Operation).Skip(1).Any(o => expressions.Runs(o.Scope, o.Scope.Flow.CallAt(o.Index)!, first) != false));

    /// <summary>Whether the call that the frame at a position stopped at can be of a method whose code is not known, and not of the operation that seems to make it.</summary>
    public bool MayComeFromHidden(int frame, ScopedOperation made) => stack[frame] is { } caller && stack[frame - 1] is { } called && MayComeFromHidden(caller, called, made);

    // Whether a method that is not read, whose code the compiler put into the caller's, can have made the call that a frame
    // stopped at, and not the one that is known: one that does not run with what that call returned. The compiler can have put
    // the method called there as well, which then ran without a frame, and led to another run of it. One of .NET's own comes
    // back to the program only by a delegate, or by an object of the program.
    private bool MayComeFromHidden(CrashFrame caller, CrashFrame called, ScopedOperation made)
    {
        ScopedOperation[] known = [.. Within(made).Reverse()];
        bool isProgram = CrashStack.IsProgram(called);
        return caller is { IsOptimized: true, Stopped: (var start, var end) }
            && StatementOperations.MayHide([.. (Method(caller) ?? []).Where(o => MayStop(o, [.. Within(o).Reverse()]))], expressions);

        bool MayStop(ScopedOperation operation, ScopedOperation[] within) => within[0].Index is var at && ((at >= start && at < end) || MayStopAt(caller, called, at)) && !IsAfter(within)
            && (isProgram || within.Length <= known.Length || Shared(within) < known.Length || (operation.Scope.Flow.CallAt(operation.Index) is { } call && expressions.MayCallProgram(call)));

        bool IsAfter(ScopedOperation[] within)
        {
            int same = Shared(within);
            return (same == known.Length && same == within.Length) || (same == known.Length - 1 && same < within.Length && within[same] is var next && next.Scope.Flow.CallAt(next.Index)?.NeedsCall(made.Index) == true);
        }

        int Shared(ScopedOperation[] within) => within.Zip(known).TakeWhile(static p => p.First.Index == p.Second.Index).Count();
    }

    private NativeValue? Native(CrashFrame caller, CrashFrame called, (ScopedOperation Operation, ILCall Call) made, int argument)
    {
        if (caller is not { NativeFlow: { } flow, Native: { } native, Stop: var stop } || called.Flow is not { } method || OriginMatcher.Register(new CodeScope(called, method), argument) is not { } register)
        {
            return null;
        }

        // The caller passed these to the method that left the stack, or can have where the dump does not tell which one it called.
        if (IsGone(caller, called) || (made.Operation.Scope.Caller is not null && origins.Called(caller) is null))
        {
            return null;
        }

        // A delegate comes before the arguments, and the runtime moves them down for a static method; not where the compiler
        // found which method that is, and calls it itself.
        return IsThroughDelegate(made.Call, called) && method.Method.Member.IsStatic && native.Target(stop) is not { Method: not null }
            ? native.Argument(argument + 1) is { } moved ? flow.Register(moved, stop) : null
            : flow.Register(register, stop);
    }

    // What a delegate is called on is the delegate: its method gets the object the delegate keeps, or none when it is static.
    private static ILExpression? Expression(ILCall call, CrashFrame called, int argument) => !IsThroughDelegate(call, called) ? call.Argument(argument)
        : called.Flow!.Method.Member.IsStatic ? call.Argument(argument + 1)
        : argument == 0 ? null
        : call.Argument(argument);

    private static bool IsCallTo(ILCall call, CrashFrame frame) =>
        call.Method.Is(frame.Method)
        || (call.ByObject && call.Method.IsVirtual && frame.Flow is { Method: var method } && method.Member.Parameters.Length == call.Method.Parameters.Length && method.IsCalled(call.Method.Name))
        || IsThroughDelegate(call, frame);

    private static bool IsThroughDelegate(ILCall call, CrashFrame frame) => call is { ByObject: true, Method.CallsDelegate: true } && !call.Method.Is(frame.Method)
        && frame.Flow?.Method.Member is { } member && call.Method.Parameters.Length == member.Parameters.Length;
}
