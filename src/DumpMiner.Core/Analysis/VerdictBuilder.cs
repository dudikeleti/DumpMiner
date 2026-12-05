// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using DumpMiner.Dumps;

namespace DumpMiner.Analysis;

/// <summary>Writes the verdict from findings with fixed templates, so it is reproducible and never invented.</summary>
internal static class VerdictBuilder
{
    public static Verdict NotAnalyzed(DumpSummary dump)
    {
        string reason = dump.Runtimes.FirstOrDefault(r => r.Error is not null)?.Error is { } error
            ? $"no .NET runtime in it could be opened ({error.TrimEnd('.')})"
            : "it contains no .NET runtime";
        return new Verdict { Kind = VerdictKind.NotAnalyzed, Text = $"The dump could not be analysed: {reason}.", FindingIds = [] };
    }

    public static Verdict Build(IReadOnlyList<Finding> findings, IReadOnlyList<RuleRun> runs, HeapState heap)
    {
        if (findings.Count == 0)
        {
            int ruledOut = runs.Count(r => r.Outcome == RuleOutcome.RuledOut);
            int undecided = runs.Count(r => r.Outcome == RuleOutcome.Inconclusive);
            int notChecked = runs.Count(r => r.Outcome is not (RuleOutcome.RuledOut or RuleOutcome.Found or RuleOutcome.Inconclusive));
            string tally = notChecked > 0
                ? string.Create(CultureInfo.InvariantCulture, $"Ruled out {ruledOut} of {runs.Count} problems; {notChecked} not checked.")
                : string.Create(CultureInfo.InvariantCulture, $"Ruled out {ruledOut} of {runs.Count} problems.");
            if (undecided == 0)
            {
                return new Verdict { Kind = VerdictKind.NoFindings, Text = $"No known problem was found. {tally}", FindingIds = [] };
            }

            // The rules analyse one runtime, and its heap state maps every heap access to the same shortfall.
            OutcomeReason shortfall = runs.First(r => r.Outcome == RuleOutcome.Inconclusive).ReasonCode
                ?? throw new UnreachableException("The runner gives every inconclusive rule a reason.");
            string remedy = heap.Remedy(shortfall) is { } sentence ? $" {sentence}" : string.Empty;
            return new Verdict
            {
                Kind = VerdictKind.Inconclusive,
                Text = string.Create(CultureInfo.InvariantCulture, $"Inconclusive. No known problem was found, but {undecided} of {runs.Count} problems could not be ruled out, because {heap.Explain(shortfall)}. {tally}{remedy}"),
                FindingIds = [],
            };
        }

        Finding best = findings
            .OrderBy(f => f.Role)
            .ThenByDescending(f => f.Confidence)
            .ThenByDescending(f => f.Severity)
            .First();
        string others = (findings.Count - 1) switch
        {
            0 => string.Empty,
            1 => " There is 1 other finding.",
            int n => string.Create(CultureInfo.InvariantCulture, $" There are {n} other findings."),
        };

        return best is { Role: FindingRole.Cause, Confidence: Confidence.High }
            ? new Verdict { Kind = VerdictKind.Diagnosed, Text = best.Message.Text + others, FindingIds = [best.Id] }
            : new Verdict { Kind = VerdictKind.Inconclusive, Text = $"Inconclusive. Best lead: {best.Message.Text}{others}", FindingIds = [best.Id] };
    }
}
