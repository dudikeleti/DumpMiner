// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Shapes;

/// <summary>Crash shapes of one kind. Each is a method of the set, with one statement that can crash.</summary>
public abstract class ShapeSet
{
    /// <summary>What keeps the method of a shape on the stack: the native compiler puts it in no caller.</summary>
    protected const MethodImplOptions OnTheStack = MethodImplOptions.NoInlining;

    private const string Namespace = "DumpMiner.CrashPrograms.Shapes.";

    public abstract IReadOnlyList<CrashShape> All { get; }

    /// <summary>The runtime used a null reference.</summary>
    protected CrashShape Null(string method, Action run, params IReadOnlyList<ValueSource> sources) =>
        New(method, CrashLabel.NullReference, MissingValue.Null, run, sources);

    /// <summary>A method rejected a null argument.</summary>
    protected CrashShape NullArgument(string method, Action run, params IReadOnlyList<ValueSource> sources) =>
        New(method, CrashLabel.ArgumentNull, MissingValue.Null, run, sources);

    /// <summary>A <c>T?</c> had no value.</summary>
    protected CrashShape NoValue(string method, Action run, params IReadOnlyList<ValueSource> sources) =>
        New(method, CrashLabel.InvalidOperation, MissingValue.Null, run, sources);

    /// <summary>A division by zero.</summary>
    protected CrashShape Zero(string method, Action run, params IReadOnlyList<ValueSource> sources) =>
        New(method, CrashLabel.DivideByZero, MissingValue.Zero, run, sources);

    /// <summary>An exception that tells of no missing value.</summary>
    protected CrashShape Trap(string method, string exception, Action run) => New(method, exception, MissingValue.None, run, []);

    // The names of the shapes' own types leave the namespace out; those of the library are whole.
    protected static ValueSource Field(string name) => ValueSource.Field(Full(name));

    protected static ValueSource Static(string name) => ValueSource.Static(Full(name));

    protected static ValueSource Element(string name) => ValueSource.Element(Full(name));

    protected static ValueSource Return(string method) => ValueSource.Return(Full(method));

    protected static ValueSource Cast(string type) => ValueSource.Cast(Full(type));

    protected static ValueSource Captured(string name) => ValueSource.Captured(name);

    /// <summary>A parameter of <paramref name="of"/>: the method of the shape when it is empty.</summary>
    protected static ValueSource Argument(string name, string of = "") => ValueSource.Argument(name, of);

    /// <summary>A parameter of a lambda, whose method has a name of the compiler's own.</summary>
    protected static ValueSource LambdaArgument(string name) => new(SourceKind.Argument, name);

    /// <summary>A local variable of <paramref name="of"/>: the method of the shape when it is empty.</summary>
    protected static ValueSource Local(string name, string of = "") => ValueSource.Local(name, of);

    private CrashShape New(string method, string exception, MissingValue value, Action run, IReadOnlyList<ValueSource> sources) =>
        new($"{GetType().Name}.{method}", exception, value, run, [.. sources.Select(s => Of(s, method))]);

    // Tells of which method a parameter or a local variable is. A bare name is a method of this set.
    private ValueSource Of(ValueSource source, string method) => source with
    {
        Method = source.Method switch
        {
            null => null,
            "" => Full($"{GetType().Name}.{method}"),
            var name when name.Contains('.') => Full(name),
            var name => Full($"{GetType().Name}.{name}"),
        },
        OrAs = [.. source.OrAs.Select(s => Of(s, method))],
    };

    private static string Full(string name) => name.StartsWith("System.", StringComparison.Ordinal) ? name : Namespace + name;
}
