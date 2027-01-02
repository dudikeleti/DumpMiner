// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;

namespace DumpMiner.Analysis;

/// <summary>Writes the names that the runtime's library gives methods as ClrMD writes them, for the methods that ClrMD cannot read or whose type has no name.</summary>
internal static class RuntimeNames
{
    /// <summary>
    /// A method the runtime writes as <c>Shop.Cache`1[[System.Int32, System.Private.CoreLib]].Load(System.String)</c>, as
    /// <see cref="ClrMapping.MethodName"/> names it: <c>Shop.Cache&lt;System.Int32&gt;.Load</c>. The type arguments of a
    /// generic method stay as the runtime writes them, as they do there.
    /// </summary>
    public static string Method(string signature) =>
        Type(signature.AsSpan(0, signature.IndexOf('(', StringComparison.Ordinal) is >= 0 and var open ? open : signature.Length));

    /// <summary>
    /// Whether ClrMD lost its place in the name of a generic type, as it does at an argument that is an array of a type made
    /// with an array: a <c>Table&lt;Pool&lt;Item[]&gt;[], Order&gt;</c> becomes <c>Table&lt;Pool&lt;Item[]&gt;[], Shop&gt;Order, Shop</c>.
    /// What it leaves behind has a comma outside all brackets, where no name has one.
    /// </summary>
    public static bool IsMisread(string name)
    {
        if (!name.Contains(',', StringComparison.Ordinal))
        {
            return false;
        }

        int depth = 0;
        foreach (char character in name)
        {
            switch (character)
            {
                case '<' or '[':
                    depth++;
                    break;
                case '>' or ']':
                    depth--;
                    break;
                case ',' when depth == 0:
                    return true;
            }
        }

        return false;
    }

    private static string Type(ReadOnlySpan<char> name)
    {
        var text = new StringBuilder(name.Length);
        // The runtime writes the arguments of a nested type and of those around it together, after the last name:
        // Outer`1+Inner`1[[A, x],[B, x]] is Outer<A>+Inner<B>.
        List<(int Position, int Count)> generics = [];
        int at = 0;
        while (at < name.Length)
        {
            if (name[at] == '`' && Digits(name[(at + 1)..]) is > 0 and var digits)
            {
                generics.Add((text.Length, int.Parse(name.Slice(at + 1, digits), NumberStyles.None, CultureInfo.InvariantCulture)));
                at += digits + 1;
            }
            else if (generics.Count > 0 && name[at..].StartsWith("[["))
            {
                int length = Closing(name[at..]) + 1;
                Insert(text, generics, Arguments(name.Slice(at + 1, length - 2)));
                generics.Clear();
                at += length;
            }
            else
            {
                text.Append(name[at++]);
            }
        }

        // The definition of a generic type has no arguments.
        for (int i = generics.Count - 1; i >= 0; i--)
        {
            text.Insert(generics[i].Position, $"`{generics[i].Count}");
        }

        return text.ToString();
    }

    private static void Insert(StringBuilder text, List<(int Position, int Count)> generics, List<string> arguments)
    {
        int end = arguments.Count;
        for (int i = generics.Count - 1; i >= 0; i--)
        {
            (int position, int count) = generics[i];
            int start = i == 0 ? 0 : Math.Max(0, end - count);
            text.Insert(position, $"<{string.Join(", ", arguments[start..end])}>");
            end = start;
        }
    }

    // [System.Int32, System.Private.CoreLib],[Shop.Item, Shop]: each a type and its assembly.
    private static List<string> Arguments(ReadOnlySpan<char> list)
    {
        List<string> arguments = [];
        while (list.IndexOf('[') is >= 0 and var open)
        {
            list = list[open..];
            int close = Closing(list);
            ReadOnlySpan<char> argument = list[1..close];
            arguments.Add(Type(argument[..Assembly(argument)]));
            list = list[Math.Min(close + 1, list.Length)..];
        }

        return arguments;
    }

    // Where the assembly's name starts: at the first comma outside brackets, which also hold the commas of an array's ranks.
    private static int Assembly(ReadOnlySpan<char> argument)
    {
        int depth = 0;
        for (int i = 0; i < argument.Length; i++)
        {
            switch (argument[i])
            {
                case '[':
                    depth++;
                    break;
                case ']':
                    depth--;
                    break;
                case ',' when depth == 0:
                    return i;
            }
        }

        return argument.Length;
    }

    // The bracket that closes the one the text starts with; its last character when none does, as in a name cut short.
    private static int Closing(ReadOnlySpan<char> text)
    {
        int depth = 0;
        for (int i = 0; i < text.Length; i++)
        {
            depth += text[i] switch { '[' => 1, ']' => -1, _ => 0 };
            if (depth == 0)
            {
                return i;
            }
        }

        return text.Length - 1;
    }

    private static int Digits(ReadOnlySpan<char> text) => text.IndexOfAnyExceptInRange('0', '9') is >= 0 and var end ? end : text.Length;
}
