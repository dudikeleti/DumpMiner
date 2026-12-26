// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Rules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>What DM0109 says of tables whose keys share hash codes, and of those whose keys do not.</summary>
public sealed class HashCollisionsTests
{
    private const string Colliding = "colliding-";
    private const string Spread = "large-hash-tables";
    private const string Tables = "DumpMiner.Corpus.Scenarios.RoutePlanning.DepotTables";

    public static TheoryData<string> CollidingCases => Cases($"{Colliding}struct-keys", $"{Colliding}hash-methods");

    public static TheoryData<string> SpreadCases => Cases(Spread);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static TheoryData<string> Cases(params string[] scenarios) => [.. scenarios.SelectMany(CorpusCase.IdsOf)];

    // A thread that looks up all the time can also stop between two look-ups.
    private static bool IsIn(ClrThread thread, string method)
    {
        string[] methods = [.. ThreadWalk.Frames(thread).Select(static f => f.Method).OfType<ClrMethod>().Select(ClrMapping.MethodName)];
        string type = method[..(method.LastIndexOf('.') + 1)];
        Assert.True(CorpusCase.StoppedWhereNoFrameShows(thread) || methods.Any(m => m.StartsWith(type, StringComparison.Ordinal)));
        return methods.Contains(method);
    }

    [Theory]
    [MemberData(nameof(CollidingCases))]
    public void A_table_is_reported_with_its_keys_their_hash_codes_and_the_look_up_under_way(string id)
    {
        AnalysisReport report = Analyze(id, out JsonObject facts);
        using OpenDump dump = CorpusCase.Load(id).Open();

        JsonArray tables = facts["tables"]!.AsArray();
        Assert.Equal(tables.Count, report.Findings.Count);
        foreach (JsonNode? table in tables)
        {
            string field = table!["field"]!.GetValue<string>();
            Finding finding = Assert.Single(report.Findings, f => f.Subjects.Contains(Subject.Field(field)));
            int keys = table["keys"]!.GetValue<int>();
            int codes = table["hashCodes"]!.GetValue<int>();
            Assert.Equal(
                [keys.ToString("N0", CultureInfo.InvariantCulture), table["keyType"]!.GetValue<string>(), field, codes == 1 ? "1 hash code" : $"{codes} different hash codes", OthersWithTheHashCode(keys, codes)],
                finding.Message.Arguments.Take(5).Select(static a => a.Text));

            int? worker = table["thread"]?.GetValue<int>();
            string? thread = worker is { } running && IsIn(dump.Thread(running), table["lookUp"]!.GetValue<string>()) ? running.ToString(CultureInfo.InvariantCulture) : null;
            Assert.Equal(thread is null ? Severity.Medium : Severity.High, finding.Severity);
            Assert.Equal(thread is null ? [] : [thread], finding.Subjects.Where(static s => s.Kind == SubjectKind.Thread).Select(static s => s.Id));
            Assert.Equal(
                new[] { table["hashMethod"], thread is null ? null : table["lookUp"] }.OfType<JsonNode>().Select(static m => m.GetValue<string>()),
                finding.Subjects.Where(static s => s.Kind == SubjectKind.Method).Select(static s => s.Id));
            Assert.Equal(table["hashMethod"] is null, finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<CounterEvidence>().Any(static c => c.Title.Contains("has no GetHashCode of its own", StringComparison.Ordinal)));
        }

        // The table that a thread works with comes first.
        Assert.Equal(report.Findings.Max(static f => f.Severity), report.Findings[0].Severity);
    }

    /// <summary>
    /// The runtime's list lacks the methods whose code the dump cannot name; where it has a type's method, the metadata must name
    /// the same one.
    /// </summary>
    [Theory]
    [MemberData(nameof(CollidingCases))]
    [MemberData(nameof(SpreadCases))]
    public void The_metadata_names_the_hash_method_that_the_runtime_lists(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation);
        // An object that a thread was making when the dump was written has no type yet.
        ClrType[] types = [.. session.Runtime!.Heap.EnumerateObjects().Select(static o => o.Type).OfType<ClrType>().Distinct().Where(static t => !t.IsArray && t.DisplayName?.Contains('<', StringComparison.Ordinal) == false)];

