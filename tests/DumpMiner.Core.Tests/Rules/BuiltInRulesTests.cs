// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.Rules;

public sealed partial class BuiltInRulesTests
{
    [Fact]
    public void Every_built_in_rule_has_a_documentation_page_listed_in_the_index()
    {
        string index = RepositoryFiles.ReadText("docs/rules/README.md");

        Assert.All(AnalysisRunner.CreateDefault().Rules, rule =>
        {
            Assert.True(File.Exists(RepositoryFiles.PathOf($"docs/rules/{rule.Id}.md")), $"docs/rules/{rule.Id}.md is missing.");
            Assert.Contains($"| [{rule.Id}]({rule.Id}.md) | {rule.Title} | `{rule.Problem}` | {rule.Cost.ToString().ToLowerInvariant()} | {rule.HeapAccess.ToString().ToLowerInvariant()} |", index, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void The_rule_catalog_says_what_to_do_and_when_each_rule_can_be_wrong_in_the_markdown_it_promises()
    {
        var catalog = RuleCatalog.Create(AnalysisRunner.CreateDefault().Rules);

        Assert.All(catalog.Rules, rule =>
        {
            AssertPromisedMarkdown(rule.Id, "What to do", rule.WhatToDo);
            AssertPromisedMarkdown(rule.Id, "When it can be wrong", rule.WhenItCanBeWrong);
        });
        Assert.StartsWith("Open the exception's stack and look at the innermost frames of your own code. When the finding names what was null or zero,", catalog.Rules[0].WhatToDo, StringComparison.Ordinal);
    }

    [Fact]
    public void A_rule_whose_facts_differ_from_its_problems_says_what_each_fact_is_what_to_do_and_when_it_can_be_wrong()
    {
        var catalog = RuleCatalog.Create(AnalysisRunner.CreateDefault().Rules);

        Assert.All(catalog.Rules.Where(r => r.Fact is not null), rule =>
        {
            AssertPromisedMarkdown(rule.Id, RuleDocumentation.Fact, rule.Fact!.Description);
            AssertPromisedMarkdown(rule.Id, RuleDocumentation.WhatToDoAboutFact, rule.Fact.WhatToDo);
            AssertPromisedMarkdown(rule.Id, RuleDocumentation.WhenFactCanBeWrong, rule.Fact.WhenItCanBeWrong);
        });

        // A caught exception is no problem: its texts must not advise on one in flight.
        RuleFactHelp caught = Assert.Single(catalog.Rules, r => r.Id == "DM0001").Fact!;
        Assert.StartsWith("Threads that were running a catch block that caught the exception they had thrown, or a `finally` block before that catch block.", caught.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("NullReferenceException", caught.WhatToDo, StringComparison.Ordinal);
        Assert.Null(Assert.Single(catalog.Rules, r => r.Id == "DM0003").Fact);
    }

    [Fact]
    public void The_rule_catalog_gives_each_rules_heap_access()
    {
        var catalog = RuleCatalog.Create(AnalysisRunner.CreateDefault().Rules);

        Assert.Equal(HeapAccess.None, Assert.Single(catalog.Rules, r => r.Id == "DM0001").HeapAccess);
    }

    // The catalog promises paragraphs, bulleted lists and inline code, one line per paragraph and item, so that a
    // viewer renders the sections with a few lines of code: a page that needs more fails here.
    private static void AssertPromisedMarkdown(string ruleId, string heading, string? section)
    {
        string where = $"docs/rules/{ruleId}.md, section \"{heading}\"";
        Assert.False(string.IsNullOrWhiteSpace(section), $"{where} is missing or empty.");
        foreach (string block in section.Split("\n\n"))
        {
            string[] lines = block.Split('\n');
            Assert.True(lines.Length == 1 || lines.All(l => l.StartsWith("- ", StringComparison.Ordinal)), $"{where}: a block of several lines that is not a bulleted list: {block}");
            Assert.All(lines, line =>
            {
                Assert.True(line.Trim() == line && line.Length > 0, $"{where}: a line with stray spaces: '{line}'");
                Assert.DoesNotMatch(Unsupported(), line);
                Assert.Equal(0, line.Count(c => c == '`') % 2);
            });
        }
    }

    // Headings, quotes, tables, numbered or starred lists, code fences, links, images and emphasis.
    [GeneratedRegex(@"^(#|>|\||\d+\.\s|\*\s|```)|\]\(|\*\*|\*[^\s*]|(^|\s)_\S", RegexOptions.CultureInvariant)]
    private static partial Regex Unsupported();
}
