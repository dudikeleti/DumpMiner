// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using DumpMiner.Analysis;
using DumpMiner.Rules;

namespace DumpMiner.Code;

/// <summary>
/// A run of a method that expressions are read in: a frame of the stack, a method that is still to run on objects of the
/// dump, or a method that one of these calls and whose arguments are then the caller's expressions.
/// </summary>
internal sealed class CodeScope
{
    private readonly ImmutableArray<CodePlace?> _arguments = [];
    private readonly ImmutableArray<ulong> _given = [];
    private readonly CrashFrame? _frame;

    /// <summary>The run a frame of the stack stands for.</summary>
    public CodeScope(CrashFrame frame, ILFlow flow)
    {
        _frame = frame;
        Flow = flow;
    }

    /// <summary>Any run of a method, for expressions that are written and not evaluated.</summary>
    public CodeScope(ILFlow flow) => Flow = flow;

    /// <summary>A run of a method that has not started, such as a callback's, as far as what it will get is known.</summary>
    /// <param name="flow">The method.</param>
    /// <param name="given">The objects it gets as its arguments, <c>this</c> first, by address.</param>
    public CodeScope(ILFlow flow, ImmutableArray<ulong> given)
    {
        Flow = flow;
        _given = given;
    }

    /// <summary>The run of a method that code in <paramref name="caller"/> starts.</summary>
    /// <param name="caller">Where the call is.</param>
    /// <param name="calledAt">The position of the call there.</param>
    /// <param name="flow">The method called.</param>
    /// <param name="arguments">What it is called with, <c>this</c> first; null for the object a constructor makes.</param>
    public CodeScope(CodeScope caller, int calledAt, ILFlow flow, ImmutableArray<CodePlace?> arguments)
    {
        _frame = caller._frame;
        Flow = flow;
        Caller = caller;
        CalledAt = calledAt;
        Depth = caller.Depth + 1;
        _arguments = arguments;
    }

    /// <summary>The object that a run which has not started gets as an argument; null for any other run, and for an argument it does not get.</summary>
    public ulong? Given(int argument) => Caller is null && argument < _given.Length ? _given[argument] : null;

    /// <summary>Whether the method is read for a frame of a stack.</summary>
    public bool HasFrame => _frame is not null;

    /// <summary>The frame of the stack, or for a method called, the frame that calls it.</summary>
    public CrashFrame Frame => _frame ?? throw new InvalidOperationException("The method is read for no frame of a stack.");

    public ILFlow Flow { get; }

    /// <summary>Where the method is called from; null for a frame of the stack, and for a method that is still to run.</summary>
    public CodeScope? Caller { get; }

    /// <summary>The position of the call in the caller's code; -1 without a caller.</summary>
    public int CalledAt { get; } = -1;

    /// <summary>How many calls lead to it from the frame of the stack.</summary>
    public int Depth { get; }

    /// <summary>Whether the method is the program's own.</summary>
    public bool IsProgram => RuleSupport.IsProgramFrame(Flow.Method.Member.ToString(), ClrMapping.FileName(Flow.Method.Module.Name));

    /// <summary>Whether it is a run of the method, or a run of the method leads to it.</summary>
    public bool IsIn(ILMethod method) => ReferenceEquals(Flow.Method, method) || Caller?.IsIn(method) == true;

    /// <summary>Whether both stand for the same run: that of one frame, or the one that one call of the same run starts.</summary>
    public bool Is(CodeScope other) => ReferenceEquals(this, other)
        || (_frame is not null && ReferenceEquals(_frame, other._frame) && ReferenceEquals(Flow, other.Flow) && CalledAt == other.CalledAt
            && (Caller is null ? other.Caller is null : other.Caller is { } caller && Caller.Is(caller)));

    /// <summary>What the caller passes as an argument, counting <c>this</c>; null in a frame of the stack and for a new object.</summary>
    public CodePlace? Passed(int argument) => argument < _arguments.Length ? _arguments[argument] : null;
}

/// <summary>An expression and the run of the method it is read in.</summary>
internal readonly record struct CodePlace(CodeScope Scope, ILExpression Expression)
{
    /// <summary>Whether the expression is the object that the method runs on.</summary>
    public bool IsThis => Expression is ILArgument { Index: 0 } && !Scope.Flow.Method.Member.IsStatic;

    public CodePlace With(ILExpression expression) => this with { Expression = expression };

    /// <summary>
    /// Whether both read the same places in the same run, and the variables in them the values that the same operations wrote:
    /// the compiler uses one local variable for several values.
    /// </summary>
    public bool Is(CodePlace other) => Scope.Is(other.Scope) && ILExpression.Same(Expression, other.Expression)
        && Written().Zip(other.Written()).All(static v => v.First.SetEquals(v.Second));

    private IEnumerable<HashSet<int?>> Written()
    {
        ILFlow flow = Scope.Flow;
        return Expression.Variables.Select(v => flow.Values(v, Math.Max(v.At, 0)).Select(static w => w?.At).ToHashSet());
    }
}
