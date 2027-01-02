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
        ClrObject[] objects = Objects(heap);
        var signatures = new FieldSignatures(session);
        foreach (ClrObject obj in Sample(objects))
        {
            // All the elements of an array of references, to compare them with ClrMD's; the first 100 of another.
            int maxElements = obj.Type!.ComponentType is { IsObjectReference: true } ? 0 : ObjectOptions.DefaultMaxElements;
            ObjectReport report = ObjectReport.Read(session, obj.Address, new ObjectOptions { MaxElements = maxElements, MaxTextLength = 0 }, TestContext.Current.CancellationToken);

            Assert.Equal(AnalysisStatus.Complete, report.Status);
            Assert.Equal((Address(obj.Address), obj.Type!.DisplayName, (long)obj.Size), (report.Target!.Address, report.Target.Type, report.Target.Size));
            Assert.NotNull(report.Target.Generation);
            Assert.Equal(1, new object?[] { report.Fields, report.Elements, report.Text }.Count(part => part is not null));

            // The type as the runtime describes it, and the header word in front of the object.
            Assert.Equal(Address(obj.Type.MethodTable), report.MethodTable);
            Assert.Equal((obj.Type.MetadataToken & 0xFFFFFF) == 0 ? null : $"0x{obj.Type.MetadataToken:x8}", report.TypeToken);
            Assert.Equal(Path.GetFileName(obj.Type.Module?.Name), report.TypeModule);
            Assert.True(session.Runtime.DataTarget.DataReader.Read(obj.Address - 4, out uint header));
            Assert.Equal($"0x{header:x8}", report.Header!.Value);
            // A string on .NET Framework keeps the state of its characters in bits 31-30, not the finalizer bit.
            bool stringChars = obj.Type.IsString && session.Runtime.ClrInfo.Flavor == ClrFlavor.Desktop;
            Assert.Equal((header & 0x40000000) != 0 && !stringChars, report.Header.FinalizerSuppressed);
            Assert.Equal(obj.Type.IsException, report.Exception is not null);
            Assert.Null(report.Retained);
            AssertLayout(session.Runtime.DataTarget.DataReader, obj, report);

            // Each field is where ClrMD reads it, with its token; the fields of a struct held inline follow its start.
            foreach (ClrInstanceField field in report.Fields is null ? [] : obj.Type.Fields)
            {
                string name = HeapGraph.FieldName(field);
                long offset = (long)(field.GetAddress(obj.Address, interior: false) - obj.Address);
                ObjectField[] read = [.. report.Fields!.Where(f => (f.Name == name || f.Name.StartsWith(name + ".", StringComparison.Ordinal))
                    && (f.DeclaringType ?? field.ContainingType?.DisplayName) == field.ContainingType?.DisplayName)];
                if (read is [{ } whole] && whole.Name == name)
                {
                    Assert.Equal((offset, (field.Token & 0xFFFFFF) == 0 ? null : $"0x{field.Token:x8}"), ((long)whole.Offset, whole.Token));
                }
                else
                {
                    // ClrMD's size of a struct field can be too small (16 for an async state machine), so only the object bounds it.
                    Assert.All(read, inner => Assert.InRange((ulong)inner.Offset, (ulong)offset, obj.Size - 1));
                }
            }

            // A struct field is listed whole only where its fields are not, and says why: its type has none or is not
            // described, or it lies deeper in structs than they are listed.
            foreach (ObjectField field in report.Fields ?? [])
            {
                Assert.Equal(field.Kind == ObjectValueKind.Struct, field.StructNote is not null);
                Assert.True(field.StructNote != StructNote.TooDeep || field.Name.Count(c => c == '.') == ObjectReader.MaxStructDepth, $"{field.Name} is not too deep.");
            }

            // ClrMD takes a reference to an object of a type that was never loaded for a struct.
            foreach (ClrInstanceField field in report.Fields is null ? [] : obj.Type.Fields.Where(f => f.ElementType == ClrElementType.Struct && f.Type is not ({ IsEnum: true } or { DisplayName: "System.Void" })))
            {
                string name = HeapGraph.FieldName(field);
                bool described = signatures.TypeOf(field) is { MethodTable: not 0 } fieldType && !IsOtherLayout(fieldType, signatures) && Fits(obj, field, pointerSize, signatures);
                StructNote? expected = !described ? signatures.NullablePrimitive(field) is null ? StructNote.TypeNotDescribed : null
                    : signatures.TypeOf(field)!.Fields.Length == 0 ? StructNote.NoFields
                    : null;
                ObjectField[] whole = [.. report.Fields!.Where(f => f.Name == name && (f.DeclaringType ?? field.ContainingType?.DisplayName) == field.ContainingType?.DisplayName)];
                Assert.Equal(expected, whole is [{ } one] ? one.StructNote : null);
            }

            // An element of structs gives its fields, none for a struct that has none, or says why they were not read.
            foreach (ArrayElement element in report.Elements?.Items ?? [])
            {
                Assert.Equal(element.Kind == ObjectValueKind.Struct && element.StructNote is null or StructNote.NoFields, element.Fields is not null);
                Assert.True(element.Kind == ObjectValueKind.Struct || element.StructNote is null, $"Element {element.Index} is not a struct.");
            }

            foreach (ClrInstanceField field in obj.Type.Fields.Where(f => f.IsObjectReference))
            {
                ClrObject target = field.ReadObject(obj.Address, interior: false);
                ObjectField read = Assert.Single(report.Fields!, f => f.Name == HeapGraph.FieldName(field) && (f.DeclaringType ?? field.ContainingType?.DisplayName) == field.ContainingType?.DisplayName);
                Assert.Equal((ObjectValueKind.Reference, target.Address == 0 ? null : Address(target.Address)), (read.Kind, read.Address));
            }

            // A string's own fields are its length and first character, shown as its text.
            foreach (ClrInstanceField field in report.Fields is null ? [] : obj.Type.Fields.Where(f => f.Type is { IsEnum: false }))
            {
                if (ValueOf(field, obj.Address) is { } value)
                {
                    Assert.Equal(value, Assert.Single(report.Fields!, f => f.Name == HeapGraph.FieldName(field) && (f.DeclaringType ?? field.ContainingType?.DisplayName) == field.ContainingType?.DisplayName).Value);
                }
            }

            // A string's text and length are ClrMD's.
            if (report.Text is { } text)
            {
                Assert.Equal((obj.AsString(int.MaxValue)!.Length, false), (text.Length, text.Truncated));
                Assert.Equal(obj.AsString(int.MaxValue)!.Length, text.Value!.Length);
            }

            // The elements of an array of ints or bytes are the values ClrMD reads, which checks where each one is. ClrMD takes
            // every enum for an int, also one of a byte each.
            if (report.Elements is { Items: [_, ..] values } && obj.Type.ComponentType is { IsEnum: false, ElementType: ClrElementType.Int32 or ClrElementType.UInt8 } && obj.Type.ElementType == ClrElementType.SZArray)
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

        // Every type's fields lie within its objects, not only the sampled ones'. A struct field known only by its generic
        // definition is listed whole when the definition lays a type parameter out as a reference, which is not how the
        // field's instantiation lays it out, and as its fields when every instantiation lays out alike.
        var reader = new ObjectReader(heap, signatures, TestContext.Current.CancellationToken);
        HashSet<ulong> seen = [];
        foreach (ClrObject obj in objects)
        {
            if (obj.Type is not { IsArray: false, IsString: false } type || !seen.Add(type.MethodTable))
            {
                continue;
            }

            List<int> sizes = [];
            List<ObjectField> fields = reader.Fields(type, obj.Address, interior: false, sizes);
            AssertCovers(ObjectLayouts.Read(session.Runtime, obj, type, fields, sizes, element: null), obj, pointerSize);
            foreach (ClrInstanceField field in type.Fields.Where(f => f.ElementType == ClrElementType.Struct && signatures.TypeOf(f) is { IsEnum: false } fieldType && IsGenericDefinition(fieldType)))
            {
                string name = HeapGraph.FieldName(field);
                if (signatures.NullablePrimitive(field) is not null)
                {
                    continue;
                }

                if (IsOtherLayout(signatures.TypeOf(field)!, signatures))
                {
                    Assert.Contains(fields, f => f.Name == name && f.StructNote == StructNote.TypeNotDescribed && f.Type is null);
                    Assert.DoesNotContain(fields, f => f.Name.StartsWith(name + ".", StringComparison.Ordinal));
                }
                else if (Fits(obj, field, pointerSize, signatures))
                {
                    Assert.DoesNotContain(fields, f => f.Name == name && f.StructNote == StructNote.TypeNotDescribed);
                }
            }

            // A nullable number reads the same whether the runtime's data access library gives its type or only the metadata does.
            foreach (ClrInstanceField field in type.Fields.Where(static f => f.ElementType == ClrElementType.Struct))
            {
                if (signatures.NullablePrimitive(field) is not { } number)
                {
                    continue;
                }

                string name = HeapGraph.FieldName(field);
                ulong at = field.GetAddress(obj.Address);
                int size = reader.ValueSize(number, null);
                ObjectField[] parts = [.. fields.Where(f => f.Name.StartsWith(name + ".", StringComparison.Ordinal) && (f.DeclaringType ?? field.ContainingType.DisplayName) == field.ContainingType.DisplayName)];
                Assert.Equal(
                    [($"{name}.hasValue", field.Offset + pointerSize, reader.ValueAt(ClrElementType.Boolean, null, at).Value), ($"{name}.value", field.Offset + pointerSize + size, reader.ValueAt(number, null, at + (ulong)size).Value)],
                    parts.Select(static f => (f.Name, f.Offset, f.Value)));
                Assert.All(parts, static f => Assert.True(f is { Kind: ObjectValueKind.Value, Type: not null, TypeMethodTable: not null, Token: not null }, $"{f}"));
            }
        }
    }

    // Whether the fields of the struct a field of the object is typed as fit the bytes the field has: up to the next
    // field, unless the type lays its fields out explicitly, or the object's end.
    private static bool Fits(ClrObject obj, ClrInstanceField field, int pointerSize, FieldSignatures signatures)
    {
        long end = (long)obj.Size - (2L * pointerSize);
        bool explicitLayout = (obj.Type!.TypeAttributes & System.Reflection.TypeAttributes.ExplicitLayout) != 0;
        long room = (explicitLayout ? end : obj.Type.Fields.Select(f => (long)f.Offset).Where(o => o > field.Offset).DefaultIfEmpty(end).Min()) - field.Offset;
        return signatures.TypeOf(field) is { } type && Span(type, pointerSize, signatures, 0) <= room;
    }

    // The bytes a struct type's fields span as ClrMD lays them out; a struct of a definition laid out otherwise counts one byte.
    private static long Span(ClrType type, int pointerSize, FieldSignatures signatures, int depth) => depth > ObjectReader.MaxStructDepth + 4 ? 0 : type.Fields.Select(f => f.Offset + (
        f.IsObjectReference ? pointerSize
        : f.ElementType == ClrElementType.Struct && signatures.TypeOf(f) is { IsEnum: false } inner ? (IsOtherLayout(inner, signatures) ? 1 : Span(inner, pointerSize, signatures, depth + 1))
        : f.Size)).DefaultIfEmpty(0).Max();

    // The type is the generic definition: the method table the module maps the type's token to, of a type with type parameters.
    private static bool IsGenericDefinition(ClrType type) =>
        type.Module is { } module
        && type.EnumerateGenericParameters().Any()
        && module.EnumerateTypeDefToMethodTableMap().Any(p => p.Token == type.MetadataToken && p.MethodTable == type.MethodTable);

    // A generic definition some instantiation lays out otherwise: it has a field of a type parameter, which ClrMD types as a
    // class with no method table, or of a struct type with no method table or laid out otherwise, or the instantiation may
    // keep the order declared, which the definition does not.
    private static bool IsOtherLayout(ClrType type, FieldSignatures signatures, int depth = 0) =>
        IsGenericDefinition(type)
        && (depth > ObjectReader.MaxStructDepth + 4 || type.Fields.Any(f => f.ElementType switch
        {
            ClrElementType.Class => f.Type is null or { MethodTable: 0 },
            ClrElementType.Struct => signatures.TypeOf(f) is not { MethodTable: not 0 } inner || (!inner.IsEnum && IsOtherLayout(inner, signatures, depth + 1)),
            ClrElementType.Var or ClrElementType.MVar => true,
            _ => false,
        }) || (!type.ContainsPointers && (type.TypeAttributes & System.Reflection.TypeAttributes.LayoutMask) != 0 && HasGaps([.. type.Fields.OrderBy(static f => f.Token)], signatures, depth)));

    private static bool HasGaps(ClrInstanceField[] declared, FieldSignatures signatures, int depth) =>
        declared.Where((f, i) => f.Offset != (i == 0 ? 0 : declared[i - 1].Offset + (
            declared[i - 1].ElementType == ClrElementType.Struct && signatures.TypeOf(declared[i - 1]) is { IsEnum: false } inner ? Span(inner, IntPtr.Size, signatures, depth + 1) : declared[i - 1].Size))).Any();

    /// <summary>
    /// The layout covers the object's bytes from its header slot to its end, part after part, with the bytes the dump
    /// holds there, each field at its offset, and an array's elements and a string's characters where they are.
    /// </summary>
    private static void AssertLayout(IDataReader memory, ClrObject obj, ObjectReport report)
    {
        ObjectLayout layout = report.Layout!;
        int pointerSize = memory.PointerSize;
        Assert.Equal(pointerSize, layout.PointerSize);
        Assert.Equal(obj.Type!.IsValueType, layout.Boxed);
        AssertCovers(layout, obj, pointerSize);
        byte[] bytes = new byte[Math.Min((long)obj.Size, ObjectLayout.MaxBytes)];
        Assert.Equal(bytes.Length, memory.Read(obj.Address - (ulong)pointerSize, bytes));
        Assert.Equal(Convert.ToHexStringLower(bytes), layout.Bytes);

        LayoutPart[] fields = [.. layout.Parts.Where(p => p.Kind is LayoutPartKind.Field or LayoutPartKind.UnlistedStruct)];
        Assert.All(fields, part => Assert.Contains(report.Fields!, f => f.Name == part.Field && f.Offset == part.Offset));
        Assert.InRange(fields.Length, 0, report.Fields?.Count ?? 0);
        if (report.Elements is { Total: > 0 } elements && ObjectReader.FirstElement(obj, obj.Type, elements.Total) is var first and not 0)
        {
            LayoutPart part = Assert.Single(layout.Parts, p => p.Kind == LayoutPartKind.Elements);
            Assert.Equal(((long)(first - obj.Address), (long)obj.Type.ComponentSize * elements.Total, (long?)elements.Total), (part.Offset, part.Size, part.Count));
        }

        if (report.Text is { Length: > 0 } text)
        {
            LayoutPart part = Assert.Single(layout.Parts, p => p.Kind == LayoutPartKind.Characters);
            Assert.Equal((pointerSize + 4L, 2L * text.Length, (long?)text.Length), (part.Offset, part.Size, part.Count));
        }
    }

    /// <summary>
    /// The parts run from the header slot to the object's end, one after another, without a gap: only fields an explicit
    /// layout puts at the same bytes overlap.
    /// </summary>
    private static void AssertCovers(ObjectLayout layout, ClrObject obj, int pointerSize)
    {
        Assert.Equal(
            pointerSize == 8 ? [LayoutPartKind.HeaderPadding, LayoutPartKind.HeaderWord, LayoutPartKind.MethodTable] : [LayoutPartKind.HeaderWord, LayoutPartKind.MethodTable],
            layout.Parts.Take(pointerSize == 8 ? 3 : 2).Select(p => p.Kind));
        long end = -pointerSize;
        foreach (LayoutPart part in layout.Parts)
        {
            Assert.True(part.Offset == end || (part.Offset < end && part.Kind == LayoutPartKind.Field), $"{obj.Type?.DisplayName}: {part} after {end}");
            Assert.True(part.Size > 0, $"{obj.Type?.DisplayName}: {part} is empty");
            end = Math.Max(end, part.Offset + part.Size);
        }

        Assert.True((long)obj.Size - pointerSize == end, $"{obj.Type?.DisplayName} at 0x{obj.Address:x}, of {obj.Size} bytes: its parts end {end} bytes from its address.");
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

    // Once a walk of the heap led ClrMD to a struct type, it finds it by its name for a field of that type too. What
    // describes the field without that lays it out as this type does: the instantiation all reference types share, and,
    // where the runtime's library gives no type, the definition, unless some instantiation is laid out otherwise.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_struct_field_is_laid_out_as_its_exact_type_is(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrHeap heap = session.Runtime!.Heap;
        var signatures = new FieldSignatures(session);
        var reader = new ObjectReader(heap, signatures, TestContext.Current.CancellationToken);
        HashSet<ulong> seen = [];
        Queue<ClrType> types = new(heap.EnumerateObjects().Select(static o => o.Type).OfType<ClrType>().Where(t => seen.Add(t.MethodTable)));
        int byDefinition = 0;
        HashSet<string> different = [];
        while (types.TryDequeue(out ClrType? type))
        {
            foreach (ClrInstanceField field in type.Fields.Where(static f => f.ElementType == ClrElementType.Struct))
            {
                if (signatures.TypeOf(field) is not { IsEnum: false } given)
                {
                    continue;
                }

                if (field.Type is { MethodTable: not 0 } exact && exact.MethodTable != given.MethodTable && exact.MetadataToken == given.MetadataToken && !IsGenericDefinition(exact) && !reader.IsOtherLayout(given))
                {
                    Compare(exact, given);
                }

                if (!IsGenericDefinition(given))
                {
                    if (signatures.Definition(field) is { } definition && !reader.IsOtherLayout(definition))
                    {
                        Compare(given, definition);
                        byDefinition += IsGenericDefinition(definition) ? 1 : 0;
                    }

                    if (seen.Add(given.MethodTable))
                    {
                        types.Enqueue(given);
                    }
                }
            }
        }

        Assert.Empty(different);
        // .NET Framework's libraries and those of .NET 8 have fewer of them, and a small program none.
        Assert.True(byDefinition > 0 || corpusCase.IsNetFramework || corpusCase.RuntimeMajorVersion < 9, $"No struct field of {id} is described by a generic definition.");

        void Compare(ClrType exact, ClrType given)
        {
            if (!Places(exact).SequenceEqual(Places(given)))
            {
                different.Add($"{exact.Name}: [{string.Join(' ', Places(exact))}], described as [{string.Join(' ', Places(given))}]");
            }
        }

        static IEnumerable<(string?, int, bool)> Places(ClrType type) => type.Fields.Select(static f => (f.Name, f.Offset, f.ElementType == ClrElementType.Struct));
    }

    public static TheoryData<string> Shapes => [.. CorpusCase.IdsOf("memory-shapes")];

    [Theory]
    [MemberData(nameof(Shapes))]
    public void A_field_of_a_type_that_was_never_loaded_is_a_reference(string id)
    {
        const string Unfilled = "DumpMiner.Corpus.Scenarios.Shapes.Unfilled";
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);

        RuntimeType type = RuntimeReport.ReadType(session, Unfilled, TestContext.Current.CancellationToken).Type!;
        string address = Assert.Single(Assert.Single(type.Statics!, static f => f.Name == "Current").Values).Address!;
        ObjectReport report = ObjectReport.Read(session, Hex.ParseAddress(address), new ObjectOptions(), TestContext.Current.CancellationToken);

        StaticField shared = Assert.Single(type.Statics!, static f => f.Name == "Shared");
        Assert.Null(shared.Type);
        Assert.All(shared.Values, static v => Assert.Equal((ObjectValueKind.Reference, null, null), (v.Kind, v.Address, v.Fields)));
        Assert.Equal(["Elsewhere", "Own"], report.Fields!.Select(static f => f.Name).Order());
        // The native images of .NET Framework hold the method tables of all their classes, also of one that was never loaded.
        Assert.All(report.Fields!, f => Assert.Equal((corpusCase.IsNetFramework && f.Name == "Elsewhere" ? "System.Net.Mail.Attachment" : null, ObjectValueKind.Reference, null, null), (f.Type, f.Kind, f.Address, f.StructNote)));
    }

    [Theory]
    [InlineData("http-client-per-request.net11.0")]
    [InlineData("http-client-per-request.net10.0")]
    public void An_HttpClient_shows_its_enum_member_and_the_fields_of_its_timeout_struct(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrObject client = session.Runtime!.Heap.EnumerateObjects().First(o => o.Type?.DisplayName == "System.Net.Http.HttpClient");

        ObjectReport report = ObjectReport.Read(session, client.Address, new ObjectOptions(), TestContext.Current.CancellationToken);
        IReadOnlyList<ObjectField> fields = report.Fields!;

        ObjectField policy = Assert.Single(fields, f => f.Name == "_defaultVersionPolicy");
        Assert.Equal((ObjectValueKind.Value, "0", "RequestVersionOrLower"), (policy.Kind, policy.Value, policy.EnumMember));

        // Every client of the scenario has an infinite timeout: -1 ms, held inline as a TimeSpan's ticks.
        ObjectField timeout = Assert.Single(fields, f => f.Name.StartsWith("_timeout", StringComparison.Ordinal));
        Assert.Equal(("_timeout._ticks", "System.Int64", ObjectValueKind.Value), (timeout.Name, timeout.Type, timeout.Kind));
        Assert.Equal(TimeSpan.FromMilliseconds(-1).Ticks.ToString(CultureInfo.InvariantCulture), timeout.Value);
        // The field that holds the TimeSpan says where it is and what it is, as dumpvc takes them.
        InlineStruct held = Assert.Single(report.Structs!, s => s.Name == "_timeout");
        Assert.Equal(("System.TimeSpan", "System.Private.CoreLib.dll", timeout.Offset, Hex.Address(client.Address + (ulong)timeout.Offset)), (held.Type, held.TypeModule, held.Offset, held.Address));
        Assert.Equal(Hex.Address(session.Runtime.Heap.GetTypeByName("System.TimeSpan")!.MethodTable), held.TypeMethodTable);
        Assert.Contains(fields, f => f.Name == "_maxResponseContentBufferSize" && f.Value == int.MaxValue.ToString(CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("async-hang.net11.0")]
    [InlineData("async-hang.net10.0")]
    public void A_struct_field_whose_fields_are_not_listed_says_why(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrHeap heap = session.Runtime!.Heap;

        // The result a Task that returns nothing keeps is a struct with no fields.
        ClrObject task = heap.EnumerateObjects().First(o => o.Type?.DisplayName == "System.Threading.Tasks.Task<System.Threading.Tasks.VoidTaskResult>");
        ObjectField result = Assert.Single(Read(session, task).Fields!, f => f.Name == "m_result");
        Assert.Equal(("System.Threading.Tasks.VoidTaskResult", ObjectValueKind.Struct, StructNote.NoFields), (result.Type, result.Kind, result.StructNote));

        // The bitmap of a SearchValues holds vectors of vectors: the innermost lie deeper than structs are listed. ClrMD
        // types them as Vector64's generic definition, whose one ulong every instantiation lays out alike.
        ClrObject search = heap.EnumerateObjects().First(o => o.Type?.DisplayName?.StartsWith("System.Buffers.ProbabilisticWithAsciiCharSearchValues<", StringComparison.Ordinal) == true);
        ObjectField[] deep = [.. Read(session, search).Fields!.Where(f => f.Name.StartsWith("_asciiState.Bitmap.", StringComparison.Ordinal))];
        Assert.Equal(["_asciiState.Bitmap._lower._lower", "_asciiState.Bitmap._lower._upper", "_asciiState.Bitmap._upper._lower", "_asciiState.Bitmap._upper._upper"], deep.Select(f => f.Name).Order(StringComparer.Ordinal));
        Assert.All(deep, f => Assert.Equal((ObjectValueKind.Struct, StructNote.TooDeep), (f.Kind, f.StructNote)));
        Assert.All(deep, f => Assert.StartsWith("System.Runtime.Intrinsics.Vector64<", f.Type, StringComparison.Ordinal));
    }

    // In the deadlock scenario two threads each hold one account's monitor and wait for the other's; in busy-lock one
    // thread holds the warehouse's. .NET 10 keeps a contended monitor in the sync block, .NET 11 in a
    // System.Threading.Lock that the sync block references.
    [Theory]
    [InlineData("deadlock.net10.0", 2)]
    [InlineData("deadlock.net11.0", 2)]
    [InlineData("busy-lock.net10.0", 1)]
    [InlineData("busy-lock.net11.0", 1)]
    public void Held_monitors_name_their_owner_and_a_net11_monitor_its_lock(string id, int held)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrHeap heap = session.Runtime!.Heap;
        bool net11 = id.EndsWith("net11.0", StringComparison.Ordinal);

        ObjectReport[] monitors = [.. heap.EnumerateObjects()
            .Where(o => o.IsValid && !o.IsFree && session.Runtime.DataTarget.DataReader.Read(o.Address - 4, out uint header) && (header & 0x0C000000) == 0x08000000)
            .Select(o => ObjectReport.Read(session, o.Address, new ObjectOptions(), TestContext.Current.CancellationToken))
            .Where(r => r.Header!.Monitor is not null)];

        Assert.Equal(held, monitors.Length);
        Assert.Equal(held, monitors.Select(r => r.Header!.Monitor!.Owner!.ManagedThreadId).Distinct().Count());
        Assert.All(monitors, r =>
        {
            ObjectHeader header = r.Header!;
            Assert.Equal(HeaderContent.SyncBlock, header.Content);
            Assert.Equal(1, header.Monitor!.Acquisitions);
            Assert.Equal(header.Monitor.OwnerThreadId, header.Monitor.Owner!.ManagedThreadId);
            Assert.Equal(net11, header.Monitor.Lock is not null);
            if (header.Monitor.Lock is { } lockAddress && ObjectReport.TryParseAddress(lockAddress, out ulong lockObject))
            {
                Assert.Equal("System.Threading.Lock", heap.GetObject(lockObject).Type?.DisplayName);
            }

            // .NET 11 describes the sync block's hash code; on 64-bit .NET 8 to 10 it is read from the sync block's memory.
            Assert.True(header.HashCodeKnown);
        });

        // The lock report finds the same owners by its own means.
        LockReport locks = LockReport.Read(session, TestContext.Current.CancellationToken);
        Assert.Subset(
            locks.Locks.Items.Where(l => l.Owner is not null).Select(l => (l.LockObject.Address, l.Owner!.ManagedThreadId)).ToHashSet(),
            monitors.Select(r => (r.Target!.Address, r.Header!.Monitor!.Owner!.ManagedThreadId)).ToHashSet());
    }

    [Theory]
    [InlineData("handled-exception.net11.0")]
    [InlineData("handled-exception.net10.0")]
    [InlineData("unhandled-exception.net11.0")]
    public void Exception_objects_carry_their_exception_and_thrown_ones_their_stack(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrObject[] exceptions = [.. session.Runtime!.Heap.EnumerateObjects().Where(o => o.IsValid && !o.IsFree && o.Type?.IsException == true)];

        ExceptionDetail[] read = [.. exceptions.Select(o => ObjectReport.Read(session, o.Address, new ObjectOptions(), TestContext.Current.CancellationToken).Exception!)];

        Assert.Equal(exceptions.Select(o => (Address(o.Address), o.Type!.DisplayName)), read.Select(e => (e.Address, (string?)e.Type)));
        Assert.Contains(read, e => e.FrameCount > 0);
        Assert.Contains(read, e => e is { Type: "System.OutOfMemoryException", FrameCount: 0 });
    }

    private static ObjectReport Read(DumpSession session, ClrObject obj) =>
        ObjectReport.Read(session, obj.Address, new ObjectOptions(), TestContext.Current.CancellationToken);

    // Without the runtimes, which say how each session opened them rather than anything about the object.
    private static string Json(ObjectReport report) =>
        JsonSerializer.Serialize(report with { Dump = report.Dump with { Runtimes = [] } }, AnalysisJsonContext.Default.ObjectReport);

    // About Samples objects spread over the heap, in heap order.
    private static ClrObject[] Sample(ClrHeap heap) => Sample(Objects(heap));

    private static ClrObject[] Objects(ClrHeap heap) => [.. heap.EnumerateObjects().Where(o => o.IsValid && !o.IsFree)];

    private static ClrObject[] Sample(ClrObject[] objects)
    {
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
