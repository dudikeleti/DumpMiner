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

    public CodePlace Place(ILExpression expression) => new(Scope, expression);
}

/// <summary>Lists the operations that the native code of a statement can hold, in the order they run.</summary>
internal static class StatementOperations
{
    // The compiler puts no longer method into its caller, and stops after a few calls into one another.
    private const int MaxInlinedOperations = 250;
    private const int MaxInlinedDepth = 4;
    private const int MaxOperations = 4000;

    /// <summary>The operations of the statement a frame stopped in, with those of the methods the compiler may have put there.</summary>
    public static IReadOnlyList<ScopedOperation> Of(CrashFrame frame, ExpressionReader expressions) => Of(frame, expressions, frame.IsOptimized ? MaxInlinedDepth : 0);

    /// <summary>The operations of the statement a frame stopped in, with those of the methods it calls, wherever their code is.</summary>
    public static IReadOnlyList<ScopedOperation> WithCalled(CrashFrame frame, ExpressionReader expressions) => Of(frame, expressions, MaxInlinedDepth);

    private static List<ScopedOperation> Of(CrashFrame frame, ExpressionReader expressions, int depth)
    {
        List<ScopedOperation> found = [];
        if (frame is { Flow: { } flow, Statement: (var start, var end) })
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

    /// <summary>
    /// Whether the native code can hold a method that is not among the operations listed of it: one that a call reaches by an
    /// object whose type the code does not tell, which the compiler can have learned while the program ran.
    /// </summary>
    public static bool MayHide(IReadOnlyList<ScopedOperation> operations, ExpressionReader expressions) =>
        // The end of a foreach disposes a struct, which has no object that decides what runs.
        operations.Any(o => o.Scope.Flow.CallAt(o.Index) is { ByObject: true, Method: { IsVirtual: true, Name: var name } } call && !(name == "Dispose" && call.Arguments is [ILAddress])
            && expressions.Enter(o.Scope, call) is null);

    private static void Add(CodeScope scope, int start, int end, int depth, ExpressionReader expressions, List<ScopedOperation> found)
    {
        for (int i = start; i < end && found.Count < MaxOperations; i++)
        {
            if (scope.Flow.Method.Operations[i].Code is null)
            {
                continue;
            }

            found.Add(new ScopedOperation(scope, i));
            if (depth > 0 && scope.Flow.CallAt(i) is { } call && MayInline(call.Method) && expressions.Enter(scope, call) is { } callee
                && callee.Flow.Method.Operations.Count <= MaxInlinedOperations)
            {
                Add(callee, 0, callee.Flow.Method.Operations.Count, depth - 1, expressions, found);
            }
        }
    }

    private static bool MayInline(CodeMember method) => method.Definition is not (_, { } reader, { Kind: HandleKind.MethodDefinition } handle)
        || (reader.GetMethodDefinition((MethodDefinitionHandle)handle).ImplAttributes & MethodImplAttributes.NoInlining) == 0;
}
