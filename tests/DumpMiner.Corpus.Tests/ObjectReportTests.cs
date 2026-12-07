// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>Reads single objects of corpus dumps with <see cref="ObjectReport"/> and checks them against ClrMD.</summary>
public sealed class ObjectReportTests
{
    private const int Samples = 300;

    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Objects_across_the_heap_read_as_ClrMD_sees_them_and_only_from_their_start(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrHeap heap = session.Runtime!.Heap;
        int pointerSize = session.Runtime.DataTarget.DataReader.PointerSize;
        foreach (ClrObject obj in Sample(heap))
        {
            // All the elements of an array of references, to compare them with ClrMD's; the first 100 of another.
            int maxElements = obj.Type!.ComponentType is { IsObjectReference: true } ? 0 : ObjectOptions.DefaultMaxElements;
            ObjectReport report = ObjectReport.Read(session, obj.Address, new ObjectOptions { MaxElements = maxElements, MaxTextLength = 0 }, TestContext.Current.CancellationToken);

            Assert.Equal(AnalysisStatus.Complete, report.Status);
            Assert.Equal((Address(obj.Address), obj.Type!.Name, (long)obj.Size), (report.Target!.Address, report.Target.Type, report.Target.Size));
            Assert.NotNull(report.Target.Generation);
            Assert.Equal(1, new object?[] { report.Fields, report.Elements, report.Text }.Count(part => part is not null));
            foreach (ClrInstanceField field in obj.Type.Fields.Where(f => f.IsObjectReference))
            {
                ClrObject target = field.ReadObject(obj.Address, interior: false);
                ObjectField read = Assert.Single(report.Fields!, f => f.Name == HeapGraph.FieldName(field.Name) && (f.DeclaringType ?? field.ContainingType?.Name) == field.ContainingType?.Name);
                Assert.Equal((ObjectValueKind.Reference, target.Address == 0 ? null : Address(target.Address)), (read.Kind, read.Address));
            }

            // A string's own fields are its length and first character, shown as its text.
            foreach (ClrInstanceField field in report.Fields is null ? [] : obj.Type.Fields.Where(f => f.Type is { IsEnum: false }))
            {
                if (ValueOf(field, obj.Address) is { } value)
                {
                    Assert.Equal(value, Assert.Single(report.Fields!, f => f.Name == HeapGraph.FieldName(field.Name) && (f.DeclaringType ?? field.ContainingType?.Name) == field.ContainingType?.Name).Value);
                }
            }

            // A string's text and length are ClrMD's.
            if (report.Text is { } text)
            {
                Assert.Equal((obj.AsString(int.MaxValue)!.Length, false), (text.Length, text.Truncated));
                Assert.Equal(obj.AsString(int.MaxValue)!.Length, text.Value!.Length);
            }

            // The elements of an array of ints or bytes are the values ClrMD reads, which checks where each one is.
            if (report.Elements is { Items: [_, ..] values } && obj.Type.ComponentType?.ElementType is ClrElementType.Int32 or ClrElementType.UInt8 && obj.Type.ElementType == ClrElementType.SZArray)
            {
                string[] expected = obj.Type.ComponentType.ElementType == ClrElementType.Int32
                    ? [.. obj.AsArray().ReadValues<int>(0, values.Count)!.Select(v => v.ToString(CultureInfo.InvariantCulture))]
                    : [.. obj.AsArray().ReadValues<byte>(0, values.Count)!.Select(v => v.ToString(CultureInfo.InvariantCulture))];
                Assert.Equal(expected, values.Select(e => e.Value));
            }

            // The elements of an array of references, of one dimension or several, are the references ClrMD reads.
            if (report.Elements is { Items: var items } && obj.Type.ComponentType is { IsObjectReference: true })
            {
                Assert.Equal(obj.AsArray().Length, items.Count);
                Assert.Equal(
                    obj.EnumerateReferenceAddresses(carefully: true, considerDependantHandles: false).Select(Address).Order(StringComparer.Ordinal),
                    items.Where(e => e.Address is not null).Select(e => e.Address!).Order(StringComparer.Ordinal));
            }

            // Every report serializes, whatever text the dump holds: no exception.
            _ = JsonSerializer.Serialize(report, AnalysisJsonContext.Default.ObjectReport);
            Assert.Throws<UnknownObjectException>(() => ObjectReport.Read(session, obj.Address + (ulong)pointerSize, new ObjectOptions(), TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public void Reading_an_array_can_be_cancelled()
    {
        var corpusCase = CorpusCase.Load("dictionary-cache.net11.0");
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrObject array = session.Runtime!.Heap.EnumerateObjects().First(o => o.Type?.IsArray == true && o.AsArray().Length > 0);

        Assert.Throws<OperationCanceledException>(() => ObjectReport.Read(session, array.Address, new ObjectOptions { MaxElements = 0 }, new CancellationToken(canceled: true)));
    }

    // The engine reads objects after an analysis has walked the heap; the command line reads them in a fresh session.
    // What ClrMD has already seen must not change the report.
    [Theory]
    [MemberData(nameof(Cases))]
    public void An_object_reads_the_same_in_a_fresh_session_and_after_a_heap_walk(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var walked = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, cancellationToken);
        ulong[] sample = [.. Sample(walked.Runtime!.Heap).Select(o => o.Address)];
        _ = TypeCensus.Take(walked, cancellationToken);

        string[] fresh;
        using (var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, cancellationToken))
        {
            fresh = [.. sample.Select(address => Json(ObjectReport.Read(session, address, new ObjectOptions(), cancellationToken)))];
        }

        Assert.Equal(fresh, sample.Select(address => Json(ObjectReport.Read(walked, address, new ObjectOptions(), cancellationToken))));
    }

    [Theory]
    [InlineData("http-client-per-request.net11.0")]
    [InlineData("http-client-per-request.net10.0")]
    public void An_HttpClient_shows_its_enum_member_and_the_fields_of_its_timeout_struct(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrObject client = session.Runtime!.Heap.EnumerateObjects().First(o => o.Type?.Name == "System.Net.Http.HttpClient");

        IReadOnlyList<ObjectField> fields = ObjectReport.Read(session, client.Address, new ObjectOptions(), TestContext.Current.CancellationToken).Fields!;

        ObjectField policy = Assert.Single(fields, f => f.Name == "_defaultVersionPolicy");
        Assert.Equal((ObjectValueKind.Value, "0", "RequestVersionOrLower"), (policy.Kind, policy.Value, policy.EnumMember));

        // Every client of the scenario has an infinite timeout: -1 ms, held inline as a TimeSpan's ticks.
        ObjectField timeout = Assert.Single(fields, f => f.Name.StartsWith("_timeout", StringComparison.Ordinal));
        Assert.Equal(("_timeout._ticks", "System.Int64", ObjectValueKind.Value), (timeout.Name, timeout.Type, timeout.Kind));
        Assert.Equal(TimeSpan.FromMilliseconds(-1).Ticks.ToString(CultureInfo.InvariantCulture), timeout.Value);
        Assert.Contains(fields, f => f.Name == "_maxResponseContentBufferSize" && f.Value == int.MaxValue.ToString(CultureInfo.InvariantCulture));
    }

    // Without the runtimes, which say how each session opened them rather than anything about the object.
    private static string Json(ObjectReport report) =>
        JsonSerializer.Serialize(report with { Dump = report.Dump with { Runtimes = [] } }, AnalysisJsonContext.Default.ObjectReport);

    // About Samples objects spread over the heap, in heap order.
    private static ClrObject[] Sample(ClrHeap heap)
    {
        ClrObject[] objects = [.. heap.EnumerateObjects().Where(o => o.IsValid && !o.IsFree)];
        int step = Math.Max(1, objects.Length / Samples);
        return [.. objects.Where((_, i) => i % step == 0)];
    }

    // A value field's value as ClrMD reads it, for the types whose text is plain; null for other fields.
    private static string? ValueOf(ClrInstanceField field, ulong address) => field.ElementType switch
    {
        ClrElementType.Boolean => field.Read<bool>(address, interior: false) ? "true" : "false",
        ClrElementType.Int32 => field.Read<int>(address, interior: false).ToString(CultureInfo.InvariantCulture),
        ClrElementType.UInt32 => field.Read<uint>(address, interior: false).ToString(CultureInfo.InvariantCulture),
        ClrElementType.Int64 => field.Read<long>(address, interior: false).ToString(CultureInfo.InvariantCulture),
        ClrElementType.Double => field.Read<double>(address, interior: false).ToString("R", CultureInfo.InvariantCulture),
        _ => null,
    };

    private static string Address(ulong value) => string.Create(CultureInfo.InvariantCulture, $"0x{value:x}");
}
