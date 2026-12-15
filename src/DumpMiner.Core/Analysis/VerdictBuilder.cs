// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using DumpMiner.Dumps;
using static DumpMiner.Reporting.MarkdownReportWriter;

namespace DumpMiner.Analysis;

/// <summary>Writes the verdict from findings with fixed templates, so it is reproducible and never invented.</summary>
internal static class VerdictBuilder
{
    // Names the DAC by what it does, for readers who have never heard of it.
    private const string Dac = "the DAC for the .NET build in the dump, the file DumpMiner reads that runtime with";

    private const string NotTheDump = "This is not a problem with the dump.";

    // The same for a runtime other than the one the rules analysed.
    private const string ItsDac = "its DAC, the file DumpMiner reads it with,";

    public static Verdict NotAnalyzed(DumpSummary dump)
    {
        string text = dump.Runtimes.FirstOrDefault(r => r.Error is not null) switch
        {
            // NativeAOT compiles a .NET program to native code with a runtime of its own, which ClrMD cannot read.
            null => "The dump could not be analysed: it holds no CoreCLR or .NET Framework runtime, the runtimes DumpMiner reads. A native program has none, and neither has a .NET program published with NativeAOT.",
            // Readers take an unanalysed dump for a damaged one; each text says what would let the analysis run instead.
            // Only DacNotFound names the dump as a possible cause, because a dump cut short is reported that way; where
            // the DAC was there to be had, the text says outright that the dump is not at fault.
            { ErrorCode: RuntimeOpenError.DacUnavailableOffline } =>
                $"The dump was not analysed: this machine does not have {Dac}, and downloads are off. {NotTheDump} Allowing the download, or opening the dump on a machine with the same .NET build, such as the one that made it, can let DumpMiner analyse it.",
            { ErrorCode: RuntimeOpenError.DacNotFound } =>
                $"The dump was not analysed: neither this machine nor the symbol servers have {Dac}. That happens with a .NET build that Microsoft did not publish, such as one built from source, and then a machine with the same build can analyse the dump; it also happens with a dump that was cut short or damaged, so check that the dump is complete.",
            { ErrorCode: RuntimeOpenError.DacFetchFailed } =>
                $"The dump was not analysed: {Dac}, could not be downloaded, or its downloaded copy could not be used. {NotTheDump} Opening it again once this machine can reach the symbol server, the site DumpMiner downloads the DAC from (it sends only the runtime's build ID), or on a machine with the same .NET build, can let DumpMiner analyse it.",
            { ErrorCode: RuntimeOpenError.DacSignatureRejected } => $"The dump was not analysed: {Dac}, failed the signature check, so DumpMiner did not load it. {NotTheDump}",
            { ErrorCode: RuntimeOpenError.CrossPlatform } => $"The dump was not analysed: it comes from another operating system, and {Dac}, runs only there. Analyse it on that operating system.",
            { ErrorCode: RuntimeOpenError.CrossArchitecture } runtime => CrossArchitecture(dump, runtime.Kind),
            { ErrorCode: RuntimeOpenError.NoManagedHeap } =>
                "The dump was not analysed: the .NET runtime in it has no managed heap that DumpMiner could read. Either the runtime had not started, or not finished starting, when the dump was written, or the dump lacks or damages its memory; if the process was already running .NET code, capture the dump again.",
            { Error: var error } => $"The dump could not be analysed: no .NET runtime in it could be opened ({error!.TrimEnd('.')}).",
        };
        return new Verdict { Kind = VerdictKind.NotAnalyzed, Text = text, FindingIds = [] };
    }

    // The systems and architectures DumpMiner is published for; each build reads the dumps of its own architecture.
    private static readonly HashSet<(DumpOS, string)> Published = [(DumpOS.Windows, "X64"), (DumpOS.Linux, "X64"), (DumpOS.MacOS, "Arm64")];

    private static string CrossArchitecture(DumpSummary dump, RuntimeKind kind)
    {
        string architecture = dump.Architecture switch
        {
            "X86" => "x86",
            "X64" => "x64",
            "Arm" => "32-bit Arm",
            var other => other,
        };
        string system = dump.OS switch
        {
            DumpOS.Windows => "Windows",
            DumpOS.Linux => "Linux",
            DumpOS.MacOS => "macOS",
            _ => "its operating system",
        };
        string instead = Published.Contains((dump.OS, dump.Architecture))
            ? $"The DumpMiner for {system} on {architecture} can analyse it."
            : kind == RuntimeKind.Framework
                ? $"No DumpMiner is published for {system} on {architecture}, but a debugger that runs as {architecture}, such as WinDbg, can analyse it with the SOS extension."
                : $"No DumpMiner is published for {system} on {architecture}, but Microsoft publishes dotnet-dump for {architecture}, which can analyse it where {architecture} programs run.";
        return $"The dump was not analysed: its process ran as {architecture}, and DumpMiner reads the .NET runtime in it only with a DAC, a file of the .NET build that runs as DumpMiner itself does and reads {architecture}; none was found for this build. {NotTheDump} {instead}";
    }

