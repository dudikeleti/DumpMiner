// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Rules;

public sealed class BuiltInRulesTests
{
    [Fact]
    public void Every_built_in_rule_has_a_documentation_page_listed_in_the_index()
    {
        string index = RepositoryFiles.ReadText("docs/rules/README.md");

        Assert.All(AnalysisRunner.CreateDefault().Rules, rule =>
        {
            Assert.True(File.Exists(RepositoryFiles.PathOf($"docs/rules/{rule.Id}.md")), $"docs/rules/{rule.Id}.md is missing.");
            Assert.Contains($"| [{rule.Id}]({rule.Id}.md) | {rule.Title} | `{rule.Problem}` | {rule.Cost.ToString().ToLowerInvariant()} |", index, StringComparison.Ordinal);
        });
    }
}
