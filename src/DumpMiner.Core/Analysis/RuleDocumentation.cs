// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Text;

namespace DumpMiner.Analysis;

/// <summary>
/// The sections of the built-in rules' documentation pages (<c>docs/rules/DM*.md</c>), which the assembly embeds, so
/// that the rule catalog tells what to do about a finding without a reader having to fetch and parse the page.
/// </summary>
internal static class RuleDocumentation
{
    public const string WhatToDo = "What to do";
    public const string WhenItCanBeWrong = "When it can be wrong";

    /// <summary>What a finding of the rule that is a fact worth knowing (role info) is, when it differs from the rule's other findings.</summary>
    public const string Fact = "When it is a fact worth knowing";

    public const string WhatToDoAboutFact = "What to do about the fact";
    public const string WhenFactCanBeWrong = "When the fact can be wrong";

    private static readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> Pages = new(StringComparer.Ordinal);

    /// <summary>
    /// The section of rule <paramref name="ruleId"/>'s page under the heading <c>## <paramref name="heading"/></c>, or
    /// null when the rule has no page or the page no such section. Wrapped lines are joined: each paragraph and each
    /// list item is one line, and blocks are separated by an empty line.
    /// </summary>
    public static string? Section(string ruleId, string heading) =>
        Pages.GetOrAdd(ruleId, Load).GetValueOrDefault(heading);

    private static IReadOnlyDictionary<string, string> Load(string ruleId)
    {
        using Stream? stream = typeof(RuleDocumentation).Assembly.GetManifestResourceStream($"DumpMiner.Rules/{ruleId}.md");
        if (stream is null)
        {
            return new Dictionary<string, string>();
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>The level-two sections of a page, by heading, each with its wrapped lines joined.</summary>
    internal static Dictionary<string, string> Parse(string page)
    {
        Dictionary<string, string> sections = new(StringComparer.Ordinal);
        string? heading = null;
        List<string> blocks = [];
        StringBuilder block = new();

        foreach (string raw in page.ReplaceLineEndings("\n").Split('\n'))
        {
            string line = raw.TrimEnd();
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                Close();
                heading = line[3..].Trim();
                continue;
            }

            if (heading is null)
            {
                continue;
            }

            if (line.Length == 0)
            {
                EndBlock();
            }
            else if (line.StartsWith("- ", StringComparison.Ordinal) && block.Length > 0)
            {
                // A new item of the list being read.
                block.Append('\n').Append(line);
            }
            else
            {
                if (block.Length > 0)
                {
                    block.Append(' ');
                }

                block.Append(block.Length == 0 ? line : line.TrimStart());
            }
        }

        Close();
        return sections;

        void EndBlock()
        {
            if (block.Length > 0)
            {
                blocks.Add(block.ToString());
                block.Clear();
            }
        }

        void Close()
        {
            EndBlock();
            if (heading is not null && blocks.Count > 0)
            {
                sections[heading] = string.Join("\n\n", blocks);
            }

            blocks.Clear();
        }
    }
}
