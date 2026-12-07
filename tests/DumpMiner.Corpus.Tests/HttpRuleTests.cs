// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.Corpus;

/// <summary>DM0106 on the corpus: handlers made per request and dropped, and handlers in use, kept apart on purpose, or dropped for another reason.</summary>
public sealed class HttpRuleTests
{
    // Dropped handlers that a stale pointer on a stack may keep, at most, so that they count as in use.
    private const int StaleReferences = 2;

    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Http_rules_report_only_labelled_problems(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        AnalysisReport report = Analyze(corpusCase);

        Assert.Equal(AnalysisStatus.Complete, report.Status);
        RuleRun run = Assert.Single(report.Rules);
        if (corpusCase.IsNetFramework)
        {
            Assert.Equal(RuleOutcome.NotApplicable, run.Outcome);
            return;
        }

        var allowed = corpusCase.Expected.Concat(corpusCase.Tolerated).Where(f => f.Problem == run.Problem).ToList();
        Assert.All(report.Findings, finding => Assert.Contains(allowed, label => label.IsMatchedBy(finding)));
        Assert.All(corpusCase.Expected.Where(f => f.Problem == run.Problem), label => Assert.Contains(report.Findings, label.IsMatchedBy));
        Assert.Equal(run.FindingIds.Count > 0 ? RuleOutcome.Found : RuleOutcome.RuledOut, run.Outcome);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_origin_counts_its_dropped_handlers_and_the_ones_in_use(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario is not ("http-client-per-request" or "http-client-per-request-plain"))
        {
            return;
        }

        var facts = corpusCase.Facts;
        string[] origins = [.. facts.Select(static fact => fact.Key).Where(static key => key.EndsWith("Dropped", StringComparison.Ordinal)).Select(static key => key[..^"Dropped".Length])];
        AnalysisReport report = Analyze(corpusCase);

        Assert.NotEmpty(origins);
        Assert.Equal(origins.Length, report.Findings.Count);
        foreach (string origin in origins)
        {
            string method = facts[$"{origin}Method"]!.GetValue<string>();
            string named = facts[$"{origin}Origin"]?.GetValue<string>() ?? $"the proxy {facts[$"{origin}ProxyOrigin"]}";

            // The rates' handlers connect as the service account; the others as nobody in particular.
            if (facts.ContainsKey($"{origin}Account"))
            {
                named += " (as one user or with one client certificate)";
            }

            int dropped = facts[$"{origin}Dropped"]!.GetValue<int>();
            int inUse = facts[$"{origin}InUse"]!.GetValue<int>();
            Finding finding = Assert.Single(report.Findings, f => f.Subjects.Contains(Subject.Method(method)));
            Assert.Equal([Subject.Type("System.Net.Http.HttpClient"), Subject.Method(method)], finding.Subjects);
            CounterEvidence[] counters = [.. finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<CounterEvidence>()];

            // The stack scan is conservative: a stale pointer on a stack can keep a dropped handler, which then counts as in use.
            double found = Assert.Single(counters, c => c.Name == "dropped-handlers").Value;
            Assert.InRange(found, dropped - StaleReferences, dropped);
            Assert.Equal(dropped + inUse, found + Assert.Single(counters, c => c.Name == "handlers-in-use").Value);
            int held = facts[$"{origin}Held"]!.GetValue<int>();
            Assert.InRange(Assert.Single(counters, c => c.Name == "handlers-held-by-running-method").Value, held - StaleReferences, held);
            Assert.Equal($"{found} HttpClient handlers, each with its own connection pool to {named}, were dropped: a handler made for each use, whose connections no other request reuses.", finding.Message.Text);
        }

        // The proxy's user and password, and the account the rates' handlers connect as, stay in the dump.
        string json = JsonSerializer.Serialize(report, AnalysisJsonContext.Default.AnalysisReport);
        Assert.DoesNotContain("@127.0.0.1", json, StringComparison.Ordinal);
        string[] secrets = corpusCase.Scenario == "http-client-per-request" ? ["ratesProxyUser", "ratesAccount"] : [];
        foreach (string secret in secrets)
        {
            Assert.DoesNotContain(facts[secret]!.GetValue<string>(), json, StringComparison.Ordinal);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Handlers_in_use_kept_apart_or_dropped_for_a_reason_are_ruled_out(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "http-clients-shared")
        {
            return;
        }

        var facts = corpusCase.Facts;
        AnalysisReport report = Analyze(corpusCase);

        RuleRun run = Assert.Single(report.Rules);
        Assert.Equal(RuleOutcome.RuledOut, run.Outcome);
        Match message = Regex.Match(
            run.Message!,
            $@"^At most (?<uploads>\d+) dropped HttpClient handlers that connect the same way have a connection pool to one origin, {Regex.Escape(facts["billingOrigin"]!.GetValue<string>())}; a finding needs 20\. "
            + @"(?<tenants>\d+) of the dropped handlers connect as a user or with a client certificate, and are counted only with handlers that connect the same way\. "
            + @"(?<inUse>\d+) handlers in use were not counted, since a handler in use may be shared\. "
            + @"(?<old>\d+) handlers dropped in generation 2 were not counted, since they lived long before they were dropped, as a handler replaced now and then does\. "
            + @"(?<sockets>\d+) handlers that never reuse a connection, as ClientWebSocket's, were not counted\. "
            + @"(?<rotated>\d+) handlers that IHttpClientFactory rotated out were not counted\.$",
            RegexOptions.None,
            TimeSpan.FromSeconds(1));
        Assert.True(message.Success, run.Message);
        int Count(string name) => int.Parse(message.Groups[name].Value, CultureInfo.InvariantCulture);

        int rotations = facts["rotations"]!.GetValue<int>();
        Assert.InRange(Count("uploads"), facts["uploads"]!.GetValue<int>() - StaleReferences, facts["uploads"]!.GetValue<int>());
        Assert.InRange(Count("tenants"), facts["tenants"]!.GetValue<int>() - StaleReferences, facts["tenants"]!.GetValue<int>());

        // In use: the shared catalog and inventory handlers, the routes, the shipping client's current handler, and the
        // handlers of the price streams, whose connections serve the streams.
        int inUse = 3 + facts["clusters"]!.GetValue<int>() + facts["streams"]!.GetValue<int>();
        Assert.InRange(Count("inUse"), inUse, inUse + StaleReferences);
        Assert.InRange(Count("old"), rotations - StaleReferences, rotations);
        Assert.Equal(facts["sockets"]!.GetValue<int>(), Count("sockets"));
        Assert.Equal(2 * facts["gatewayNames"]!.GetValue<int>(), Count("rotated"));
    }

    private static AnalysisReport Analyze(CorpusCase corpusCase) =>
        AnalysisRunner.CreateDefault().Analyze(
            corpusCase.DumpPath,
            new AnalysisOptions { RuleIds = new HashSet<string> { "DM0106" }, Dump = corpusCase.OpenOptions },
            TestContext.Current.CancellationToken);
}
