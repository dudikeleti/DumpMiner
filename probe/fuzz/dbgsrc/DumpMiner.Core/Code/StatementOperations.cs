// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using DumpMiner.Analysis;

namespace DumpMiner.Code;

/// <summary>One operation of the statement a frame stopped in, or of a method that the statement calls.</summary>
/// <param name="Scope">The run of the method it is in.</param>
/// <param name="Index">Its position there.</param>
internal readonly record struct ScopedOperation(CodeScope Scope, int Index)
{
    public ILOperation Operation => Scope.Flow.Method.Operations[Index];

    public OpCode Code => Operation.Code!.Value;

    public ImmutableArray<ILExpression> Inputs => Scope.Flow.Inputs(Index);

    /// <summary>Whether both are the same operation in the same run of its method.</summary>
    public bool Is(ScopedOperation other) => Index == other.Index && Scope.Is(other.Scope);

    /// <summary>Where the frame's own code has the operation, or calls the method that has it.</summary>
    public (ILFlow Flow, int Index) Outermost
    {
        get
        {
            (CodeScope scope, int index) = (Scope, Index);
            for (; scope.Caller is { } caller; scope = caller)
            {
                index = scope.CalledAt;
            }

            return (scope.Flow, index);
        }
    }

    /// <summary>
    /// Whether the map can give its code to the statement that the frame stopped in, though it is of another one. Optimized code
    /// can do it before a loop, or put a part of a statement that the map does not tell of after any other one.
    /// </summary>
    public bool IsMisplaced
    {
        get
        {
            bool isOpen = Scope.Flow.IsOfOpenStatement(Index);
            for (CodeScope scope = Scope; scope.Caller is { } caller; scope = caller)
            {
                isOpen |= caller.Flow.IsOfOpenStatement(scope.CalledAt);
            }

            (CrashFrame frame, int index) = (Scope.Frame, Outermost.Index);
            return (isOpen && !frame.IsCodeBefore(index)) || frame.IsLeftOut(index) || frame.IsBeforeLoopOf(index);
        }
    }

    /// <summary>Whether no way leads to both this operation and another one: they part in the innermost method that has or calls both.</summary>
    public bool IsBeside(ScopedOperation other)
    {
        for ((CodeScope? scope, int index) = (Scope, Index); scope is not null; (index, scope) = (scope.CalledAt, scope.Caller))
        {
            for ((CodeScope? at, int there) = (other.Scope, other.Index); at is not null; (there, at) = (at.CalledAt, at.Caller))
            {
                if (at.Is(scope))
                {
                    return index != there && !scope.Flow.Reaches(index, there) && !scope.Flow.Reaches(there, index);
                }
            }
        }

        return false;
    }

    public CodePlace Place(ILExpression expression) => new(Scope, expression);

    /// <summary>The call that the operation is; null when it is none.</summary>
    public ILCall? Call => Scope.Flow.CallAt(Index);

    /// <summary>Whether the operation calls a method, or is of the code that such a call runs.</summary>
    public bool IsOf(CodeMember method)
    {
        for ((CodeScope? scope, int index) = (Scope, Index); scope is not null; (index, scope) = (scope.CalledAt, scope.Caller))
        {
            if (scope.Flow.CallAt(index)?.Method.Is(method) == true)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether the operation is of the code that a call in an expression runs.</summary>
    public bool IsWithin(CodePlace called) => IsRunBy(called.Scope, CallOf(called).NeedsCall);

    /// <summary>Whether the operation is of the code that runs for the call which an expression is.</summary>
    public bool IsWithinCall(CodePlace called) => IsRunBy(called.Scope, at => at == CallOf(called).At);

    private static ILExpression CallOf(CodePlace called) => called.Expression is ILWritten { Call: var writer } ? writer : called.Expression;

    private bool IsRunBy(CodeScope from, Func<int, bool> isCall)
    {
        for (CodeScope scope = Scope; scope.Caller is { } caller; scope = caller)
        {
            if (caller.Is(from) && isCall(scope.CalledAt))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>Lists the operations that the native code of a statement can hold, in the order they run.</summary>
internal static class StatementOperations
{
    // The compiler puts no longer method into its caller, and stops after a few calls into one another.
    private const int MaxInlinedOperations = 250;
    private const int MaxInlinedDepth = 4;

    // It makes a variable of a buffer of up to this many bytes on the stack, and puts no method with a larger one into its caller.
    private const int MaxInlinedBuffer = 32;
    private const int MaxOperations = 4000;

    /// <summary>The operations of the statement a frame stopped in, with those of the methods the compiler may have put there.</summary>
    public static IReadOnlyList<ScopedOperation> Of(CrashFrame frame, ExpressionReader expressions) => Of(frame, expressions, frame.IsOptimized ? MaxInlinedDepth : 0);

    /// <summary>The operations of the statement a frame stopped in, with those of the methods it calls, wherever their code is.</summary>
    public static IReadOnlyList<ScopedOperation> WithCalled(CrashFrame frame, ExpressionReader expressions) => Of(frame, expressions, MaxInlinedDepth);

    private static List<ScopedOperation> Of(CrashFrame frame, ExpressionReader expressions, int depth)
    {
        List<ScopedOperation> found = [];
        if (frame is { Flow: { } flow, Stopped: (var start, var end) })
        {
            Add(new CodeScope(frame, flow), start, end, depth, expressions, found);
        }

        return found;
    }

    /// <summary>The operations of a frame's whole method, with those of the methods the compiler may have put there; null when its IL is not read.</summary>
    public static IReadOnlyList<ScopedOperation>? OfMethod(CrashFrame frame, ExpressionReader expressions)
    {
        if (frame.Flow is not { } flow)
        {
            return null;
        }

        List<ScopedOperation> found = [];
        Add(new CodeScope(frame, flow), 0, flow.Method.Operations.Count, frame.IsOptimized ? MaxInlinedDepth : 0, expressions, found);
        return found;
    }

    /// <summary>Whether there may be more operations in the methods called than were listed.</summary>
    public static bool MayLack(IReadOnlyList<ScopedOperation> operations) => operations.Count > MaxOperations - MaxInlinedOperations;

    /// <summary>
    /// Whether a method that the program calls is not listed, since there were too many before it: the compiler may have put it into
    /// the code. What the methods of .NET call in turn is not counted, as they give those what they have checked.
    /// </summary>
    /// <param name="operations">The operations.</param>
    /// <param name="expressions">Reads the methods called.</param>
    public static bool LacksCalled(IReadOnlyList<ScopedOperation> operations, ExpressionReader expressions)
    {
        if (!MayLack(operations) || !operations[0].Scope.Frame.IsOptimized)
        {
            return false;
        }

        HashSet<ScopedOperation> listed = [.. operations.Select(static o => o.Scope).Distinct().Where(static s => s.Caller is not null).Select(static s => new ScopedOperation(s.Caller!, s.CalledAt))];
        return operations.Any(o => o.Scope is { IsProgram: true, Depth: < MaxInlinedDepth } && o.Call is { Method.MayInline: true } call && !listed.Contains(o)
            && expressions.Enter(o.Scope, call) is { } called && MayInline(called));
    }

    /// <summary>
    /// Whether the native code can hold a method that is not among the operations listed of it: one that a call reaches by an
    /// object whose type the code does not tell, or by a delegate, which the compiler can have learned while the program ran, or
    /// one whose IL is not there to list, or another run of a method that calls itself. What the compiler could only guess, it
    /// checks in the code.
    /// </summary>
    /// <param name="operations">The operations.</param>
    /// <param name="expressions">Reads the methods called.</param>
    /// <param name="byProgram">Whether only the calls that the program's own code makes count, and those by which .NET's comes back to it.</param>
    public static bool MayHide(IReadOnlyList<ScopedOperation> operations, ExpressionReader expressions, bool byProgram = false)
    {
        if (Environment.GetEnvironmentVariable("DMDBG9") is { } shape && operations.Any(o => o.Outermost.Flow.Method.Member.Name == shape))
        {
            foreach (ScopedOperation o in operations) { if (MayHide1([o], expressions, byProgram)) { Console.Error.WriteLine($"  hide {o.Index} {o.Code} {o.Call?.Method} in {o.Scope.Flow.Method.Member.Name} outer {o.Outermost.Index} by {expressions.By18(o)}"); } }
        }

        return MayHide1(operations, expressions, byProgram);
    }

    private static bool MayHide1(IReadOnlyList<ScopedOperation> operations, ExpressionReader expressions, bool byProgram = false) =>
        // The end of a foreach disposes a struct, which has no object that decides what runs. What the framework calls with nothing
        // but its own values works.
        operations.Any(o => o.Scope.Flow.CallAt(o.Index) is { Method: { Name: var name } called } call && (!byProgram || o.Scope.IsProgram || expressions.MayCallProgram(call))
            && (call.IsOpen
                ? !(name == "Dispose" && call.Arguments is [ILAddress]) && !expressions.IsComparisonOfFramework(o.Scope, call) && !expressions.IsByValueOfFramework(o.Scope, call) && !expressions.IsOfEnumerator(o.Scope, call) && expressions.Enter(o.Scope, call) is null && !call.Arguments.All(a => expressions.IsOfFramework(o.Place(a)))
                    && (expressions.MayGuess(o.Scope, called) || !expressions.IsGuessed(o.Scope, call))
                : expressions.IsUnread(called) || expressions.IsAgain(o.Scope, call)));

    /// <summary>
    /// Whether the native code of a method can throw, itself or in a method that the compiler put there, or may for all that is
    /// known. The compiler puts none there that only throws.
    /// </summary>
    /// <param name="operations">The method's operations; null when they are not known.</param>
    /// <param name="expressions">Reads the methods called.</param>
    public static bool MayThrow(IReadOnlyList<ScopedOperation>? operations, ExpressionReader expressions) => operations is null || MayLack(operations)
        || operations.Any(static o => o.Code == OpCodes.Throw || o.Code == OpCodes.Rethrow ? o.Scope.Caller is null || o.Scope.Flow.Method.CanReturn : o.Scope.Depth >= MaxInlinedDepth && o.Call is { Method.MayInline: true })
        || MayHide(operations, expressions);

    private static bool MayInline(CodeScope called) => called.Flow.Method.Operations.Count <= MaxInlinedOperations && !TakesBuffer(called.Flow);

    private static bool TakesBuffer(ILFlow flow) => Enumerable.Range(0, flow.Method.Operations.Count).Any(i => flow.Method.Operations[i].Code == OpCodes.Localloc
        && !(flow.Inputs(i) is [ILConstant { Value: long and <= MaxInlinedBuffer } or ILConversion { Value: ILConstant { Value: long and <= MaxInlinedBuffer } }]));

    // Those of the calls that come first in a statement can be more than are listed: what the statement itself does is listed
    // whole, then what each call of it does, before what those call in turn.
    private static void Add(CodeScope scope, int start, int end, int depth, ExpressionReader expressions, List<ScopedOperation> found)
    {
        Dictionary<ScopedOperation, CodeScope> within = [];
        Queue<(CodeScope Scope, int Start, int End)> open = new([(scope, start, end)]);
        int count = end - start;
        while (open.TryDequeue(out (CodeScope Scope, int Start, int End) at))
        {
            for (int i = at.Start; i < at.End && at.Scope.Depth - scope.Depth < depth; i++)
            {
                if (at.Scope.Flow.CallAt(i) is { } call && call.Method.MayInline && expressions.Enter(at.Scope, call) is { } callee && MayInline(callee)
                    && callee.Flow.Method.Operations.Count is var length && count + length <= MaxOperations)
                {
                    count += length;
                    within.Add(new ScopedOperation(at.Scope, i), callee);
                    open.Enqueue((callee, 0, length));
                }
            }
        }

        List(scope, start, end);

        void List(CodeScope at, int from, int to)
        {
            for (int i = from; i < to; i++)
            {
                if (at.Flow.Method.Operations[i].Code is null)
                {
                    continue;
                }

                var operation = new ScopedOperation(at, i);
                found.Add(operation);
                if (within.TryGetValue(operation, out CodeScope? callee))
                {
                    List(callee, 0, callee.Flow.Method.Operations.Count);
                }
            }
        }
    }
}
