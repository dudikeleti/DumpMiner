// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Analysis;
using DumpMiner.Serialization;

namespace DumpMiner.Evaluation;

/// <summary>How one corpus case scored: every finding with its verdict, and every expected finding with who found it.</summary>
public sealed record CaseResult
{
    /// <summary>Case ID.</summary>
    public required string Case { get; init; }

    /// <summary>Scenario name.</summary>
    public required string Scenario { get; init; }

    /// <summary>Operating system the dump was taken on.</summary>
    public required string Os { get; init; }

    /// <summary>Target framework of the scenario.</summary>
    public required string TargetFramework { get; init; }

    /// <summary>
    /// Whether the analysis covered everything: a partial analysis is scored, with the rules that failed counted as
    /// failures and the rules that could not decide left out; a failed one is not.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the case could not be analysed; null when it was. A failed case is left out of every count.</summary>
    public required string? Error { get; init; }

    /// <summary>Every finding of the analysis, in report order, with how it scored.</summary>
    public required IReadOnlyList<ScoredFinding> Findings { get; init; }

    /// <summary>Every expected finding of the labels, with the rules that found and missed it.</summary>
    public required IReadOnlyList<ExpectedResult> Expected { get; init; }

    /// <summary>What each rule concluded on this case and how that scored.</summary>
    public required IReadOnlyList<RuleCaseResult> Rules { get; init; }

    /// <summary>Every labelled crash of the dump, with how the analysis named what was null or zero there; empty when the labels have none.</summary>
    public required IReadOnlyList<CrashResult> Crashes { get; init; }

    /// <summary>In how many crashes the search for what was null or zero ended with an error in DumpMiner itself, so that nothing is known of its answer.</summary>
    public required int FailedSearches { get; init; }

    /// <summary>
    /// Whether the analysis of the case ran to its end: it is complete, or partial only because rules could not decide,
    /// as rules that do not read .NET Framework's data cannot there. A rule or a search that failed or was cancelled did not.
    /// </summary>
    public bool Finished() => FailedSearches == 0 && Status switch
    {
        AnalysisStatus.Complete => true,
        AnalysisStatus.Partial => Rules.Any(static r => r.Outcome == RuleOutcome.Inconclusive) && !Rules.Any(static r => r.Outcome is RuleOutcome.Failed or RuleOutcome.Cancelled),
        _ => false,
    };
}

/// <summary>A finding of the analysis and its verdict against the labels.</summary>
public sealed record ScoredFinding
{
    /// <summary>Finding ID within the analysis report, such as <c>F1</c>.</summary>
    public required string FindingId { get; init; }

    /// <summary>Rule that reported the finding.</summary>
    public required string RuleId { get; init; }

    /// <summary>Problem category of the finding.</summary>
    public required string Problem { get; init; }

    /// <summary>Subjects the finding names.</summary>
    public required IReadOnlyList<Subject> Subjects { get; init; }

    /// <summary>How the finding compares with the labels.</summary>
    public required FindingVerdict Verdict { get; init; }
}

/// <summary>How a finding compares with the labels of its case.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<FindingVerdict>))]
public enum FindingVerdict
{
    /// <summary>Matches an expected finding: a true positive.</summary>
    Hit,

    /// <summary>Matches an expected finding the same rule already matched; neither right nor wrong.</summary>
    Duplicate,

    /// <summary>Matches a tolerated finding: correct, but not required.</summary>
    Tolerated,

    /// <summary>Has an expected or tolerated problem but does not name every labelled subject: a false positive.</summary>
    WrongSubjects,

    /// <summary>Has a problem the case neither expects nor tolerates: a false positive.</summary>
    Unexpected,
}

/// <summary>An expected finding and the rules that found or missed it.</summary>
public sealed record ExpectedResult
{
    /// <summary>Problem category.</summary>
    public required string Problem { get; init; }

    /// <summary>Subjects a matching finding must name.</summary>
    public required IReadOnlyList<Subject> Subjects { get; init; }

    /// <summary>Rules whose findings matched it.</summary>
    public required IReadOnlyList<string> FoundBy { get; init; }

    /// <summary>Rules for this problem that ran and did not match it.</summary>
    public required IReadOnlyList<string> MissedBy { get; init; }
}

/// <summary>What one rule concluded on one case, and its counts there.</summary>
public sealed record RuleCaseResult
{
    /// <summary>Rule ID.</summary>
    public required string RuleId { get; init; }

    /// <summary>The rule's problem category.</summary>
    public required string Problem { get; init; }

    /// <summary>The rule's outcome in the analysis report.</summary>
    public required RuleOutcome Outcome { get; init; }

    /// <summary>The rule's counts on this case; all zero when the rule did not apply.</summary>
    public required Counts Counts { get; init; }
}
