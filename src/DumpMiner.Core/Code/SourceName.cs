// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>Names methods as the source has them, where the compiler moved code to methods and types of its own.</summary>
internal static class SourceName
{
    /// <summary>
    /// The method whose source holds the code of a method, as <c>Namespace.Type.Method</c>: for a lambda, a local function,
    /// an iterator or an async method, the one that it is written in.
    /// </summary>
    public static string Of(CodeMember method) => Of(method.Type, method.Name);

    /// <inheritdoc cref="Of(CodeMember)"/>
    public static string Of(ClrMethod method) =>
        ClrMapping.IsNamed(method) ? Of(method.Type.DisplayName ?? "?", method.Name ?? "?") : ClrMapping.MethodName(method);

    /// <inheritdoc cref="Of(CodeMember)"/>
    /// <param name="type">The full name of the type that declares the method.</param>
    /// <param name="method">The method's name.</param>
    public static string Of(string type, string method)
    {
        string? written = WrittenIn(method);
        while (type.LastIndexOf('+') is > 0 and var nested && type[nested + 1] == '<')
        {
            // The object that holds the variables of a lambda says nothing of the method; the one that an iterator runs in does.
            written ??= WrittenIn(type[(nested + 1)..]);
            type = type[..nested];
        }

        return $"{type}.{written ?? method}";
    }

    // <Main>b__0, <Main>g__Local|0_1, <Main>d__3, and of a lambda that is itself such a method, <<Main>b__0>d.
    private static string? WrittenIn(string name)
    {
        while (name.StartsWith('<') && End(name) is > 1 and var end)
        {
            name = name[1..end];
            if (!name.StartsWith('<'))
            {
                // The dots of an explicit interface implementation become hyphens in the name of such a type.
                return name.Replace('-', '.');
            }
        }

        return null;
    }

    // Where the bracket that the name starts with closes.
    private static int End(string name)
    {
        int open = 0;
        for (int i = 0; i < name.Length; i++)
        {
            open += name[i] switch { '<' => 1, '>' => -1, _ => 0 };
            if (open == 0)
            {
                return i;
            }
        }

        return -1;
    }
}
