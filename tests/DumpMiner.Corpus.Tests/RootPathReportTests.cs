// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>Finds the roots of objects of corpus dumps with <see cref="RootIndex"/> and checks the chains against ClrMD.</summary>
public sealed class RootPathReportTests
{
    private const int Samples = 40;

    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Every_chain_is_made_of_real_references_and_the_nearest_come_first(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, cancellationToken);
        using RootIndex index = RootIndex.Build(session, cancellationToken);
        ClrHeap heap = session.Runtime!.Heap;
        var live = new HeapGraph(session.Runtime, cancellationToken, session: session);
        ClrObject[] objects = [.. heap.EnumerateObjects(carefully: true).Where(o => o.IsValid && !o.IsFree)];
        int step = Math.Max(1, objects.Length / Samples);

        for (int i = 0; i < objects.Length; i += step)
        {
            ClrObject obj = objects[i];
            RootPathReport report = index.Find(obj.Address, new RootPathOptions { MaxPaths = 5, MaxSteps = 0 }, cancellationToken);

            Assert.Equal(AnalysisStatus.Complete, report.Status);
            Assert.Equal(Hex.Address(obj.Address), report.Target!.Address);
            Assert.Equal(live.IsLive(obj.Address), report.Live);
            Assert.Equal(report.Live == true, report.Roots!.Total > 0);
            Assert.Equal((Math.Min(5, report.Roots.Total), report.Roots.Total > 5), (report.Roots.Items.Count, report.Roots.Truncated));
            IReadOnlyList<RootPath> items = report.Roots.Items;
            Assert.Equal([.. items.OrderBy(p => p.Length).ThenBy(p => p.Root.Kind).ThenBy(p => p.Root.Name, StringComparer.Ordinal)], items);
            Assert.Distinct(items.Where(p => p.Root.Kind is RootKind.Stack or RootKind.FinalizerQueue).Select(p => p.Root));
            foreach (RootPath path in items)
            {
                Assert.Equal((path.Length, null), (path.Steps.Count, path.OmittedAfter));
                Assert.Equal(Hex.Address(obj.Address), path.Steps[^1].Address);
                Assert.Equal(OwnerSignature.Compute(path.Root, path.Steps), path.Signature);
                for (int s = 1; s < path.Steps.Count; s++)
                {
                    ClrObject referrer = heap.GetObject(Parse(path.Steps[s - 1].Address));
                    Assert.Contains(Parse(path.Steps[s].Address), referrer.EnumerateReferenceAddresses(carefully: true, considerDependantHandles: true));
                }
            }
        }
    }

    [Theory]
    [InlineData("dictionary-cache.net11.0")]
    [InlineData("event-handler-leak.net11.0")]
    public void A_long_chain_keeps_the_steps_nearest_the_root_and_the_object(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, cancellationToken);
        using RootIndex index = RootIndex.Build(session, cancellationToken);
        RootPath[] all = [];
        ClrObject deep = default;
        foreach (ClrObject obj in session.Runtime!.Heap.EnumerateObjects(carefully: true).Where(o => o.IsValid && !o.IsFree))
        {
            all = [.. index.Find(obj.Address, new RootPathOptions { MaxPaths = 1, MaxSteps = 0 }, cancellationToken).Roots!.Items];
            if (all is [{ Length: >= 4 }])
            {
                deep = obj;
                break;
            }
        }

        Assert.NotEqual(0UL, deep.Address);
        RootPath whole = all[0];
        foreach (int maxSteps in (int[])[1, 2, 3, whole.Length - 1, whole.Length])
        {
            RootPath cut = Assert.Single(index.Find(deep.Address, new RootPathOptions { MaxPaths = 1, MaxSteps = maxSteps }, cancellationToken).Roots!.Items);

            int nearRoot = maxSteps / 3;
            bool cutShort = maxSteps < whole.Length;
            Assert.Equal((whole.Root, whole.Length, whole.Signature, cutShort ? nearRoot : null), (cut.Root, cut.Length, cut.Signature, cut.OmittedAfter));
            Assert.Equal(cutShort ? [.. whole.Steps.Take(nearRoot), .. whole.Steps.TakeLast(maxSteps - nearRoot)] : whole.Steps, cut.Steps);
        }
    }

    [Theory]
    [InlineData("dictionary-cache.net11.0")]
    [InlineData("loh-fragmentation.net11.0")]
    public void An_object_no_root_reaches_is_not_live(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, cancellationToken);
        using RootIndex index = RootIndex.Build(session, cancellationToken);
        var live = new HeapGraph(session.Runtime!, cancellationToken, session: session);
        ClrObject dead = session.Runtime!.Heap.EnumerateObjects(carefully: true).FirstOrDefault(o => o.IsValid && !o.IsFree && !live.IsLive(o.Address));
        Assert.SkipWhen(dead.Address == 0, $"Every object of {id} is live.");

        RootPathReport report = index.Find(dead.Address, new RootPathOptions(), cancellationToken);

        Assert.Equal((false, 0, false), (report.Live, report.Roots!.Total, report.Roots.Truncated));
        Assert.Empty(report.Roots.Items);
    }

    [Fact]
    public void Searching_can_be_cancelled_and_an_address_inside_an_object_is_unknown()
    {
        var corpusCase = CorpusCase.Load("dictionary-cache.net11.0");
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        using RootIndex index = RootIndex.Build(session, TestContext.Current.CancellationToken);
        ClrObject obj = session.Runtime!.Heap.EnumerateObjects(carefully: true).First(o => o.IsValid && !o.IsFree && o.Size > 16);

        Assert.Throws<OperationCanceledException>(() => index.Find(obj.Address, new RootPathOptions(), new CancellationToken(canceled: true)));
        Assert.Throws<UnknownObjectException>(() => index.Find(obj.Address + 8, new RootPathOptions(), TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() => RootIndex.Build(session, new CancellationToken(canceled: true)));
    }

    private static ulong Parse(string address) => ObjectReport.TryParseAddress(address, out ulong value) ? value : throw new FormatException(address);
}
