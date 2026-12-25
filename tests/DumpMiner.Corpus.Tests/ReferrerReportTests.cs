// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// Lists the referrers of objects of corpus dumps with <see cref="RootIndex"/> and checks them against a reverse map
/// built here from ClrMD's references of every live object, and each named field or element against the dump's memory.
/// The same references check which objects are live.
/// </summary>
public sealed class ReferrerReportTests
{
    private const int Samples = 40;

    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_referrers_are_every_live_object_that_references_the_object_and_each_names_where_it_holds_it(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, cancellationToken);
        using RootIndex index = RootIndex.Build(session, cancellationToken);
        ClrHeap heap = session.Runtime!.Heap;
        var live = new HeapGraph(session.Runtime, cancellationToken, session: session);
        ClrObject[] objects = [.. heap.EnumerateObjects(carefully: true).Where(o => o.IsValid && !o.IsFree)];

        // Who references each live object, from ClrMD's references. The runtime's arrays of static fields are the
        // exception: the slots of the static fields that the roots name are not references, which only the marking knows.
        Dictionary<ulong, HashSet<ulong>> referrersOf = [];
        List<string> dead = [];
        foreach (ClrObject obj in objects.Where(o => live.IsLive(o.Address)))
        {
            var children = new Children();
            if (live.IsStaticStorage(obj.Address))
            {
                live.VisitChildren(obj, ref children);
            }
            else
            {
                children.Addresses.AddRange(obj.EnumerateReferenceAddresses(carefully: true, considerDependantHandles: true));
            }

            foreach (ulong reference in children.Addresses)
            {
                if (reference != obj.Address && live.IsLive(reference))
                {
                    (referrersOf.TryGetValue(reference, out HashSet<ulong>? set) ? set : referrersOf[reference] = []).Add(obj.Address);
                }
                else if (reference != obj.Address && heap.GetObject(reference) is { IsValid: true, IsFree: false } target)
                {
                    dead.Add($"{target} of {obj}");
                }
            }
        }

        // What a live object references is live, also through a dependent handle, such as a ConditionalWeakTable's, whose
        // key it is. Live or dead decides what every report of the heap counts, so it is checked for every object.
        Assert.True(dead.Count == 0, $"{dead.Count} objects count as garbage though a live object references them, such as {string.Join(", ", dead.Take(5))}");

