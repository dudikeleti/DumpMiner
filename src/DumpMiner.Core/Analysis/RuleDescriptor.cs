// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.RegularExpressions;

namespace DumpMiner.Analysis;

/// <summary>What a rule detects and how its findings read.</summary>
public sealed partial record RuleDescriptor
{
    /// <summary>Stable ID, <c>DM</c> followed by four digits. A published ID always means the same check.</summary>
    public required string Id
    {
        get;
        init => field = RuleId().IsMatch(value) ? value : throw new ArgumentException($"'{value}' is not a rule ID such as DM0001.", nameof(value));
    }

    /// <summary>Short name, such as "Exception in flight".</summary>
    public required string Title { get; init; }

    /// <summary>The one kind of problem the rule detects, in kebab case.</summary>
    public required string Problem
    {
        get;
        init => field = KebabCase().IsMatch(value) ? value : throw new ArgumentException($"'{value}' is not a kebab-case problem name.", nameof(value));
    }

    /// <summary>What the rule reads; cheaper rules run first.</summary>
    public required RuleCost Cost { get; init; }

    /// <summary>
    /// What the rule must read from the heap before it can rule its problem out. When the dump does not hold it, the
    /// runner reports the rule as <see cref="RuleOutcome.Inconclusive"/> instead of ruled out.
    /// </summary>
    public required HeapAccess HeapAccess { get; init; }

    /// <summary>
    /// The files of libraries whose types or methods the rule looks for by name, besides those of .NET that every rule reads
    /// (<see cref="KnownLibraries"/>). Where the dump and this machine lack one that the process used, the rule cannot rule
    /// its problem out.
    /// </summary>
    internal IReadOnlyList<string> Libraries { get; init; } = [];

    /// <summary>
    /// Whether a finding of the rule says that something is not there, such as code that can still complete a call. In a damaged
    /// dump it can be among what was lost, of the runtime's own records too, so a finding there has low confidence and says so.
    /// </summary>
    internal bool FindsWhatIsMissing { get; init; }

    /// <summary>
    /// Whether the rule looks at what threads wait for, such as a lock and who holds it, so that it rules nothing out in a
    /// damaged dump that lost one of those objects.
    /// </summary>
    internal bool ReadsWaits { get; init; }

    /// <summary>What the rule detects and when it can be wrong, in one paragraph.</summary>
    public required string Description { get; init; }

    /// <summary>Template of the finding sentence, with one placeholder per message argument.</summary>
    public required CompositeFormat MessageFormat { get; init; }

    /// <summary>
    /// Other templates a finding of this rule may use, when its wording depends on what the rule found. Wording goes
    /// in a template, never in an argument, so that each argument stays a value a viewer can link to its evidence.
    /// </summary>
    public IReadOnlyList<CompositeFormat> OtherMessageFormats { get; init; } = [];

    /// <summary><see cref="MessageFormat"/> and then <see cref="OtherMessageFormats"/>.</summary>
    public IEnumerable<CompositeFormat> MessageFormats => [MessageFormat, .. OtherMessageFormats];

    /// <summary>Documentation page of the rule.</summary>
    public Uri HelpUri => new($"https://github.com/dudikeleti/DumpMiner/blob/master/docs/rules/{Id}.md");

    /// <summary>
    /// What to do about a finding of the rule, from the "What to do" section of its documentation page; null for a
    /// rule without one. Markdown: paragraphs, bulleted lists and inline code, one line per paragraph and list item.
    /// </summary>
    public string? WhatToDo => RuleDocumentation.Section(Id, RuleDocumentation.WhatToDo);

    /// <summary>
    /// When a finding of the rule can be wrong, or the rule can miss its problem, from the "When it can be wrong"
    /// section of its documentation page; null for a rule without one. Markdown, as <see cref="WhatToDo"/>.
    /// </summary>
    public string? WhenItCanBeWrong => RuleDocumentation.Section(Id, RuleDocumentation.WhenItCanBeWrong);

    /// <summary>
    /// What the rule's findings that are facts worth knowing (role info) are, what to do about them and when they can be
    /// wrong, from the sections of its documentation page about them; null for a rule whose page has none, whose facts
    /// read as its other findings do.
    /// </summary>
    public RuleFactHelp? Fact => RuleDocumentation.Section(Id, RuleDocumentation.Fact) is { } description
        ? new RuleFactHelp
        {
            Description = description,
            WhatToDo = RuleDocumentation.Section(Id, RuleDocumentation.WhatToDoAboutFact),
            WhenItCanBeWrong = RuleDocumentation.Section(Id, RuleDocumentation.WhenFactCanBeWrong),
        }
        : null;

    [GeneratedRegex("^DM[0-9]{4}$")]
    private static partial Regex RuleId();

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    internal static partial Regex KebabCase();
}
