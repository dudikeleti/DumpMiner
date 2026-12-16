// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Rules;

namespace DumpMiner.Tests.Corpus;

/// <summary>Checks DM0012 against the labels and facts of every corpus dump.</summary>
public sealed class ExceptionStormRuleTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void DM0012_reports_only_labelled_problems(string id)
    {
        var corpusCase = CorpusCase.Load(id);

        AnalysisReport report = Analyze(corpusCase, "DM0012");

        Assert.Equal(AnalysisStatus.Complete, report.Status);
        var problems = report.Rules.Select(r => r.Problem).ToHashSet();
        var allowed = corpusCase.Expected.Concat(corpusCase.Tolerated).Where(f => problems.Contains(f.Problem)).ToList();
        Assert.All(report.Findings, finding => Assert.Contains(allowed, label => label.IsMatchedBy(finding)));
        Assert.All(corpusCase.Expected.Where(f => problems.Contains(f.Problem)), label => Assert.Contains(report.Findings, label.IsMatchedBy));
        Assert.All(report.Rules, run => Assert.Equal(run.FindingIds.Count > 0 ? RuleOutcome.Found : RuleOutcome.RuledOut, run.Outcome));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_storm_counts_the_dropped_exceptions_apart_from_those_still_referenced(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        JsonObject facts = corpusCase.Facts;
        if (facts["dropped"] is not { } droppedFact)
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase, "DM0001", "DM0012");

        // The import's storm, the wrapped one, then the refreshes whose tasks wrapped theirs: the most first.
        string type = facts["exceptionType"]!.GetValue<string>();
        string method = facts["throwingMethod"]!.GetValue<string>();
        JsonNode wrapped = facts["wrapped"]!;
        JsonNode timedOut = facts["timedOut"]!;
        Finding[] storms = [.. report.Findings.Where(f => f.RuleId == "DM0012")];
        Assert.Equal(3, storms.Length);
        Assert.Equal([Subject.Type(type), Subject.Method(method)], storms[0].Subjects);
        Assert.Equal([Subject.Type(wrapped["exceptionType"]!.GetValue<string>()), Subject.Method(wrapped["throwingMethod"]!.GetValue<string>())], storms[1].Subjects);
        Assert.Equal([Subject.Type(timedOut["exceptionType"]!.GetValue<string>()), Subject.Method(timedOut["throwingMethod"]!.GetValue<string>())], storms[2].Subjects);
        Assert.All(storms, f => Assert.Equal((FindingRole.Cause, Severity.Medium, Confidence.Medium), (f.Role, f.Severity, f.Confidence)));

        // Every exception of the import's storm is dropped or still referenced: by the list of the first errors, or by
        // the threads throwing one. A stale address of a dropped exception left on a stack would make it look referenced.
        Finding storm = storms[0];
        int dropped = droppedFact.GetValue<int>();
        int[] backingOff = [.. facts["backingOff"]!["managedThreadIds"]!.AsArray().Select(n => n!.GetValue<int>())];
        int referenced = facts["kept"]!.GetValue<int>() + backingOff.Length;
        double counted = Counter(report, storm, "dropped-exceptions");
        double live = Counter(report, storm, "live-exceptions");
        Assert.Equal(dropped + referenced, counted + live);
        Assert.InRange(counted, dropped - (dropped / 100), dropped);

        double allocated = Counter(report, storm, "allocated-since-collection");
        Assert.Equal("{0} {1} objects were thrown in {2} and dropped since the last garbage collection, one for every {3} the process allocated since then.", storm.Message.Template);
        Assert.Equal(
            $"{counted.ToString("N0", CultureInfo.InvariantCulture)} {type} objects were thrown in {method} and dropped since the last garbage collection, "
                + $"one for every {HeapFindings.Bytes((long)allocated / (long)counted)} the process allocated since then.",
            storm.Message.Text);

        // A sample of the dropped exceptions, and the exceptions of the threads still throwing one, which DM0001 cites too.
        Finding inFlight = Assert.Single(report.Findings, f => f.RuleId == "DM0001" && f.Subjects.Contains(Subject.Method(method)));
        var exceptions = storm.EvidenceIds.Where(e => report.Evidence[e] is ExceptionEvidence).ToList();
        Assert.All(exceptions, e => Assert.Equal(type, ((ExceptionEvidence)report.Evidence[e]).Exception.Type));
        Assert.Equal(inFlight.EvidenceIds.Where(e => report.Evidence[e] is ExceptionEvidence).Order(), exceptions.Skip(1).Order());
        Assert.Equal(
            $"{(int)live} {type} objects thrown in {method} are still referenced, {backingOff.Length} of them by threads "
                + $"{string.Join(", ", backingOff.Order().SkipLast(1))} and {backingOff.Max()}, which are throwing them",
            report.Evidence[storm.EvidenceIds[1]].Title);

        // The wrapped exceptions are one storm, counted by the exceptions the import threw, with the parser's inside;
        // the refreshes' exceptions count by themselves, since what wraps them was never thrown.
        Finding outer = storms[1];
        Assert.Equal(wrapped["dropped"]!.GetValue<int>(), Counter(report, outer, "dropped-exceptions"));
        Assert.Equal(0, Counter(report, outer, "live-exceptions"));
        ExceptionDetail sample = Assert.Single(outer.EvidenceIds.Select(e => report.Evidence[e]).OfType<ExceptionEvidence>()).Exception;
        Assert.Equal((wrapped["exceptionType"]!.GetValue<string>(), wrapped["innerType"]!.GetValue<string>()), (sample.Type, sample.InnerException?.Type));
        Assert.Equal(timedOut["dropped"]!.GetValue<int>(), Counter(report, storms[2], "dropped-exceptions"));

        // Every storm cites the same measure of what the process allocated.
        Assert.Single(storms.Select(f => f.EvidenceIds[2]).Distinct());
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Exceptions_dropped_before_the_last_collection_or_spread_over_methods_are_ruled_out(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        JsonObject facts = corpusCase.Facts;
        if (!corpusCase.Parsed.Scenario.TrapFor.Contains("exception-storm"))
        {
            return;
        }

        RuleRun run = Assert.Single(Analyze(corpusCase, "DM0012").Rules);

        Assert.Equal(RuleOutcome.RuledOut, run.Outcome);
        if (facts["evicted"] is { } evicted)
        {
            Assert.Contains($"the {HeapFindings.Count(evicted.GetValue<int>())} unreachable exceptions of older generations were thrown before it.", run.Message, StringComparison.Ordinal);
        }

        if (facts["thrownPerPlace"] is { } perPlace)
        {
            Assert.StartsWith($"At most {HeapFindings.Count(perPlace.GetValue<int>())} ", run.Message, StringComparison.Ordinal);
            Assert.Contains(
                facts["thrown"]!.AsArray(),
                place => run.Subjects.SequenceEqual([Subject.Type(place!["exceptionType"]!.GetValue<string>()), Subject.Method(place["throwingMethod"]!.GetValue<string>())]));
        }
    }

    private static AnalysisReport Analyze(CorpusCase corpusCase, params string[] rules) =>
        AnalysisRunner.CreateDefault().Analyze(
            corpusCase.DumpPath,
            new AnalysisOptions { RuleIds = rules.ToHashSet(), Dump = corpusCase.OpenOptions },
            TestContext.Current.CancellationToken);

    private static double Counter(AnalysisReport report, Finding finding, string name) =>
        finding.EvidenceIds.Select(id => report.Evidence[id]).OfType<CounterEvidence>().Single(c => c.Name == name).Value;
}
