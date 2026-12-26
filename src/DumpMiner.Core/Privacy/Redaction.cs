// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;

namespace DumpMiner.Privacy;

/// <summary>
/// Removes absolute paths, which can hold user and machine names, from text that leaves the machine: content sent to
/// a model, and results an agent reads over MCP.
/// </summary>
public static partial class Redaction
{
    /// <summary>What a removed path is replaced with.</summary>
    public const string PathPlaceholder = "<path>";

    // Whatever the patterns miss, the user's home directory is never sent.
    private static readonly Regex? Home = HomePattern(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    /// <summary>Replaces every absolute path in <paramref name="text"/>, and the user's home directory, with <see cref="PathPlaceholder"/>.</summary>
    public static string WithoutPaths(string text) => WithoutPaths(text, Home);

    /// <summary>Whether <paramref name="text"/> holds anything <see cref="WithoutPaths(string)"/> would replace.</summary>
    public static bool HasPath(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return AbsolutePath().IsMatch(text) || Home?.IsMatch(text) == true;
    }

    /// <summary><see cref="WithoutPaths(string)"/> for the home directory that <paramref name="home"/> matches.</summary>
    internal static string WithoutPaths(string text, Regex? home)
    {
        ArgumentNullException.ThrowIfNull(text);

        // The home directory first: a pattern that stops early inside it, as at a space, would leave the user name.
        // Placeholders that end up side by side, as for a list of paths, become one.
        string withoutHome = home?.Replace(text, PathPlaceholder) ?? text;
        return RepeatedPlaceholder().Replace(AbsolutePath().Replace(withoutHome, PathPlaceholder), PathPlaceholder);
    }

    /// <summary>
    /// Matches <paramref name="home"/> as a whole path segment, ignoring case, with the rest of the path up to a space;
    /// null for no usable home directory.
    /// </summary>
    internal static Regex? HomePattern(string? home) =>
        home?.TrimEnd('/', '\\') is { Length: > 3 } directory
            ? new Regex($@"{Regex.Escape(directory)}(?![^\\/\s""'<>|:;,)\]])(?:[\\/][^\s""'<>|]*)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            : null;

    /// <summary>
    /// <paramref name="message"/>, written as "&lt;exception type&gt;: &lt;exception message&gt;", with the exception
    /// message withheld: it is text from the process's memory, which can quote the dump.
    /// </summary>
    public static string WithoutExceptionMessage(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        int end = message.IndexOf(": ", StringComparison.Ordinal);
        return end < 0 ? MessagePlaceholder : $"{message[..end]}: {MessagePlaceholder}";
    }

    /// <summary>
    /// The last segment of <paramref name="path"/>, split at both <c>/</c> and <c>\</c> because a dump records paths of the
    /// OS it was taken on.
    /// </summary>
    public static string FileNameOf(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path[(path.LastIndexOfAny(['/', '\\']) + 1)..];
    }

    /// <summary>
    /// The stack that .NET kept as text, with each line that is no frame withheld: a program can put any text there, as it
    /// can in an exception's message.
    /// </summary>
    public static KeptStackText FramesOnly(KeptStackText stack)
    {
        ArgumentNullException.ThrowIfNull(stack);
        return stack.Lines.All(IsFrame) ? stack : stack with { Lines = [.. stack.Lines.Select(static line => IsFrame(line) ? line : MessagePlaceholder)] };

        // What .NET writes between two throws starts with dashes, in every language.
        static bool IsFrame(string line) => KeptStacks.MethodOf(line) is not null || line is ['-', '-', '-', ' ', .., ' ', '-', '-', '-'];
    }

    /// <summary>The stack that .NET kept as text, with the name of each source file in place of its path.</summary>
    public static KeptStackText WithFileNames(KeptStackText stack)
    {
        ArgumentNullException.ThrowIfNull(stack);
        return stack with { Lines = [.. stack.Lines.Select(static line => FrameInFile().Replace(line, "${frame}${file}"))] };
    }

    /// <summary>
    /// Applies <see cref="WithoutPaths(string)"/> to every string value in <paramref name="node"/>, in place, but those in
    /// <paramref name="known"/>, which the reader knows or may see whole. Property names are kept.
    /// </summary>
    public static void RemovePaths(JsonNode? node, IReadOnlySet<string>? known = null)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (string key in obj.Select(p => p.Key).ToList())
                {
                    if (obj[key] is JsonValue value && value.TryGetValue(out string? text))
                    {
                        obj[key] = Kept(text);
                    }
                    else
                    {
                        RemovePaths(obj[key], known);
                    }
                }

                break;
            case JsonArray array:
                for (int i = 0; i < array.Count; i++)
                {
                    if (array[i] is JsonValue value && value.TryGetValue(out string? text))
                    {
                        array[i] = Kept(text);
                    }
                    else
                    {
                        RemovePaths(array[i], known);
                    }
                }

                break;
        }

        string Kept(string text) => known?.Contains(text) == true ? text : WithoutPaths(text);
    }

    // A Windows path (drive, UNC, device or file URI) runs to the next character that a path cannot hold, spaces
    // included, so a user name with a space is never cut in half; it ends before the next Windows path and at a
    // closing quote. A Unix path, or a Windows path rooted without a drive, needs two segments ("/home/x"), so "and/or"
    // and URLs stay as they are; a Unix path goes on past a space when the next word continues it ("/home/Jane Doe/x").
    [GeneratedRegex(@"(?:(?:\\\\[?.]\\|\\\?\?\\)(?:UNC\\|[A-Za-z]:[\\/])|(?i:\bfile:)/+[A-Za-z]:[\\/]|(?<![A-Za-z])[A-Za-z]:[\\/]|\\\\|(?<![\w\\])\\Device\\|(?<![\w:/])//(?=[^\s/]+/))(?:(?!\s+(?:[A-Za-z]:[\\/]|\\\\))(?!(?<![A-Za-z])[A-Za-z]:[\\/])(?!'(?:[\s,.;)\]]|$))[^:*?""<>|\r\n])*|(?i:\bfile:)/+[^\s""'<>|]*|(?<![\w.~/\\])(?:~[\w.-]*)?/(?:[^\s/""'<>|]+/)+[^\s""'<>|]*(?: +[^\s/""'<>|]+/[^\s""'<>|]*)*|(?<![\w.~/\\:<])\\(?:[^\s\\""'<>|]+\\)+[^\s""'<>|]*")]
    private static partial Regex AbsolutePath();

    // "at Shop.Rates.Parse(String text) in C:\shop\Rates.cs:line 12", with the words between in any language.
    [GeneratedRegex(@"^(?<frame>[^)]*\) \S+ ).*[\\/](?<file>[^\\/]+)$")]
    private static partial Regex FrameInFile();

    [GeneratedRegex("(?:<path>){2,}")]
    private static partial Regex RepeatedPlaceholder();
}
