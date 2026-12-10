// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Rules;

namespace DumpMiner.Reporting;

/// <summary>Text helpers shared by the Markdown writers.</summary>
internal static class Markdown
{
    // C0 and C1 controls but line feed and tab, and the bidirectional marks, embeddings, overrides and isolates.
    private static readonly SearchValues<char> Hidden = SearchValues.Create(
        "\u0000\u0001\u0002\u0003\u0004\u0005\u0006\u0007\u0008\u000B\u000C\u000D\u000E\u000F" +
        "\u0010\u0011\u0012\u0013\u0014\u0015\u0016\u0017\u0018\u0019\u001A\u001B\u001C\u001D\u001E\u001F\u007F" +
        "\u0080\u0081\u0082\u0083\u0084\u0085\u0086\u0087\u0088\u0089\u008A\u008B\u008C\u008D\u008E\u008F" +
        "\u0090\u0091\u0092\u0093\u0094\u0095\u0096\u0097\u0098\u0099\u009A\u009B\u009C\u009D\u009E\u009F" +
        "\u061C\u200E\u200F\u202A\u202B\u202C\u202D\u202E\u2066\u2067\u2068\u2069");

    /// <summary>An enum value as lower-case words, such as "ruled out".</summary>
    public static string Words<T>(T value)
        where T : struct, Enum => JsonNamingPolicy.KebabCaseLower.ConvertName(value.ToString()).Replace('-', ' ');

    /// <summary>Escapes every character Markdown could read as formatting, because dump and model text are data.</summary>
    public static string Escape(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c is '\\' or '`' or '*' or '_' or '~' or '[' or ']' or '<' or '>' or '|' or '#')
            {
                builder.Append('\\');
            }

            builder.Append(c is '\r' or '\n' ? ' ' : c);
        }

        return builder.ToString();
    }

    /// <summary>A number of bytes, exact below 1 KiB: "80 bytes", "1.0 MiB (1,048,600 bytes)".</summary>
    public static string Size(long bytes) => bytes < 1024
        ? string.Create(CultureInfo.InvariantCulture, $"{bytes:N0} bytes")
        : string.Create(CultureInfo.InvariantCulture, $"{HeapFindings.Bytes(bytes)} ({bytes:N0} bytes)");

    /// <summary>Writes the lines that describe the live heap of a type report or an object list.</summary>
    public static void WriteLiveHeap(LiveHeapTotals heap, TextWriter writer)
    {
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"- Live heap: {heap.LiveObjects:N0} objects of {heap.TypeCount:N0} types, {HeapFindings.Bytes(heap.LiveBytes)} ({heap.LiveBytes:N0} bytes)"));
        if (heap.UnscannedThreadStacks > 0)
        {
            writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"- Not counted: objects that only the stacks of {heap.UnscannedThreadStacks:N0} threads referenced, because the dump lacks those stacks"));
        }
    }

    /// <summary>An object's size and the part of the heap it is in: "80 bytes, in generation 0".</summary>
    public static string SizeAndPlace(HeapObject heapObject)
    {
        string size = Size(heapObject.Size);
        string place = heapObject.Generation switch
        {
            null => string.Empty,
            ObjectGeneration.Gen0 => ", in generation 0",
            ObjectGeneration.Gen1 => ", in generation 1",
            ObjectGeneration.Gen2 => ", in generation 2",
            ObjectGeneration.Large => ", in the large object heap",
            ObjectGeneration.Pinned => ", in the pinned object heap",
            ObjectGeneration.Frozen => ", in a frozen segment",
            { } other => $", in {Words(other)}",
        };
        return size + place;
    }

    /// <summary>A code fence longer than any run of backticks in <paramref name="text"/>, so that the text cannot end it.</summary>
    public static string Fence(string text)
    {
        int longest = 0;
        int run = 0;
        foreach (char c in text)
        {
            run = c == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        return new string('`', Math.Max(3, longest + 1));
    }

    /// <summary>
    /// Text from a dump to show as it is, with each control character other than a line break or tab, and each
    /// character that reorders text, written as <c>U+XXXX</c>: a terminal would act on them.
    /// </summary>
    public static string Visible(string text)
    {
        if (!text.AsSpan().ContainsAny(Hidden))
        {
            return text;
        }

        var builder = new StringBuilder(text.Length + 16);
        foreach (char c in text)
        {
            if (Hidden.Contains(c))
            {
                builder.Append(CultureInfo.InvariantCulture, $"U+{(int)c:X4}");
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }
}
