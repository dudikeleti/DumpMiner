// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>The rules an installed version of DumpMiner runs, as <c>dumpminer rules --json</c> writes them.</summary>
public sealed record RuleCatalog
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The rules, in the order they run.</summary>
    public required IReadOnlyList<RuleInfo> Rules { get; init; }

    /// <summary>Creates the catalog of <paramref name="rules"/>.</summary>
    public static RuleCatalog Create(IEnumerable<RuleDescriptor> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        return new RuleCatalog
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Rules = [.. rules.Select(r => new RuleInfo
            {
                Id = r.Id,
                Title = r.Title,
                Problem = r.Problem,
                Cost = r.Cost,
                HeapAccess = r.HeapAccess,
                Description = r.Description,
                MessageTemplates = [.. r.MessageFormats.Select(f => f.Format)],
                HelpUri = r.HelpUri,
                WhatToDo = r.WhatToDo,
                WhenItCanBeWrong = r.WhenItCanBeWrong,
                Fact = r.Fact,
            })],
        };
    }
}

/// <summary>One rule: what it detects and how its findings read.</summary>
public sealed record RuleInfo
{
    /// <summary>Stable rule ID, such as <c>DM0001</c>.</summary>
    public required string Id { get; init; }

    /// <summary>Short name of the rule.</summary>
    public required string Title { get; init; }

    /// <summary>The kind of problem the rule detects, in kebab case.</summary>
    public required string Problem { get; init; }

    /// <summary>How much of the dump the rule has to read.</summary>
    public required RuleCost Cost { get; init; }

    /// <summary>What the rule must read from the heap before it can rule its problem out.</summary>
    public required HeapAccess HeapAccess { get; init; }

    /// <summary>What the rule detects and when it can be wrong.</summary>
    public required string Description { get; init; }

    /// <summary>
    /// Templates of the finding sentence, the main one first; a finding names the one it used. <c>{0}</c>,
    /// <c>{1}</c>, ... stand for the finding's message arguments, in order.
    /// </summary>
    public required IReadOnlyList<string> MessageTemplates { get; init; }

    /// <summary>Documentation of the rule.</summary>
    public required Uri HelpUri { get; init; }

    /// <summary>
    /// What to do about a finding of the rule, as its documentation says; null when the rule has no documentation.
    /// Markdown limited to paragraphs, bulleted lists (<c>- </c>) and inline code, with each paragraph and list item
    /// on one line and an empty line between blocks.
    /// </summary>
    public string? WhatToDo { get; init; }

    /// <summary>
    /// When a finding of the rule can be wrong, or the rule can miss its problem, as its documentation says; null when
    /// the rule has no documentation. Markdown, as <c>whatToDo</c>.
    /// </summary>
    public string? WhenItCanBeWrong { get; init; }

    /// <summary>
    /// The texts for the rule's findings that are facts worth knowing (role <c>info</c>), such as an exception a thread
    /// caught, where they differ from the rule's own texts, which are about the problem it looks for; null when the
    /// rule's facts read as its other findings do.
    /// </summary>
    public RuleFactHelp? Fact { get; init; }
}

/// <summary>What a rule's findings that are facts worth knowing are, what to do about them and when they can be wrong.</summary>
public sealed record RuleFactHelp
{
    /// <summary>What such a finding is, as <c>description</c> says what the rule detects.</summary>
    public required string Description { get; init; }

    /// <summary>What to do about such a finding; Markdown, as <c>whatToDo</c>. Null when the documentation does not say.</summary>
    public string? WhatToDo { get; init; }

    /// <summary>When such a finding can be wrong; Markdown, as <c>whatToDo</c>. Null when the documentation does not say.</summary>
    public string? WhenItCanBeWrong { get; init; }
}
