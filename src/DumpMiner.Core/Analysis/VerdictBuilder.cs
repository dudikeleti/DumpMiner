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
        Undecided? undecided = Undecided.Of(runs, heap);
        if (findings.Count == 0)
        {
            int ruledOut = runs.Count(r => r.Outcome == RuleOutcome.RuledOut);
            int notChecked = runs.Count(r => r.Outcome is not (RuleOutcome.RuledOut or RuleOutcome.Found or RuleOutcome.Inconclusive));
            string tally = notChecked > 0
                ? string.Create(CultureInfo.InvariantCulture, $"Ruled out {ruledOut} of {runs.Count} problems; {notChecked} not checked.")
                : string.Create(CultureInfo.InvariantCulture, $"Ruled out {ruledOut} of {runs.Count} problems.");
            return undecided is { Clause: var clause, Remedy: var remedy }
                ? new Verdict { Kind = VerdictKind.Inconclusive, Text = $"Inconclusive. No known problem was found, but {clause}. {tally}{remedy}", FindingIds = [] }
                : new Verdict { Kind = VerdictKind.NoFindings, Text = $"No known problem was found. {tally}", FindingIds = [] };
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
        string rest = undecided is { Clause: var undecidedClause, Remedy: var undecidedRemedy } ? $"{others} {undecidedClause}.{undecidedRemedy}" : others;

        return best is { Role: FindingRole.Cause, Confidence: Confidence.High }
            ? new Verdict { Kind = VerdictKind.Diagnosed, Text = best.Message.Text + rest, FindingIds = [best.Id] }
            : new Verdict { Kind = VerdictKind.Inconclusive, Text = $"Inconclusive. Best lead: {best.Message.Text}{rest}", FindingIds = [best.Id] };
    }

    private readonly record struct Undecided(string Clause, string Remedy)
    {
        public static Undecided? Of(IReadOnlyList<RuleRun> runs, HeapState heap)
        {
            int count = runs.Count(r => r.Outcome == RuleOutcome.Inconclusive);
            if (count == 0)
            {
                return null;
            }

            // The rules analyse one runtime, and its heap state maps every heap access to the same shortfall; rules
            // that read the process's memory map can add a second one.
            List<OutcomeReason> shortfalls = [.. runs
                .Where(static r => r.Outcome == RuleOutcome.Inconclusive)
                .Select(static r => r.ReasonCode ?? throw new UnreachableException("The runner gives every inconclusive rule a reason."))
                .Distinct()];
            string remedy = string.Join(" ", shortfalls.Select(heap.Remedy).OfType<string>().Distinct());
            return new(
                string.Create(CultureInfo.InvariantCulture, $"{count} of {runs.Count} problems could not be ruled out, because {string.Join(", and ", shortfalls.Select(heap.Explain))}"),
                remedy.Length > 0 ? $" {remedy}" : string.Empty);
        }
    }
}
