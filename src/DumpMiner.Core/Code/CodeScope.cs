// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace DumpMiner.Code;

/// <summary>
/// A run of a method that expressions are read in: a frame of the stack, or a method that one calls and whose arguments are
/// then the caller's expressions.
/// </summary>
internal sealed class CodeScope
{
    private readonly ImmutableArray<CodePlace?> _arguments = [];

    /// <summary>The run a frame of the stack stands for.</summary>
    public CodeScope(CrashFrame frame, ILFlow flow)
    {
        Frame = frame;
        Flow = flow;
    }

    /// <summary>The run of a method that code in <paramref name="caller"/> starts.</summary>
    /// <param name="caller">Where the call is.</param>
    /// <param name="flow">The method called.</param>
    /// <param name="arguments">What it is called with, <c>this</c> first; null for the object a constructor makes.</param>
    public CodeScope(CodeScope caller, ILFlow flow, ImmutableArray<CodePlace?> arguments)
    {
        Frame = caller.Frame;
        Flow = flow;
        Caller = caller;
        Depth = caller.Depth + 1;
        _arguments = arguments;
    }

    /// <summary>The frame of the stack, or for a method called, the frame that calls it.</summary>
    public CrashFrame Frame { get; }

    public ILFlow Flow { get; }

    /// <summary>Where the method is called from; null for a frame of the stack.</summary>
    public CodeScope? Caller { get; }

    /// <summary>How many calls lead to it from the frame of the stack.</summary>
    public int Depth { get; }

    /// <summary>Whether it is a run of the method, or a run of the method leads to it.</summary>
    public bool IsIn(ILMethod method) => ReferenceEquals(Flow.Method, method) || Caller?.IsIn(method) == true;

    /// <summary>What the caller passes as an argument, counting <c>this</c>; null in a frame of the stack and for a new object.</summary>
    public CodePlace? Passed(int argument) => argument < _arguments.Length ? _arguments[argument] : null;
}

/// <summary>An expression and the run of the method it is read in.</summary>
internal readonly record struct CodePlace(CodeScope Scope, ILExpression Expression)
{
    public CodePlace With(ILExpression expression) => this with { Expression = expression };

    /// <summary>Whether both read the same places in the same run.</summary>
    public bool Is(CodePlace other) => ReferenceEquals(Scope, other.Scope) && ILExpression.Same(Expression, other.Expression);
}
