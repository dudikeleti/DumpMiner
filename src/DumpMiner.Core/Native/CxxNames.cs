// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Native;

/// <summary>
/// Reads the type names Microsoft's C++ compiler writes into run-time type information, such as
/// <c>.?AVruntime_error@std@@</c> for <c>std::runtime_error</c>.
/// </summary>
internal static class CxxNames
{
    private static readonly Dictionary<string, string> BuiltIn = new(StringComparer.Ordinal)
    {
        ["C"] = "signed char",
        ["D"] = "char",
        ["E"] = "unsigned char",
        ["F"] = "short",
        ["G"] = "unsigned short",
        ["H"] = "int",
        ["I"] = "unsigned int",
        ["J"] = "long",
        ["K"] = "unsigned long",
        ["M"] = "float",
        ["N"] = "double",
        ["O"] = "long double",
        ["_J"] = "__int64",
        ["_K"] = "unsigned __int64",
        ["_N"] = "bool",
        ["_W"] = "wchar_t",
    };

    /// <summary>
    /// The type a decorated name names: a class, struct, union or enum with its namespaces (<c>std::runtime_error</c>), a
    /// built-in type (<c>int</c>), or a pointer to one (<c>const char *</c>). Any other name, as of a template, comes back
    /// as it was decorated.
    /// </summary>
    public static string Undecorate(string decorated)
    {
        if (!decorated.StartsWith(".?A", StringComparison.Ordinal) && decorated.StartsWith('.'))
        {
            return Type(decorated[1..]) ?? decorated;
        }

        return decorated.StartsWith(".?A", StringComparison.Ordinal) && Type(decorated[3..]) is { } type ? type : decorated;
    }

    // The type after the "." or ".?A" prefix: V class, U struct, T union, W4 enum, then the name and its enclosing scopes,
    // innermost first, each ended by "@", the whole ended by another "@".
    private static string? Type(string code)
    {
        if (BuiltIn.TryGetValue(code, out string? builtIn))
        {
            return builtIn;
        }

        // A 64-bit pointer: PEA to a type, PEB to a const one.
        if (code.Length > 3 && code.StartsWith("PE", StringComparison.Ordinal) && code[2] is 'A' or 'B' && Type(code[3..]) is { } pointee)
        {
            return code[2] == 'B' ? $"const {pointee} *" : $"{pointee} *";
        }

        string rest = code switch
        {
            ['V' or 'U' or 'T', .. var name] => name,
            ['W', '4', .. var name] => name,
            _ => string.Empty,
        };
        if (!rest.EndsWith("@@", StringComparison.Ordinal) || rest.Contains('?', StringComparison.Ordinal))
        {
            return null;
        }

        string[] scopes = rest[..^2].Split('@');
        return scopes.Any(s => s.Length == 0 || !s.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            ? null
            : string.Join("::", scopes.Reverse());
    }
}