    /// <summary>The verdict on <paramref name="dump"/>, whose first runtime that opened the rules analysed.</summary>
    public static Verdict Build(IReadOnlyList<Finding> findings, IReadOnlyList<RuleRun> runs, DumpSummary dump)
    {
        Undecided? undecided = Undecided.Of(runs, HeapState.Of(dump));
        string scope = Scope(dump);
        if (findings.Count == 0)
        {
            int ruledOut = runs.Count(r => r.Outcome == RuleOutcome.RuledOut);
            int notChecked = runs.Count(r => r.Outcome is not (RuleOutcome.RuledOut or RuleOutcome.Found or RuleOutcome.Inconclusive));
            string tally = notChecked > 0
                ? string.Create(CultureInfo.InvariantCulture, $"Ruled out {ruledOut} of {runs.Count} problems; {notChecked} not checked.")
                : string.Create(CultureInfo.InvariantCulture, $"Ruled out {ruledOut} of {runs.Count} problems.");
            return undecided is { Clause: var clause, Remedy: var remedy }
                ? new Verdict { Kind = VerdictKind.Inconclusive, Text = $"Inconclusive. No known problem was found, but {clause}. {tally}{remedy}{scope}", FindingIds = [] }
                : new Verdict { Kind = VerdictKind.NoFindings, Text = $"No known problem was found. {tally} Only the problems the rules look for were checked, so this does not show that the process is healthy.{scope}", FindingIds = [] };
        }

        Finding best = findings
            .OrderBy(f => f.Role)
            .ThenByDescending(f => f.Confidence)
            .ThenByDescending(f => f.Severity)
            .First();
        // Another rule's finding about exactly the lead's subjects, such as one exception seen by two rules, is the same
        // problem: counting it would send the reader looking for a second one.
        string others = findings.Count(f => f != best && !SameSubjects(f, best)) switch
        {
            0 => string.Empty,
            1 => " There is 1 other finding.",
            int n => string.Create(CultureInfo.InvariantCulture, $" There are {n} other findings."),
        };
        string rest = (undecided is { Clause: var undecidedClause, Remedy: var undecidedRemedy } ? $"{others} {undecidedClause}.{undecidedRemedy}" : others) + scope;

        return best is { Role: FindingRole.Cause, Confidence: Confidence.High }
            ? new Verdict { Kind = VerdictKind.Diagnosed, Text = best.Message.Text + rest, FindingIds = [best.Id] }
            : new Verdict { Kind = VerdictKind.Inconclusive, Text = $"{LeadOf(best)}, not proven: {best.Message.Text} {WhyNotProven(best)}{rest}", FindingIds = [best.Id] };
    }

    // The rules analyse one runtime, and a verdict that does not say which would pass for the whole process: with more
    // than one, it names the one they checked and says what became of each other one.
    private static string Scope(DumpSummary dump)
    {
        if (dump.Runtimes.Count < 2 || dump.Runtimes.Index().FirstOrDefault(r => r.Item.Error is null) is not (var analysed, { } checkedRuntime))
        {
            return string.Empty;
        }

        IEnumerable<string> others = dump.Runtimes.Index().Where(r => r.Index != analysed).Select(r => $" The process also loaded {RuntimeName(r.Item)}, {Unchecked(r.Item)}.");
        return $" The rules checked only {RuntimeName(checkedRuntime)}.{string.Concat(others)}";
    }

    private static string Unchecked(RuntimeSummary runtime) => runtime switch
    {
        { Error: null } => "which they do not check",
        // The DAC answers alike for a runtime that never started and for one whose memory the dump lacks, so the text
        // gives both.
        { ErrorCode: RuntimeOpenError.NoManagedHeap } =>
            "which has no managed heap that DumpMiner could read: either it was loaded but not started, or not finished starting, when the dump was written, or the dump lacks or damages its memory",
        { ErrorCode: RuntimeOpenError.CrossPlatform } => $"which DumpMiner could not read, because {ItsDac} runs only on the operating system the dump comes from",
        { ErrorCode: RuntimeOpenError.CrossArchitecture } => $"which DumpMiner could not read, because {ItsDac} cannot run in this process, which has another architecture",
        { ErrorCode: RuntimeOpenError.DacNotFound } => $"which DumpMiner could not read, because neither this machine nor the symbol servers have {ItsDac.TrimEnd(',')}",
        { ErrorCode: RuntimeOpenError.DacUnavailableOffline } => $"which DumpMiner could not read, because this machine does not have {ItsDac} and downloads are off",
        { ErrorCode: RuntimeOpenError.DacFetchFailed } => $"which DumpMiner could not read, because {ItsDac} could not be downloaded, or its downloaded copy could not be used",
        { ErrorCode: RuntimeOpenError.DacSignatureRejected } => $"which DumpMiner could not read, because {ItsDac} failed the signature check",
        { Error: var error } => $"which DumpMiner could not read: {ItsDac} could not open it ({error!.TrimEnd('.')})",
    };

