// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>What keeps an assembly loaded, and what DM0201 says of assemblies that are there many times.</summary>
public sealed class RepeatedAssemblyTests
{
    private const string Repeated = "assemblies-loaded-again";
    private const string InUse = "assemblies-in-use";

    public static TheoryData<string> RepeatedCases => Cases(Repeated);

    public static TheoryData<string> InUseCases => Cases(InUse);

    public static TheoryData<string> AllCases => Cases(Repeated, InUse);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static TheoryData<string> Cases(params string[] scenarios) => scenarios.SelectMany(CorpusCase.IdsOf).ToList() is [_, ..] ids ? [.. ids] : [CorpusCase.NoCorpus];

    /// <summary>
    /// The runtime has weak handles to the types and statics of each assembly that it can unload. They keep nothing alive:
    /// the process found none of the contexts that nothing holds after a collection.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllCases))]
    public void Only_what_the_program_holds_keeps_an_assembly_from_being_unloaded(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation);
        ClrRuntime runtime = session.Runtime!;
        var heap = new HeapGraph(runtime, Cancellation, session: session);
        using RootIndex index = RootIndex.Build(session, Cancellation);
        ulong[] allocators =
        [
            .. runtime.EnumerateModules()
                .Where(static m => !m.IsDynamic)
                .Select(m => m.EnumerateTypeDefToMethodTableMap().Select(t => runtime.GetTypeByMethodTable(t.MethodTable)).FirstOrDefault(static t => t?.Name == "Supplier.Tariff"))
                .Where(static t => t is { IsCollectible: true })
                .Select(static t => HeapGraph.LoaderAllocatorOf(t!)),
        ];
        bool held = id.StartsWith(Repeated, StringComparison.Ordinal);

        Assert.True(allocators.Length >= 100);
        Assert.Distinct(allocators);
        Assert.All(allocators, a =>
        {
            Assert.Equal("System.Reflection.LoaderAllocator", runtime.Heap.GetObject(a).Type?.Name);
            Assert.Equal(held, heap.IsLive(a));
        });
        Assert.Contains(runtime.EnumerateHandles(), h => h.HandleKind == HandleTable.WeakInteriorPointer);
        RootPathReport report = index.Find(allocators[0], new RootPathOptions { MaxPaths = 5, MaxSteps = 0 }, Cancellation);
        Assert.Equal(held, report.Live);
        Assert.Equal(held ? ["DumpMiner.Corpus.Scenarios.Tariffs.TariffCheck.Checked"] : [], report.Roots!.Items.Select(static p => p.Root.Name));

        // Each copy keeps an object of its own class in a static field, which lives as long as the assembly does.
        ClrObject[] instances = [.. runtime.Heap.EnumerateObjects().Where(static o => o.Type?.Name == "Supplier.Tariff" && o.Type.IsCollectible)];
        Assert.Equal(allocators.Length, instances.Length);
        Assert.All(instances, o => Assert.Equal(held, heap.IsLive(o)));
    }

    [Theory]
    [MemberData(nameof(RepeatedCases))]
    public void Each_way_to_load_an_assembly_again_is_named_with_the_code_that_does_it(string id)
    {
        AnalysisReport report = Analyze(id, out JsonObject facts);

        Assert.Equal(3, report.Findings.Count);
        foreach (JsonNode? repeated in facts["repeated"]!.AsArray())
        {
            string method = repeated!["method"]!.GetValue<string>();
            Finding finding = Assert.Single(report.Findings, f => f.Subjects.Contains(Subject.Method(method)));
            string copies = repeated["copies"]!.GetValue<int>().ToString("N0", CultureInfo.InvariantCulture);
            Assert.Equal([copies, repeated["type"]!.GetValue<string>(), "any"], finding.Message.Arguments.Take(3).Select(static a => a.Text));
            Assert.Equal(repeated["inFile"]!.GetValue<bool>() ? Confidence.Medium : Confidence.High, finding.Confidence);
            string? holder = repeated["heldBy"]?.GetValue<string>();
            Assert.Equal(holder is not null, finding.Message.Text.Contains("something still holds what they were loaded in", StringComparison.Ordinal));
            IEnumerable<ObjectPathEvidence> paths = finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<ObjectPathEvidence>();
            Assert.Equal(holder is null ? [] : [holder], paths.Select(static p => p.Root.Name));
        }
    }

    [Theory]
    [MemberData(nameof(InUseCases))]
    public void Copies_that_are_used_or_about_to_be_unloaded_are_ruled_out(string id)
    {
        AnalysisReport report = Analyze(id, out _);

        Assert.Empty(report.Findings);
        Assert.Equal(RuleOutcome.RuledOut, Assert.Single(report.Rules).Outcome);
    }

    private static AnalysisReport Analyze(string id, out JsonObject facts)
    {
        var corpusCase = CorpusCase.Load(id);
        facts = corpusCase.Facts;
        return AnalysisRunner.CreateDefault().Analyze(corpusCase.DumpPath, new AnalysisOptions { Dump = corpusCase.OpenOptions, RuleIds = new HashSet<string> { "DM0201" } }, Cancellation);
    }
}
