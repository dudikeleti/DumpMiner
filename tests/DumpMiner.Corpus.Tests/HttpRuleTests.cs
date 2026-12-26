// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Rules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>DM0106 on the corpus: handlers made per request and dropped, and handlers in use, kept apart on purpose, or dropped for another reason.</summary>
public sealed class HttpRuleTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Http_rules_report_only_labelled_problems(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        AnalysisReport report = Analyze(corpusCase);

        RuleRun run = Assert.Single(report.Rules);
        if (corpusCase.IsNetFramework)
        {
            Assert.Equal((AnalysisStatus.Partial, RuleOutcome.Inconclusive, OutcomeReason.RuntimeNotSupported), (report.Status, run.Outcome, run.ReasonCode));
            return;
        }

        Assert.Equal(AnalysisStatus.Complete, report.Status);

        var allowed = corpusCase.Expected.Concat(corpusCase.Tolerated).Where(f => f.Problem == run.Problem).ToList();
        Assert.All(report.Findings, finding => Assert.Contains(allowed, label => label.IsMatchedBy(finding)));
        Assert.All(corpusCase.Expected.Where(f => f.Problem == run.Problem), label => Assert.Contains(report.Findings, label.IsMatchedBy));
        Assert.Equal(run.FindingIds.Count > 0 ? RuleOutcome.Found : RuleOutcome.RuledOut, run.Outcome);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Many_clients_in_use_to_one_origin_are_no_finding_but_the_verdict_says_who_keeps_them(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "http-clients-by-name")
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        RuleRun run = Assert.Single(report.Rules);
        string table = corpusCase.Facts["table"]!.GetValue<string>();
        string fact = $"{corpusCase.Facts["clients"]} HttpClient handlers in use each have their own connection pool to {corpusCase.Facts["origin"]!.GetValue<string>()}, held through {table}.";
        Assert.Equal((RuleOutcome.RuledOut, fact), (run.Outcome, run.Notable));
        Assert.EndsWith($" {fact}", run.Message, StringComparison.Ordinal);
        Assert.Contains(fact, report.Verdict.Text, StringComparison.Ordinal);
        Assert.Equal([Subject.Field(table)], run.Subjects);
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
        (int stale, int revived, int staleHeld) = StackBounds(corpusCase);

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

            // The stack scan is conservative: a stale word on a stack can keep a handler that was dropped, also in
            // generation 2, which then counts as in use, or the pool manager of a handler that was freed or dropped in
            // generation 2, which then counts as dropped or in use.
            double found = Assert.Single(counters, c => c.Name == "dropped-handlers").Value;
            Assert.All(counters.Where(c => c.Name.Contains("handlers", StringComparison.Ordinal)).SelectMany(c => c.Objects!), o => Assert.Equal("System.Net.Http.HttpConnectionPoolManager", o.Type));
            double foundInUse = Assert.Single(counters, c => c.Name == "handlers-in-use").Value;
            AssertBetween(found, dropped - stale - revived, dropped + revived, $"{origin} dropped", finding.Message.Text);
            AssertBetween(found + foundInUse - (dropped + inUse), 0, stale + revived, $"{origin} handlers", finding.Message.Text);
            int held = facts[$"{origin}Held"]!.GetValue<int>();
            AssertBetween(Assert.Single(counters, c => c.Name == "handlers-held-by-running-method").Value, held - staleHeld, held, $"{origin} held", finding.Message.Text);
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

    // Each gRPC channel makes a handler of its own. One that nothing disposed lives as long as its HTTP/2 connection,
    // which leads back to it, and so does a handler that connects through a method of the object that holds it.
    [Theory]
    [MemberData(nameof(Cases))]
    public void Channels_and_handlers_that_only_their_idle_connections_keep_count_as_dropped(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Facts["droppedClients"] is not JsonArray expected)
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);
        (int stale, int revived, int staleHeld) = StackBounds(corpusCase);
        Assert.Equal(expected.Count, report.Findings.Count);
        foreach (JsonNode? dropped in expected)
        {
            string origin = dropped!["origin"]!.GetValue<string>();
            string type = dropped["type"]!.GetValue<string>();
            string? method = dropped["method"]?.GetValue<string>();
            int count = dropped["count"]!.GetValue<int>();
            int inUse = dropped["inUse"]!.GetValue<int>();
            Finding finding = Assert.Single(report.Findings, f => f.Message.Text.Contains($"{origin},", StringComparison.Ordinal));
            Assert.Equal(Confidence.High, finding.Confidence);
            Assert.Equal([Subject.Type(type), .. method is null ? Array.Empty<Subject>() : [Subject.Method(method)]], finding.Subjects);
            CounterEvidence[] counters = [.. finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<CounterEvidence>()];
            double found = Assert.Single(counters, static c => c.Name == "dropped-handlers").Value;
            double foundInUse = counters.SingleOrDefault(static c => c.Name == "handlers-in-use")?.Value ?? 0;
            AssertBetween(found, count - stale - revived, count + revived, $"{origin} dropped", finding.Message.Text);
            AssertBetween(found + foundInUse - (count + inUse), 0, stale + revived, $"{origin} handlers", finding.Message.Text);
            AssertBetween(counters.SingleOrDefault(static c => c.Name == "handlers-held-by-running-method")?.Value ?? 0, inUse - staleHeld, inUse, $"{origin} held", finding.Message.Text);
            Assert.Equal(
                type.StartsWith("Grpc.", StringComparison.Ordinal)
                    ? $"{found} GrpcChannel objects, each with its own connection pool to {origin}, were dropped: a channel made for each use, whose connections no other call reuses."
                    : $"{found} HttpClient handlers, each with its own connection pool to {origin}, were dropped: a handler made for each use, whose connections no other request reuses.",
                finding.Message.Text);
        }
    }

    // A shared channel, channels and clients the program keeps, and dropped clients whose event streams it still reads.
    [Theory]
    [MemberData(nameof(Cases))]
    public void Channels_in_use_and_handlers_whose_connections_serve_a_stream_are_ruled_out(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "grpc-channels-in-use")
        {
            return;
        }

        var facts = corpusCase.Facts;
        int inUse = 1 + facts["depots"]!.GetValue<int>() + facts["printers"]!.GetValue<int>() + facts["watched"]!.GetValue<int>();
        Assert.Equal(
            $"No dropped HttpClient handler has a connection pool in the heap. {inUse} handlers in use were not counted, since a handler in use may be shared.",
            Assert.Single(Analyze(corpusCase).Rules).Message);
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
        (int stale, int revived, _) = StackBounds(corpusCase);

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

        // Handlers whose stages stale stack words keep, or whose HttpClientHandler they reference, count as in use instead;
        // handlers whose pool manager they keep count as their connections say.
        int rotations = facts["rotations"]!.GetValue<int>();
        int uploads = facts["uploads"]!.GetValue<int>();
        int tenants = facts["tenants"]!.GetValue<int>();
        AssertBetween(Count("uploads"), uploads - stale - revived, uploads + revived, "uploads", run.Message);
        AssertBetween(Count("tenants"), tenants - stale - revived, tenants + revived, "tenants", run.Message);

        // In use: the shared catalog and inventory handlers, the routes, the shipping client's current handler, and the
        // handlers of the price streams, whose connections serve the streams.
        int inUse = 3 + facts["clusters"]!.GetValue<int>() + facts["streams"]!.GetValue<int>();
        AssertBetween(Count("inUse"), inUse, inUse + stale + revived, "in use", run.Message);
        AssertBetween(Count("old"), rotations - stale - revived, rotations, "old", run.Message);

        // A handler that stack words make in use leaves the dropped or old ones for the ones in use; only one whose pool
        // manager they keep can leave them for dropped ones.
        int moved = uploads - Count("uploads") + tenants - Count("tenants") + rotations - Count("old");
        Assert.True(Count("inUse") - inUse + revived >= moved, run.Message);
        Assert.Equal(facts["sockets"]!.GetValue<int>(), Count("sockets"));
        Assert.Equal(2 * facts["gatewayNames"]!.GetValue<int>(), Count("rotated"));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Pools_and_settings_of_earlier_runtimes_are_read(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "http-clients-shared")
        {
            return;
        }

        using OpenDump dump = corpusCase.Open();
        ClrObject[] pools = [.. dump.Objects("DumpMiner.Corpus.Scenarios.Integrations.EarlierPool")];
        Assert.NotEmpty(pools);
        Assert.All(pools, static pool => Assert.Equal(pool.ReadObjectField("Use").AsString(), ClrHttp.Use(pool)?.ToString()));

        ClrObject settings = Assert.Single(dump.Objects("DumpMiner.Corpus.Scenarios.Integrations.EarlierSettings"));
        Assert.Equal($"certificates {settings.ReadObjectField("Certificate").Address:x}", ClrHttp.Identity(settings));
    }

    private static void AssertBetween(double actual, double low, double high, string what, string? report) =>
        Assert.True(actual >= low && actual <= high, string.Create(CultureInfo.InvariantCulture, $"{what}: {actual} is not in [{low}, {high}]. {report}"));

    /// <summary>
    /// At most how many handlers stack words alone move between the counts. The stack scan is conservative, so a stale
    /// word on a thread's stack, such as one an idle thread-pool thread still holds to the continuation of a finished
    /// request or to a handler's stages, keeps what it points to and gives it another referrer. <c>Stale</c>: handlers
    /// taken for in use because only stacks, and their own idle connections, keep their live stages. <c>Revived</c>: the
    /// other handlers whose pool manager only stacks keep, so that the counts of their connections decide. <c>StaleHeld</c>: handlers of the object an async call runs for, when a stack word, or an
    /// object only stacks keep, references that object too; the rule then takes them for the object's own.
    /// </summary>
    private static (int Stale, int Revived, int StaleHeld) StackBounds(CorpusCase corpusCase)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, cancellationToken);
        ClrRuntime runtime = session.Runtime!;
        ClrHeap clrHeap = runtime.Heap;
        var heap = new HeapGraph(runtime, cancellationToken, session: session);
        var instances = new HeapInstances(clrHeap, cancellationToken);
        HeapRoot[] stackRoots = [.. heap.RootReferences.Where(static r => r.Kind == RootKind.Stack)];
        HashSet<ulong> reached = Reach(heap.RootReferences.Where(static r => r.Kind != RootKind.Stack), static _ => true);
        HashSet<ulong> stackOnly = Reach(stackRoots, address => !reached.Contains(address));
        HashSet<ulong> stackReferenced = [.. stackRoots.Select(static r => r.Object), .. stackOnly.SelectMany(a => Children(clrHeap.GetObject(a)).Select(static c => c.Address))];

        // The handlers the rule classifies: by pool manager, with what the manager's pools do, as the rule reads them.
        IReadOnlyList<HttpPool> pools = ClrHttp.Pools(instances).Pools;
        Dictionary<ulong, ConnectionUse> uses = pools
            .GroupBy(static p => p.Manager.Address)
            .ToDictionary(static g => g.Key, static g => g.Max(static p => ClrHttp.Use(p.Pool) ?? ConnectionUse.Unknown));

        IReadOnlySet<ulong> rotated = ClrHttp.RotatedFactoryManagers(instances).Managers;
        IReadOnlyDictionary<ulong, List<ClrObject>> stages = ClrHttp.Stages(instances).ByManager;
        HashSet<ulong> connections = [.. pools.Where(p => uses[p.Manager.Address] != ConnectionUse.Serving).SelectMany(ClrHttp.ConnectionSide).Select(static o => o.Address)];
        HashSet<ulong> byProgram = Reach(heap.RootReferences.Where(static r => r.Kind != RootKind.Stack), address => !connections.Contains(address));
        HashSet<ulong> byProgramOrStacks = Reach(heap.RootReferences, address => !connections.Contains(address));
        int stale = 0;
        int revived = 0;
        foreach ((ulong manager, ConnectionUse use) in uses)
        {
            // Stack words change neither a rotated handler nor one that never reuses a connection.
            if (rotated.Contains(manager) || ClrHttp.Settings(clrHeap.GetObject(manager)) is not { } settings || ClrHttp.NeverReuses(settings) != false)
            {
                continue;
            }

            ulong[] own = stages.TryGetValue(manager, out List<ClrObject>? read) ? [.. read.Select(static s => s.Address)] : [];
            if (own.Any(byProgramOrStacks.Contains))
            {
                stale += own.Any(byProgram.Contains) ? 0 : 1;
            }
            else if (stackOnly.Contains(manager) && use is ConnectionUse.Serving or ConnectionUse.Idle)
            {
                revived++;
            }
        }

        HashSet<ulong> held = [];
        foreach (ClrObject task in instances.Of(InstanceKind.Task).Where(t => heap.IsLive(t.Address)))
        {
            if (HttpClientMisuseRule.Instance(task) is { IsValid: true } instance && stackReferenced.Contains(instance.Address))
            {
                held.UnionWith(Children(instance).Prepend(instance)
                    .Where(static o => o.Type is { } type && ClrHttp.IsInvokerOrHandler(type))
                    .Select(static o => ClrHttp.Manager(o)?.Address ?? 0)
                    .Where(static a => a != 0));
            }
        }

        return (stale, revived, held.Count);

        HashSet<ulong> Reach(IEnumerable<HeapRoot> roots, Func<ulong, bool> within)
        {
            HashSet<ulong> seen = [];
            Stack<ulong> pending = new(roots.Select(static r => r.Object));
            while (pending.TryPop(out ulong address))
            {
                if (heap.IsLive(address) && within(address) && seen.Add(address))
                {
                    foreach (ClrObject child in Children(clrHeap.GetObject(address)))
                    {
                        pending.Push(child.Address);
                    }
                }
            }

            return seen;
        }

        static IEnumerable<ClrObject> Children(ClrObject obj) =>
            obj.Type is { ContainsPointers: true } ? obj.EnumerateReferences(carefully: true, considerDependantHandles: true) : [];
    }

    private static AnalysisReport Analyze(CorpusCase corpusCase) =>
        AnalysisRunner.CreateDefault().Analyze(
            corpusCase.DumpPath,
            new AnalysisOptions { RuleIds = new HashSet<string> { "DM0106" }, Dump = corpusCase.OpenOptions },
            TestContext.Current.CancellationToken);
}