    private static bool SameSubjects(Finding a, Finding b) =>
        a.Subjects.Count > 0 && a.Subjects.ToHashSet().SetEquals(b.Subjects);

    // A cause the rule is not sure of is still the likely one: "inconclusive" before it read as if the checks knew nothing.
    private static string LeadOf(Finding lead) => lead.Role == FindingRole.Cause ? "Likely cause" : "Best lead";

    // A lead reads like a diagnosis unless the verdict says what keeps it from being one: the rule's own doubt, when it
    // says.
    private static string WhyNotProven(Finding lead) => lead switch
    {
        { Role: FindingRole.Cause, Doubt: { } doubt } => doubt,
        { Role: FindingRole.Cause, Confidence: Confidence.Low } => "It rests on a pattern that other explanations fit as well.",
        { Role: FindingRole.Cause } => "The evidence fits it, but does not rule out every other explanation.",
        { Role: FindingRole.Mechanism } => "It shows how the process failed, but no check found the cause.",
        { Role: FindingRole.Symptom } => "It shows what went wrong, but no check found the cause.",
        { Role: FindingRole.Contributing } => "It makes a failure worse or more likely, but no check found the cause.",
        { Role: FindingRole.Separate } => "It is a problem of its own, and no check found the cause of a failure.",
        { Role: FindingRole.Info } => "It is a fact worth knowing, not a problem.",
        _ => "No check proved it to be the cause.",
    };

    private readonly record struct Undecided(string Clause, string Remedy)
    {
        private const int NamedFailures = 3;

        public static Undecided? Of(IReadOnlyList<RuleRun> runs, HeapState heap)
        {
            List<string> clauses = [];
            List<string> remedies = [];
            int inconclusive = runs.Count(r => r.Outcome == RuleOutcome.Inconclusive);
            if (inconclusive > 0)
            {
                // The rules analyse one runtime, and its heap state maps every heap access to the same shortfall; rules
                // that read the process's memory map can add a second one.
                List<OutcomeReason> shortfalls = [.. runs
                    .Where(static r => r.Outcome == RuleOutcome.Inconclusive)
                    .Select(static r => r.ReasonCode ?? throw new UnreachableException("The runner gives every inconclusive rule a reason."))
                    .Distinct()];
                clauses.Add(string.Create(CultureInfo.InvariantCulture, $"{inconclusive} of {runs.Count} problems could not be checked fully and may be present, because {string.Join(", and ", shortfalls.Select(heap.Explain))}"));
                remedies.AddRange(shortfalls.Select(heap.Remedy).OfType<string>().Distinct());
            }

            // A rule cut off by the time limit or an engine crash was never decided either, so the verdict must not read as clean.
            int timedOut = runs.Count(r => r.ReasonCode == OutcomeReason.TimeLimit);
            if (timedOut > 0)
            {
                clauses.Add(string.Create(CultureInfo.InvariantCulture, $"{timedOut} of {runs.Count} problems were not checked, because the analysis ran past its time limit"));
                remedies.Add("To check them, analyse the dump again with a larger time limit, or with only the rules that were cut off.");
            }

            int crashed = runs.Count(r => r.ReasonCode == OutcomeReason.EngineCrashed);
            if (crashed > 0)
            {
                clauses.Add(string.Create(CultureInfo.InvariantCulture, $"{crashed} of {runs.Count} problems were not checked, because the analysis engine stopped, usually because the runtime's DAC crashed on a damaged dump"));
                remedies.Add("Analysing the dump again with only the rules that did not run may check them.");
            }

            // A rule that threw, or that the caller cancelled, did not decide its problem either.
            string[] failed = [.. runs.Where(static r => r.Outcome == RuleOutcome.Failed && !StoppedByLimitOrCrash(r)).Select(static r => r.RuleId)];
            if (failed.Length > 0)
            {
                string names = failed switch
                {
                    [var only] => $"rule {only}",
                    { Length: <= NamedFailures } => $"rules {string.Join(", ", failed[..^1])} and {failed[^1]}",
                    _ => string.Create(CultureInfo.InvariantCulture, $"rules {string.Join(", ", failed[..NamedFailures])} and {failed.Length - NamedFailures} others"),
                };
                clauses.Add(string.Create(CultureInfo.InvariantCulture, $"{failed.Length} of {runs.Count} problems were not checked, because {names} failed"));
            }

            int cancelled = runs.Count(static r => r.Outcome == RuleOutcome.Cancelled && !StoppedByLimitOrCrash(r));
            if (cancelled > 0)
            {
                clauses.Add(string.Create(CultureInfo.InvariantCulture, $"{cancelled} of {runs.Count} problems were not checked, because the analysis was cancelled"));
            }

            return clauses.Count == 0 ? null : new(string.Join(", and ", clauses), string.Concat(remedies.Select(r => $" {r}")));
        }

        private static bool StoppedByLimitOrCrash(RuleRun run) => run.ReasonCode is OutcomeReason.TimeLimit or OutcomeReason.EngineCrashed;
    }
}