        // Many referrers first, so that types with several referrers and long pages are checked too.
        ClrObject[] targets = [.. objects.Where(o => live.IsLive(o.Address)).OrderByDescending(o => referrersOf.GetValueOrDefault(o.Address)?.Count ?? 0).Take(Samples / 2),
            .. objects.Where((_, i) => i % Math.Max(1, objects.Length / (Samples / 2)) == 0)];
        foreach (ClrObject target in targets)
        {
            ReferrerReport report = index.Referrers(target.Address, new ReferrerOptions { Top = 0 }, cancellationToken);

            Assert.Equal(Hex.Address(target.Address), report.Target!.Address);
            Assert.Equal(live.IsLive(target.Address), report.Live);
            if (report.Live != true)
            {
                Assert.Equal((null, null), (report.Roots, report.Referrers));
                continue;
            }

            PathRoot[] roots = [.. live.RootReferences.Where(r => r.Object == target.Address).Select(r => new PathRoot { Kind = r.Kind, Name = r.Name }).Distinct()];
            Assert.Equal(roots.OrderBy(r => r.Kind).ThenBy(r => r.Name, StringComparer.Ordinal), report.Roots!);

            ulong[] expected = [.. (referrersOf.GetValueOrDefault(target.Address) ?? []).Order()];
            ReferrerList list = report.Referrers!;
            Assert.Equal((expected.Length, expected.Length, false), (list.Total, list.Matching, list.Truncated));
            Assert.Equal(expected, list.Items.Select(r => Parse(r.Address)).Order());
            Assert.Equal(
                [.. expected.CountBy(a => heap.GetObjectType(a)?.DisplayName ?? HeapGraph.UnknownType).OrderByDescending(c => c.Value).ThenBy(c => c.Key, StringComparer.Ordinal).Select(c => new ReferrerTypeCount(c.Key, c.Value))],
                list.ByType);
            Assert.Equal([.. list.Items.OrderBy(r => list.ByType.ToList().FindIndex(c => c.Type == r.Type)).ThenBy(r => Parse(r.Address))], list.Items);
            foreach (Referrer referrer in list.Items)
            {
                AssertHolds(heap, Parse(referrer.Address), target.Address, referrer);
            }
        }
    }

    [Theory]
    [InlineData("dictionary-cache.net11.0")]
    [InlineData("event-handler-leak.net11.0")]
    public void Pages_and_a_type_filter_list_the_same_referrers_as_the_whole_list(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, cancellationToken);
        using RootIndex index = RootIndex.Build(session, cancellationToken);
        ClrObject target = session.Runtime!.Heap.EnumerateObjects(carefully: true)
            .Where(o => o.IsValid && !o.IsFree)
            .Select(o => (Object: o, Report: index.Referrers(o.Address, new ReferrerOptions { Top = 0 }, cancellationToken)))
            .First(r => r.Report.Referrers is { Total: >= 5, ByType.Count: >= 1 }).Object;
        ReferrerList all = index.Referrers(target.Address, new ReferrerOptions { Top = 0 }, cancellationToken).Referrers!;

        var paged = new List<Referrer>();
        for (int skip = 0; ; skip += 2)
        {
            ReferrerList page = index.Referrers(target.Address, new ReferrerOptions { Skip = skip, Top = 2 }, cancellationToken).Referrers!;
            Assert.Equal((all.Total, all.Matching, skip), (page.Total, page.Matching, page.Skip));
            Assert.Equal(all.ByType, page.ByType);
            paged.AddRange(page.Items);
            Assert.Equal(skip + page.Items.Count < all.Matching, page.Truncated);
            if (!page.Truncated)
            {
                break;
            }
        }

        Assert.Equal(all.Items, paged);
        string type = all.ByType[^1].Type;
        ReferrerList filtered = index.Referrers(target.Address, new ReferrerOptions { Type = type, Top = 0 }, cancellationToken).Referrers!;
        Assert.Equal((all.Total, type, all.ByType[^1].Count), (filtered.Total, filtered.Type, filtered.Matching));
        Assert.Equal(all.Items.Where(r => r.Type == type), filtered.Items);
        ReferrerList none = index.Referrers(target.Address, new ReferrerOptions { Type = "No.Such.Type" }, cancellationToken).Referrers!;
        Assert.Equal((0, false), (none.Matching, none.Truncated));
        Assert.Empty(none.Items);
    }

    [Theory]
    [InlineData("dictionary-cache.net11.0")]
    [InlineData("loh-fragmentation.net11.0")]
    public void An_object_no_root_reaches_lists_no_referrers(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, cancellationToken);
        using RootIndex index = RootIndex.Build(session, cancellationToken);
        var live = new HeapGraph(session.Runtime!, cancellationToken, session: session);
        ClrObject dead = session.Runtime!.Heap.EnumerateObjects(carefully: true).FirstOrDefault(o => o.IsValid && !o.IsFree && !live.IsLive(o.Address));
        Assert.SkipWhen(dead.Address == 0, $"Every object of {id} is live.");

        ReferrerReport report = index.Referrers(dead.Address, new ReferrerOptions(), cancellationToken);

        Assert.Equal((false, null, null), (report.Live, report.Roots, report.Referrers));
    }

    [Fact]
    public void Searching_can_be_cancelled_and_an_address_inside_an_object_is_unknown()
    {
        var corpusCase = CorpusCase.Load("dictionary-cache.net11.0");
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        using RootIndex index = RootIndex.Build(session, TestContext.Current.CancellationToken);
        ClrObject obj = session.Runtime!.Heap.EnumerateObjects(carefully: true).First(o => o.IsValid && !o.IsFree && o.Size > 16);

        Assert.Throws<OperationCanceledException>(() => index.Referrers(obj.Address, new ReferrerOptions(), new CancellationToken(canceled: true)));
        Assert.Throws<UnknownObjectException>(() => index.Referrers(obj.Address + 8, new ReferrerOptions(), TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => index.Referrers(obj.Address, new ReferrerOptions { Skip = -1 }, TestContext.Current.CancellationToken));
    }

    // Reads the slot the referrer names from the dump's memory: it must hold the object.
    private static void AssertHolds(ClrHeap heap, ulong address, ulong target, Referrer referrer)
    {
        ClrObject obj = heap.GetObject(address);
        ClrType type = obj.Type!;
        ClrReference[] holding = [.. obj.EnumerateReferencesWithFields(carefully: true, considerDependantHandles: true).Where(r => r.Object.Address == target)];
        Assert.Equal(Math.Max(1, holding.Length), referrer.Slots);
        switch (referrer.Kind)
        {
            case ReferenceKind.DependentHandle:
                Assert.Equal((null, null), (referrer.Field, referrer.Index));
                Assert.Contains(heap.Runtime.EnumerateHandles(), h => h.HandleKind == ClrHandleKind.Dependent && h.Object.Address == address && h.Dependent.Address == target);
                break;
            case ReferenceKind.Element:
                Assert.True(type.IsArray, $"{referrer.Type} is not an array.");
                ulong element = type.GetArrayElementAddress(address, referrer.Index!.Value);
                if (referrer.Field is null)
                {
                    Assert.Equal(target, Read(heap, element));
                }
                else
                {
                    Assert.Contains(FieldOffsets(type.ComponentType!, referrer.Field), o => Read(heap, element + (ulong)o) == target);
                }

                break;
            default:
                Assert.Equal(ReferenceKind.Field, referrer.Kind);
                Assert.Null(referrer.Index);
                int offset = holding[0].Offset;
                Assert.Equal(target, Read(heap, address + (ulong)heap.Runtime.DataTarget.DataReader.PointerSize + (ulong)offset));
                if (referrer.Field is { } field)
                {
                    Assert.Contains(offset, FieldOffsets(type, field));
                }
                else
                {
                    // Such as the saved locals a runtime async continuation keeps after its declared fields.
                    Assert.DoesNotContain(offset, ReferenceFieldOffsets(type));
                }

                break;
        }
    }

    // Where each reference field of a type is, through every struct held inline.
    private static IEnumerable<int> ReferenceFieldOffsets(ClrType type) =>
        type.Fields.SelectMany(f => f.IsObjectReference ? [f.Offset]
            : f is { ElementType: ClrElementType.Struct, Type: { } inner } ? ReferenceFieldOffsets(inner).Select(o => f.Offset + o) : []);

    // Where a field can be, a struct's field as outer.inner, from where the fields start; backing fields go by property.
    // A type can declare a field with the name of a base type's field, as PooledByteBufferWriter's _stream does, so a
    // name can be at more than one offset. A name can hold dots itself, as that of an explicitly implemented property,
    // such as Http1Connection's IHostContextContainer<TContext>.HostContext, does.
    private static IEnumerable<int> FieldOffsets(ClrType type, string path) =>
        type.Fields.SelectMany(f => HeapGraph.FieldName(f.Name) is var name && name == path ? [f.Offset]
            : path.StartsWith($"{name}.", StringComparison.Ordinal) && f.Type is { } inner ? FieldOffsets(inner, path[(name.Length + 1)..]).Select(o => f.Offset + o)
            : []);

    private static ulong Read(ClrHeap heap, ulong address) =>
        heap.Runtime.DataTarget.DataReader.ReadPointer(address);

    private struct Children() : IChildVisitor
    {
        public List<ulong> Addresses { get; } = [];

        public readonly void Visit(scoped ReadOnlySpan<ulong> children) => Addresses.AddRange(children);
    }

    private static ulong Parse(string address) => ObjectReport.TryParseAddress(address, out ulong value) ? value : throw new FormatException(address);
}