        (string? Type, string Listed, string? Declared)[] methods =
            [.. from type in types let listed = HashCollisionsRule.ListedHashMethod(type) where listed is not null select (type.DisplayName, listed, HashCollisionsRule.DeclaredHashMethod(session, type))];
        Assert.Contains(methods, static m => m.Listed == $"{m.Type}.GetHashCode");
        Assert.True(methods.All(static m => m.Declared == m.Listed), string.Join(Environment.NewLine, methods.Where(static m => m.Declared != m.Listed)));

        // A dump of .NET 10 on macOS cannot name the one that classes inherit.
        Assert.Equal("System.Object.GetHashCode", HashCollisionsRule.DeclaredHashMethod(session, types.First(static t => t.DisplayName == "System.OutOfMemoryException")));
    }

    [Theory]
    [MemberData(nameof(SpreadCases))]
    public void Large_tables_whose_hash_codes_spread_are_ruled_out(string id)
    {
        AnalysisReport report = Analyze(id, out _);

        Assert.Empty(report.Findings);
        RuleRun run = Assert.Single(report.Rules);
        Assert.Equal(RuleOutcome.RuledOut, run.Outcome);
        Assert.Contains("In none of the 5 live dictionaries and sets with 1,000 or more keys", run.Message, StringComparison.Ordinal);
    }

    /// <summary>The places of removed keys do not count, and a table is read whole when its keys share hash codes.</summary>
    [Theory]
    [MemberData(nameof(SpreadCases))]
    public void The_hash_codes_of_the_keys_that_are_there_are_counted(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using OpenDump dump = corpusCase.Open();
        ClrObject tables = Assert.Single(dump.Objects(Tables));
        JsonObject keys = corpusCase.Facts["tables"]!.AsObject();
        int stops = keys["_stops"]!.GetValue<int>();
        int perStreet = corpusCase.Facts["stopsPerStreet"]!.GetValue<int>();

        Assert.Equal(new HashSpread(stops, stops / perStreet, perStreet), HashSpread.Read(tables.ReadObjectField("_stops"), Cancellation));
        Assert.Equal(new HashSpread(keys["_vans"]!.GetValue<int>(), 1, keys["_vans"]!.GetValue<int>()), HashSpread.Read(tables.ReadObjectField("_vans"), Cancellation));
        Assert.All(["_parcels", "_shifts", "_weights"], field => Assert.InRange(HashSpread.Read(tables.ReadObjectField(field), Cancellation)!.Value.Sharing, 1, 1.01));

        // The code that .NET gives a struct that has none of its own: up to .NET 8 the bits of its two numbers, one over the
        // other, are all of it.
        int shelves = keys["_shelves"]!.GetValue<int>();
        double sharing = corpusCase.RuntimeMajorVersion >= 9 ? 1
            : Enumerable.Range(0, shelves).CountBy(static i => (i / 100) ^ (i % 100)).Sum(static c => (double)c.Value * c.Value) / shelves;
        Assert.InRange(HashSpread.Read(tables.ReadObjectField("_shelves"), Cancellation)!.Value.Sharing, sharing, sharing * 1.01);
        Assert.Null(HashSpread.Read(tables, Cancellation));
    }

    // The codes of the grid's cells, X ^ Y, are not equally frequent; the others are.
    private static string OthersWithTheHashCode(int keys, int codes)
    {
        int side = (int)Math.Sqrt(keys);
        double sharing = codes == 256
            ? Enumerable.Range(0, side).SelectMany(x => Enumerable.Range(0, side).Select(y => x ^ y)).CountBy(static code => code).Sum(static c => (double)c.Value * c.Value) / keys
            : (double)keys / codes;
        return ((int)sharing - 1).ToString("N0", CultureInfo.InvariantCulture);
    }

    private static AnalysisReport Analyze(string id, out JsonObject facts)
    {
        var corpusCase = CorpusCase.Load(id);
        facts = corpusCase.Facts;
        return AnalysisRunner.CreateDefault().Analyze(corpusCase.DumpPath, new AnalysisOptions { Dump = corpusCase.OpenOptions, RuleIds = new HashSet<string> { "DM0109" } }, Cancellation);
    }
}
