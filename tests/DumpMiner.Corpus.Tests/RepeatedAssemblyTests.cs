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
        var heap = new HeapGraph(runtime, Cancellation);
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
        var corpusCase = CorpusCase.Load(id);
        AssertNamed(Analyze(corpusCase, corpusCase.DumpPath), corpusCase.Facts, withImages: !OperatingSystem.IsWindows());
    }

    [Theory]
    [MemberData(nameof(RepeatedCases))]
    public void Copies_loaded_from_bytes_are_found_in_a_dump_that_lacks_their_images(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var dump = new DumpWithoutImages(corpusCase);
        AssertNamed(Analyze(corpusCase, dump.Path), corpusCase.Facts, withImages: false);
    }

    private static void AssertNamed(AnalysisReport report, JsonObject facts, bool withImages)
    {
        Assert.Equal(3, report.Findings.Count);
        foreach (JsonNode? repeated in facts["repeated"]!.AsArray())
        {
            string method = repeated!["method"]!.GetValue<string>();
            Finding finding = Assert.Single(report.Findings, f => f.Subjects.Contains(Subject.Method(method)));
            string copies = repeated["copies"]!.GetValue<int>().ToString("N0", CultureInfo.InvariantCulture);
            bool named = repeated["module"]?.GetValue<string>() is null || withImages;
            string what = (named ? repeated["type"] : repeated["module"])!.GetValue<string>();
            Assert.Equal([copies, what, "any"], finding.Message.Arguments.Take(3).Select(static a => a.Text));
            Assert.Contains(named ? Subject.Type(what) : Subject.Module(what), finding.Subjects);
            Assert.Equal(repeated["inFile"]!.GetValue<bool>() || !named ? Confidence.Medium : Confidence.High, finding.Confidence);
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
        var corpusCase = CorpusCase.Load(id);
        AssertRuledOut(Analyze(corpusCase, corpusCase.DumpPath));

        using var dump = new DumpWithoutImages(corpusCase);
        AssertRuledOut(Analyze(corpusCase, dump.Path));

        static void AssertRuledOut(AnalysisReport report)
        {
            Assert.Empty(report.Findings);
            Assert.Equal(RuleOutcome.RuledOut, Assert.Single(report.Rules).Outcome);
        }
    }

    /// <summary>The runtime's own records give every static field that holds an object the place where ClrMD, which reads the metadata, finds it.</summary>
    [Theory]
    [MemberData(nameof(AllCases))]
    public void Static_fields_are_found_without_their_metadata(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation);
        ClrRuntime runtime = session.Runtime!;
        ClrAppDomain domain = Assert.Single(runtime.AppDomains);
        int compared = 0;
        foreach (ClrType type in runtime.EnumerateModules().DistinctBy(static m => m.Address).SelectMany(HeapGraph.TypesWithStaticFields))
        {
            ulong[] expected = [.. type.StaticFields.Where(static f => f.IsObjectReference || f.ElementType == ClrElementType.Struct).Select(f => f.GetAddress(domain)).Where(static a => a != 0).Order()];
            if (expected.Length > 0)
            {
                Assert.True(expected.SequenceEqual(session.Dac!.StaticObjectSlots(type.MethodTable).Order()), $"{type.Name} in {type.Module.Name}");
                compared++;
            }
        }

        Assert.True(compared > 100, $"Only {compared} types were compared.");
    }

    private static AnalysisReport Analyze(CorpusCase corpusCase, string dump) =>
        AnalysisRunner.CreateDefault().Analyze(dump, new AnalysisOptions { Dump = corpusCase.OpenOptions, RuleIds = new HashSet<string> { "DM0201" } }, Cancellation);
}
