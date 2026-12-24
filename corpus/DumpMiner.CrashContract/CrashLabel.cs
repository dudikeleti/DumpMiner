// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.CrashContract;

/// <summary>What a correct analysis says of one crash.</summary>
/// <param name="Exception">Full name of the exception's type.</param>
/// <param name="Method">
/// The program's method whose statement crashed, as <c>Namespace.Type.Method</c>: the innermost frame of the program's own code.
/// </param>
/// <param name="Value">What the crash found where a value should be.</param>
/// <param name="Sources">
/// Where the null or zero was, from the expression that the statement used back to where it came from: each held it.
/// Empty for a trap, whose exception says nothing about a value, so that a correct analysis names none.
/// </param>
public sealed record CrashLabel(string Exception, string Method, MissingValue Value, params IReadOnlyList<ValueSource> Sources)
{
    public const string NullReference = "System.NullReferenceException";
    public const string ArgumentNull = "System.ArgumentNullException";
    public const string DivideByZero = "System.DivideByZeroException";
    public const string InvalidOperation = "System.InvalidOperationException";
    public const string IndexOutOfRange = "System.IndexOutOfRangeException";

    /// <summary>
    /// The method that runs the statement when the compiler that makes native code puts <see cref="Method"/> inside its
    /// caller, so that the stack does not show it; null when it cannot.
    /// </summary>
    public string? InlinedInto { get; init; }

    public bool IsTrap => Sources.Count == 0;
}

/// <summary>What a crash found where a value should be.</summary>
public enum MissingValue
{
    Null,
    Zero,

    /// <summary>Nothing the exception tells of: a trap.</summary>
    None,
}

/// <summary>What held the null or the zero.</summary>
public enum SourceKind
{
    /// <summary>A field of an object or a struct, or the property it stands behind: <c>Namespace.Type.Name</c>.</summary>
    Field,

    /// <summary>A static field, or the static property it stands behind: <c>Namespace.Type.Name</c>.</summary>
    Static,

    /// <summary>An element of an array or a collection: what holds the collection, then the index, such as <c>Namespace.Basket.Items[2]</c>.</summary>
    Element,

    /// <summary>A parameter of a method, by its name.</summary>
    Argument,

    /// <summary>A local variable of a method, by its name.</summary>
    Local,

    /// <summary>A variable that a lambda or a local function captured, by its name.</summary>
    Captured,

    /// <summary>What a method returned: <c>Namespace.Type.Method</c>.</summary>
    Return,

    /// <summary>The <c>as</c> of an object of another type: the full name of the type asked for.</summary>
    Cast,
}

/// <summary>One place that held the null or the zero.</summary>
/// <param name="Kind">What it is.</param>
/// <param name="Name">Its name, as <see cref="SourceKind"/> says for each kind.</param>
/// <param name="Method">The method of a parameter or a local variable, as <c>Namespace.Type.Method</c>; null for the other kinds.</param>
public sealed record ValueSource(SourceKind Kind, string Name, string? Method = null)
{
    /// <summary>
    /// Whether an analysis must name this one to be right: the place that tells a reader what to look at. The others may
    /// be left out, as an optimized build leaves out a local variable.
    /// </summary>
    public bool Key { get; init; }

    /// <summary>Other correct ways to name the same place.</summary>
    public IReadOnlyList<ValueSource> OrAs { get; init; } = [];

    public static ValueSource Field(string name) => new(SourceKind.Field, name);

    public static ValueSource Static(string name) => new(SourceKind.Static, name);

    public static ValueSource Element(string name) => new(SourceKind.Element, name);

    public static ValueSource Argument(string name, string method) => new(SourceKind.Argument, name, method);

    public static ValueSource Local(string name, string method) => new(SourceKind.Local, name, method);

    public static ValueSource Captured(string name) => new(SourceKind.Captured, name);

    public static ValueSource Return(string method) => new(SourceKind.Return, method);

    public static ValueSource Cast(string type) => new(SourceKind.Cast, type);

    /// <summary>This source as the one an analysis must name.</summary>
    public ValueSource AsKey() => this with { Key = true };

    /// <summary>This source, which may as well be called <paramref name="others"/>.</summary>
    public ValueSource Or(params IReadOnlyList<ValueSource> others) => this with { OrAs = others };
}
