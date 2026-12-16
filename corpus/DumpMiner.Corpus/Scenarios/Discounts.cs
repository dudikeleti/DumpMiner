// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Linq.Expressions;
using System.Runtime.InteropServices;

namespace DumpMiner.Corpus.Scenarios.Discounts;

/// <summary>The delegates a discount engine keeps, one of each kind of method a delegate can call.</summary>
internal static class RuleBook
{
    /// <summary>An instance method of a generic class, on the rule.</summary>
    public static Delegate? Normalize;

    /// <summary>A multicast delegate: a lambda that captures nothing, an instance method and a static method.</summary>
    public static Delegate? Pipeline;

    /// <summary>An instance method of another class, on its object.</summary>
    public static Func<char, char>? Format;

    /// <summary>A lambda that captures a local variable.</summary>
    public static Func<int, int>? ByLocal;

    /// <summary>A lambda that captures a field of the rule.</summary>
    public static Func<int, int>? ByField;

    /// <summary>A lambda that captures a local variable and a field of the rule.</summary>
    public static Func<int, int>? ByFieldAndLocal;

    /// <summary>A static extension method bound to its first argument, the sequence it extends.</summary>
    public static Func<int, IEnumerable<int>>? CountTo;

    /// <summary>An instance method with no object bound: each call passes the object first.</summary>
    public static Func<CodeFormatter, char, char>? FormatAny;

    /// <summary>A virtual method with no object bound: each call passes the object first, and the call is virtual.</summary>
    public static Func<CodeFormatter, char, char>? FormatAnyVirtual;

    /// <summary>A method emitted at run time: a compiled expression, bound to its closure, never called.</summary>
    public static Func<int, int>? Compiled;

    /// <summary>A compiled expression like <see cref="Compiled"/>, called once.</summary>
    public static Func<int, int>? CompiledAndCalled;

    /// <summary>A native function: a delegate made for a function pointer, which calls it through a stub.</summary>
    public static Transform? Native;

    /// <summary>The function pointer <see cref="Native"/> was made for.</summary>
    public static nint NativeFunction;
}

/// <summary>A delegate type the runtime can make for a native function.</summary>
internal delegate int Transform(int value);

/// <summary>A discount rule of a generic class, whose methods and lambdas the rule book's delegates call.</summary>
internal sealed class PriceRule<TCode, TValue>
{
    private readonly int _multiplier = 100;

    public unsafe void Register()
    {
        RuleBook.Normalize = new Func<TCode, TCode>(Normalize);

        Func<TValue, TValue> pipeline = static value => value;
        pipeline += Adjust;
        pipeline += Round;
        RuleBook.Pipeline = pipeline;

        RuleBook.Format = new CodeFormatter().Format;
        RuleBook.ByField = i => i * _multiplier;
        RegisterScales(5);

        IEnumerable<int> allNumbers = Enumerable.Range(1, int.MaxValue);
        RuleBook.CountTo = allNumbers.Take;

        RuleBook.FormatAny = (Func<CodeFormatter, char, char>)Delegate.CreateDelegate(
            typeof(Func<CodeFormatter, char, char>), typeof(CodeFormatter).GetMethod(nameof(CodeFormatter.Format))!);
        RuleBook.FormatAnyVirtual = (Func<CodeFormatter, char, char>)Delegate.CreateDelegate(
            typeof(Func<CodeFormatter, char, char>), typeof(CodeFormatter).GetMethod(nameof(CodeFormatter.Pad))!);

        RuleBook.NativeFunction = (nint)(delegate* unmanaged<int, int>)&NativeScale.Twice;
        RuleBook.Native = Marshal.GetDelegateForFunctionPointer<Transform>(RuleBook.NativeFunction);
    }

    private static TValue Round(TValue value) => value;

    // The lambdas here capture the local multiplier, so they share one closure.
    private void RegisterScales(int multiplier)
    {
        RuleBook.ByLocal = i => i * multiplier;
        RuleBook.ByFieldAndLocal = i => i * _multiplier * multiplier;

        Expression<Func<int, int>> scaled = i => i * multiplier;
        RuleBook.Compiled = scaled.Compile();
        RuleBook.CompiledAndCalled = scaled.Compile();
        _ = RuleBook.CompiledAndCalled(1);
    }

    private TCode Normalize(TCode code) => code;

    private TValue Adjust(TValue value) => value;
}

/// <summary>Another class, whose methods the rule book's delegates call.</summary>
internal class CodeFormatter
{
    private readonly char _blank = '_';

    public char Format(char c) => c == ' ' ? _blank : char.ToUpperInvariant(c);

    public virtual char Pad(char c) => c == ' ' ? _blank : c;
}

/// <summary>A formatter that pads nothing, which a call of the virtual <see cref="CodeFormatter.Pad"/> can reach.</summary>
internal sealed class PlainCodeFormatter : CodeFormatter
{
    public override char Pad(char c) => c;
}


/// <summary>A function native code can call, whose pointer stands for a native function.</summary>
internal static class NativeScale
{
    [UnmanagedCallersOnly]
    public static int Twice(int value) => value * 2;
}
