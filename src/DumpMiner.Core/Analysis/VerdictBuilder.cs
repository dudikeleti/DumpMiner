// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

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

    public static Verdict Build(IReadOnlyList<Finding> findings, IReadOnlyList<RuleRun> runs)
    {
        if (findings.Count == 0)
        {
            int ruledOut = runs.Count(r => r.Outcome == RuleOutcome.RuledOut);
            int notChecked = runs.Count(r => r.Outcome is not (RuleOutcome.RuledOut or RuleOutcome.Found));
            string text = notChecked > 0
                ? string.Create(CultureInfo.InvariantCulture, $"No known problem was found. Ruled out {ruledOut} of {runs.Count} problems; {notChecked} not checked.")
                : string.Create(CultureInfo.InvariantCulture, $"No known problem was found. Ruled out {ruledOut} of {runs.Count} problems.");

            return new Verdict { Kind = VerdictKind.NoFindings, Text = text, FindingIds = [] };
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
