// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// What an exception object says beside its recorded frames: the stack that .NET kept as text, and how many exceptions an
/// <c>AggregateException</c> holds. .NET 11 turns the recorded frames of a static constructor's exception into text, .NET
/// Framework those of every exception that an <c>ExceptionDispatchInfo</c> throws again, and a program does it for an
/// exception that came from another process.
/// </summary>
internal static partial class KeptStacks
{
    private const int MaxLines = ClrMapping.MaxFrames;
    private const int MaxCharacters = 256 * 1024;

    /// <summary>The kept text, as <c>Exception.StackTrace</c> puts it before the recorded frames; null when there is none.</summary>
    public static KeptStackText? Read(ClrException exception)
    {
        ClrObject obj = exception.Type.Heap.GetObject(exception.Address);
        (string remote, bool remoteCut) = Text(obj, "_remoteStackTraceString");
        (string own, bool ownCut) = Text(obj, "_stackTraceString");
        return Parse(remote + own, remoteCut || ownCut, type => exception.Type.Heap.Runtime.CoreLibrary?.GetTypeByName(type) is not null);
    }

    /// <summary>The lines of a text that .NET made of a stack; null for one without a line.</summary>
    /// <param name="text">The text.</param>
    /// <param name="cut">Whether the exception's text goes on.</param>
    /// <param name="inCoreLibrary">Whether the core library defines a type of this full name.</param>
    internal static KeptStackText? Parse(string text, bool cut, Func<string, bool> inCoreLibrary)
    {
        string[] lines = text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return lines.Length == 0 ? null : new KeptStackText
        {
            Lines = [.. lines.Take(MaxLines)],
            LineCount = lines.Length,
            LineCountIsLowerBound = cut,
            ThrownIn = lines.Select(MethodOf).OfType<string>().ToArray() is [var first, ..] methods
                ? methods.Take(MaxLines).FirstOrDefault(m => !IsOfCoreLibrary(m, inCoreLibrary)) ?? first
                : null,
        };
    }

    /// <summary>
    /// The method that a line of the text names, without its parameters: <c>Shop.Rates.Parse</c> for
    /// <c>at Shop.Rates.Parse(String text) in C:\shop\Rates.cs:line 12</c>. The words around it are in the language of the
    /// system on .NET Framework. Null for a line that is no frame.
    /// </summary>
    internal static string? MethodOf(string line) => Frame().Match(line) is { Success: true } frame ? frame.Groups["method"].Value : null;

    /// <summary>How many exceptions this one holds directly.</summary>
    public static int InnerExceptions(ClrException exception)
    {
        ClrObject obj = exception.Type.Heap.GetObject(exception.Address);
        if (obj.TryReadObjectField("_innerExceptions", out ClrObject all) && all is { IsNull: false, IsArray: true })
        {
            return all.AsArray().Length;
        }

        // .NET Framework keeps them in a ReadOnlyCollection over an array.
        return obj.TryReadObjectField("m_innerExceptions", out ClrObject view) && !view.IsNull
            && view.TryReadObjectField("list", out ClrObject list) && list is { IsNull: false, IsArray: true }
                ? list.AsArray().Length
                : exception.Inner is null ? 0 : 1;
    }

    // The text writes a nested type with a dot, as it does a namespace, so each part that could be the type is tried.
    private static bool IsOfCoreLibrary(string method, Func<string, bool> inCoreLibrary)
    {
        if (!method.StartsWith("System.", StringComparison.Ordinal) && !method.StartsWith("Microsoft.", StringComparison.Ordinal))
        {
            return false;
        }

        for (int end = method.LastIndexOf('.'); end > 0; end = method.LastIndexOf('.', end - 1))
        {
            if (inCoreLibrary(method[..end]))
            {
                return true;
            }
        }

        return false;
    }

    private static (string Text, bool Cut) Text(ClrObject exception, string field) =>
        exception.TryReadObjectField(field, out ClrObject text) && !text.IsNull && text.Type?.IsString == true && text.AsString(MaxCharacters) is { Length: > 0 } read
            ? (ObjectReader.Sanitize(read), read.Length == MaxCharacters)
            : (string.Empty, false);

    [GeneratedRegex(@"^\p{L}+[^\s\w]?\s+(?<method>[^\s(\[]+)(?:\[[^\s(]*)?\(.*\)")]
    private static partial Regex Frame();
}
