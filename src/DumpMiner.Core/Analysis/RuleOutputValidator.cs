// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;

namespace DumpMiner.Analysis;

/// <summary>
/// Checks that a rule's result keeps the report consistent: the rule returns exactly the findings it created, and
/// every ID they use exists. A rule that breaks this is reported as failed instead of corrupting the report.
/// </summary>
internal static class RuleOutputValidator
{
    public static string? Validate(RuleResult result, RuleContext context, AnalysisState state)
    {
        HashSet<string> cited = new(StringComparer.Ordinal);
        string? error = result.Value switch
        {
            null => "it returned no result.",
            Detected { Findings: null } or Detected { Links: null } or Detected { ReportedBy: null } => "Detected has a null list.",
            Detected { Findings.Count: 0, ReportedBy.Count: 0 } => "Detected has no findings; return RuledOut instead.",
            Detected { ReportedBy.Count: > 0, Note: var note } when string.IsNullOrWhiteSpace(note) => "Detected cites findings that already report the problem but has no note.",
            Detected { ReportedBy.Count: 0, Note: not null } => "Detected has a note but cites no finding that already reports the problem.",
            Detected detected => Findings(detected, context, state, cited),
            RuledOut { EvidenceIds: null } or RuledOut { Subjects: null } => "RuledOut has a null list.",
            RuledOut ruledOut when ruledOut.EvidenceIds.Any(static id => id is null) || ruledOut.Subjects.Any(static subject => subject is null) => "RuledOut has a null item.",
            RuledOut { Reason: var reason } when string.IsNullOrWhiteSpace(reason) => "RuledOut has no reason.",
            RuledOut ruledOut => NoFindings(context) ?? Cite(ruledOut.EvidenceIds, context, cited),
            Inconclusive { EvidenceIds: var ids } when ids is null || ids.Any(static id => id is null) => "Inconclusive has a null list or item.",
            Inconclusive inconclusive => NoFindings(context) ?? Cite(inconclusive.EvidenceIds, context, cited),
            NotApplicable { Reason: var reason } when string.IsNullOrWhiteSpace(reason) => "NotApplicable has no reason.",
            _ => NoFindings(context),
        };

        return error
            ?? (context.AddedEvidence.Select(e => e.Id).FirstOrDefault(id => !cited.Contains(id)) is { } uncited ? $"evidence {uncited} was added but not cited." : null)
            ?? Serializable(context);
    }

    // A null where the contract requires a value, or a value only reading may produce (an open enum's Unknown,
    // UnknownEvidence), would otherwise surface only when the whole report is written.
    private static string? Serializable(RuleContext context)
    {
        try
        {
            foreach (Finding finding in context.CreatedFindings)
            {
                JsonSerializer.Serialize(Stream.Null, finding, AnalysisJsonContext.Checked.GetTypeInfo<Finding>());
            }

            foreach ((string _, Evidence evidence) in context.AddedEvidence)
            {
                JsonSerializer.Serialize(Stream.Null, evidence, AnalysisJsonContext.Checked.GetTypeInfo<Evidence>());
            }

            return null;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return $"it does not fit the report format: {ex.Message}";
        }
    }

    private static string? Findings(Detected detected, RuleContext context, AnalysisState state, HashSet<string> cited)
    {
        IReadOnlyList<Finding> created = context.CreatedFindings;
        if (detected.Findings.Count != created.Count)
        {
            return $"it created {created.Count} findings and returned {detected.Findings.Count}.";
        }

        for (int i = 0; i < created.Count; i++)
        {
            Finding finding = detected.Findings[i];
            if (!ReferenceEquals(finding, created[i]))
            {
                return $"finding {i + 1} is not the one RuleContext.CreateFinding returned at that position.";
            }

            string? error = Cite(finding.EvidenceIds, context, cited)
                ?? Cite([.. finding.Message.Arguments.Select(a => a.EvidenceId).OfType<string>()], context, cited);
            if (error is not null)
            {
                return error;
            }
        }

        HashSet<string> earlier = [.. state.Findings.Select(f => f.Id)];
        HashSet<string> reportedBy = new(StringComparer.Ordinal);
        foreach (string? id in detected.ReportedBy)
        {
            if (id is null || !earlier.Contains(id))
            {
                return $"ReportedBy names {id ?? "null"}, which is not a finding of a rule that ran earlier.";
            }

            if (!reportedBy.Add(id))
            {
                return $"ReportedBy names {id} twice.";
            }
        }

        HashSet<string> known = [.. earlier, .. created.Select(f => f.Id)];
        foreach (CausalLink? link in detected.Links)
        {
            if (link is null)
            {
                return "Detected has a null link.";
            }

            if (!known.Contains(link.From) || !known.Contains(link.To))
            {
                return $"link {link.From} -> {link.To} names an unknown finding.";
            }
        }

        return null;
    }

    private static string? NoFindings(RuleContext context) =>
        context.CreatedFindings.Count > 0 ? $"it created {context.CreatedFindings.Count} findings but did not report them." : null;

    private static string? Cite(IReadOnlyList<string> evidenceIds, RuleContext context, HashSet<string> cited)
    {
        foreach (string id in evidenceIds)
        {
            if (!context.Knows(id))
            {
                return $"evidence {id} does not exist.";
            }

            cited.Add(id);
        }

        return null;
    }
}
