// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;

namespace DumpMiner.Reproduce;

/// <summary>
/// Text that code from a dump, or the dump's data, made: an exception's message, or what a rerun wrote. A reproduce
/// report's reasons and notes end with it in one of two forms, so that <see cref="Withhold"/> can take it out.
/// </summary>
public static partial class ProgramText
{
    private const string Withheld = "(withheld)";

    /// <summary>The end of a sentence about a failure: the exception's class and message in parentheses.</summary>
    internal static string Failure(Exception exception) => $" ({exception.GetType().Name}: {exception.Message})";

    /// <summary>The end of a sentence about a rerun process that wrote <paramref name="text"/>.</summary>
    internal static string Output(string text) => $" It wrote: {text}";

    /// <summary>
    /// <paramref name="sentence"/> with the program's text it ends with withheld: an exception's message, which can
    /// quote the dump's data, or what a rerun wrote; <paramref name="withheld"/> says whether there was any.
    /// </summary>
    public static string Withhold(string sentence, out bool withheld)
    {
        ArgumentNullException.ThrowIfNull(sentence);
        if (OutputPattern().Match(sentence) is { Success: true } output)
        {
            withheld = true;
            return $"{sentence[..output.Index]} It wrote: {Withheld}";
        }

        if (FailurePattern().Match(sentence) is { Success: true } failure)
        {
            withheld = true;
            return $"{sentence[..failure.Index]} ({failure.Groups["type"].Value}: {Withheld})";
        }

        withheld = false;
        return sentence;
    }

    [GeneratedRegex(@" It wrote: .*\z", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex OutputPattern();

    [GeneratedRegex(@" \((?<type>\w+): .*\)\z", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex FailurePattern();
}
