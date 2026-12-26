// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;

namespace DumpMiner.CrashContract;

/// <summary>The names of methods as their source has them, where the compiler moves code to methods of its own.</summary>
public static partial class SourceMethod
{
    /// <summary>The innermost method of <paramref name="program"/> on the stack of an exception, by the runtime's own stack trace; null when it has none.</summary>
    public static string? ThrowerOf(Exception exception, Assembly program) => new StackTrace(exception).GetFrames()
        .Select(static f => DiagnosticMethodInfo.Create(f))
        .Where(m => m is not null && new AssemblyName(m.DeclaringAssemblyName).Name == program.GetName().Name)
        .Select(static m => Of(m!.DeclaringTypeName!, m.Name))
        .FirstOrDefault();

    /// <summary>
    /// The method whose source holds the code of a method: for a lambda, a local function, an iterator or an async method,
    /// the one it is written in. As <c>Namespace.Type.Method</c>, without type arguments.
    /// </summary>
    public static string Of(string type, string method)
    {
        string name = WithoutTypeArguments($"{type}.{method}");
        Match generated = Generated().Match(name);
        return generated.Success ? $"{generated.Groups["type"].Value}.{generated.Groups["method"].Value}" : name;
    }

    /// <summary>A name of a type or one of its members without the type arguments, and without their number.</summary>
    public static string WithoutTypeArguments(string name) => TypeArguments().Replace(name, string.Empty);

    // Type+<Method>d__1.MoveNext, Type+<>c.<Method>b__1_0, Type+<>c__DisplayClass1_0.<Method>b__0, Type.<Method>g__Local|1_0
    [GeneratedRegex(@"^(?<type>.+?)(\+<>c\w*)?[.+]<(?<method>[\w.]+)>[a-z]__.*$")]
    private static partial Regex Generated();

    [GeneratedRegex(@"`\d+|(?<=\w)<[A-Z]\w*(, [A-Z]\w*)*>(?=\.|$)")]
    private static partial Regex TypeArguments();
}
