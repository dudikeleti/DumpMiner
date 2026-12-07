// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;

namespace DumpMiner.Analysis;

/// <summary>
/// The address-free key of a chain of objects from a root: the same ownership has the same signature in another dump
/// of the same program, which makes it the key for comparing dumps. It hashes the root's kind, the root's name (except for
/// a thread's stack, whose thread differs between dumps, and for several roots) and the normalized type of each step;
/// consecutive steps of one type count once, so a linked list has the same signature at any length. Field names are
/// not hashed. Signatures are comparable only when computed with the same <see cref="Version"/>.
/// </summary>
internal static class OwnerSignature
{
    /// <summary>Names how signatures are computed; it changes whenever a signature of the same path would change.</summary>
    public const string Version = "dumpminer-owner-1";

    /// <summary>The signature of an object path's root and steps.</summary>
    public static string Compute(PathRoot root, IEnumerable<PathStep> steps) =>
        Compute(root.Kind, root.Name, steps.Select(static step => step.Type));

    /// <summary>The signature of a root and the chain of types below it, as 16 lowercase hex digits.</summary>
    public static string Compute(RootKind rootKind, string rootName, IEnumerable<string> types) =>
        ComputeNormalized(rootKind, rootName, types.Select(NormalizeType));

    /// <summary>
    /// <see cref="Compute(RootKind, string, IEnumerable{string})"/> of types that <see cref="NormalizeType"/> already
    /// normalized. Normalizing twice can change a malformed name, which a damaged dump can hold, so a caller that groups
    /// by normalized name hashes those names as they are.
    /// </summary>
    public static string ComputeNormalized(RootKind rootKind, string rootName, IEnumerable<string> normalizedTypes)
    {
        var text = new StringBuilder(Version).Append('\n');
        text.Append(AnalysisJsonContext.Wire(rootKind)).Append('\n');
        text.Append(RootKey(rootKind, rootName)).Append('\n');
        string? previous = null;
        foreach (string normalized in normalizedTypes)
        {
            if (normalized != previous)
            {
                text.Append(normalized).Append('\n');
                previous = normalized;
            }
        }

        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()), digest);
        return Convert.ToHexStringLower(digest[..8]);
    }

    /// <summary>
    /// The part of a root's name that identifies it in another dump: nothing for a thread's stack or several roots; for
    /// others, the name normalized as a type name, since a static field's or GC handle's name holds one.
    /// </summary>
    public static string RootKey(RootKind kind, string name) => kind is RootKind.Stack or RootKind.Multiple ? string.Empty : NormalizeType(name);

    /// <summary>
    /// A type name without what can differ between builds or runtimes for the same type: the counters in the names of
    /// compiler-generated types and fields (<c>&lt;&gt;c__DisplayClass12_0</c> becomes <c>&lt;&gt;c__DisplayClass</c>,
    /// <c>&lt;Run&gt;d__4</c> becomes <c>&lt;Run&gt;d__</c>), generic arity markers, assembly names in generic arguments
    /// written the reflection way (<c>List`1[[System.String, mscorlib]]</c> becomes <c>List&lt;System.String&gt;</c>)
    /// and spaces.
    /// </summary>
    public static string NormalizeType(string name)
    {
        var result = new StringBuilder(name.Length);
        int position = 0;
        AppendType(name, ref position, result, stopAt: ReadOnlySpan<char>.Empty);
        return result.ToString();
    }

    // Copies one type name from position, normalized, up to the end or to one of the stop characters at this nesting
    // level.
    private static void AppendType(string name, ref int position, StringBuilder result, ReadOnlySpan<char> stopAt)
    {
        int segmentStart = result.Length;
        while (position < name.Length)
        {
            char c = name[position];
            if (stopAt.Contains(c))
            {
                break;
            }

            switch (c)
            {
                case ' ':
                    position++;
                    break;
                case '.' or '+':
                    EndSegment(result, segmentStart);
                    result.Append(c);
                    position++;
                    segmentStart = result.Length;
                    break;
                case '`':
                    // Generic arity: the arguments follow, or the type is open.
                    position++;
                    while (position < name.Length && char.IsAsciiDigit(name[position]))
                    {
                        position++;
                    }

                    break;
                case '<' when result.Length > segmentStart:
                    // Generic arguments in C# form. A '<' at the start of a name begins a compiler-generated name instead.
                    EndSegment(result, segmentStart);
                    AppendArguments(name, ref position, result, close: '>');
                    segmentStart = result.Length;
                    break;
                case '[' when position + 1 < name.Length && name[position + 1] == '[':
                    // Generic arguments of a .NET Framework name: [[Type, Assembly, ...],[Type, Assembly, ...]].
                    EndSegment(result, segmentStart);
                    AppendFrameworkArguments(name, ref position, result);
                    segmentStart = result.Length;
                    break;
                case '[':
                    // An array rank: [] or [,]; the element type before it is complete.
                    EndSegment(result, segmentStart);
                    int end = name.IndexOf(']', position);
                    end = end < 0 ? name.Length - 1 : end;
                    result.Append(name, position, end - position + 1);
                    position = end + 1;
                    segmentStart = result.Length;
                    break;
                case '<':
                    // The start of a compiler-generated name, such as <>c or <Main>d__4: copied to its '>'.
                    int close = name.IndexOf('>', position);
                    close = close < 0 ? name.Length - 1 : close;
                    result.Append(name, position, close - position + 1);
                    position = close + 1;
                    break;
                default:
                    result.Append(c);
                    position++;
                    break;
            }
        }

        EndSegment(result, segmentStart);
    }

    private static void AppendArguments(string name, ref int position, StringBuilder result, char close)
    {
        result.Append('<');
        position++;
        bool first = true;
        while (position < name.Length && name[position] != close)
        {
            if (name[position] == ',')
            {
                position++;
                continue;
            }

            if (!first)
            {
                result.Append(',');
            }

            first = false;
            AppendType(name, ref position, result, [',', close]);
        }

        position++;
        result.Append('>');
    }

    private static void AppendFrameworkArguments(string name, ref int position, StringBuilder result)
    {
        // At "[[": each argument is [Type, Assembly...], separated by commas, the list closed by ']'.
        result.Append('<');
        position++;
        bool first = true;
        while (position < name.Length && name[position] != ']')
        {
            if (name[position] is ',' or ' ')
            {
                position++;
                continue;
            }

            if (name[position] != '[')
            {
                break;
            }

            position++;
            if (!first)
            {
                result.Append(',');
            }

            first = false;
            AppendType(name, ref position, result, [',', ']']);

            // Skip the assembly name to this argument's closing bracket, which may follow nested brackets.
            int depth = 0;
            while (position < name.Length && (name[position] != ']' || depth > 0))
            {
                depth += name[position] switch { '[' => 1, ']' => -1, _ => 0 };
                position++;
            }

            position++;
        }

        position++;
        result.Append('>');
    }

    // A compiler-generated name is <name>, a character for its kind, and for most kinds "__", a suffix and counters
    // that change when the code around it changes: <>c__DisplayClass12_0, <Run>d__4, <>9__3_0, <i>5__2,
    // <Main>g__Local|0_0. The counters are dropped; the kind and "__" stay, so <>9 and <>9__3_0 stay apart.
    private static void EndSegment(StringBuilder result, int segmentStart)
    {
        if (result.Length == segmentStart || result[segmentStart] != '<')
        {
            return;
        }

        int kind = result.Length - 1;
        while (kind > segmentStart && result[kind - 1] != '>')
        {
            kind--;
        }

        if (kind == segmentStart)
        {
            return;
        }

        int keep = kind + 1;
        if (keep + 1 < result.Length && result[keep] == '_' && result[keep + 1] == '_')
        {
            keep += 2;
        }

        int end = result.Length;
        while (end > keep && result[end - 1] is (>= '0' and <= '9') or '_' or '|')
        {
            end--;
        }

        result.Length = end;
    }
}
