// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Cli;

/// <summary>
/// The bytes of a method table, as <c>runtime --type</c> lays them out, decode to what SOS's <c>dumpmt</c> prints, and a
/// struct's shape puts each field where <c>dumpvc</c> prints it in an array's element and <c>dumpobj</c> in a box, for
/// the type-layouts corpus dumps of .NET. The types every process loads are checked on every dump, with
/// <c>dumpmt -md</c>, by <see cref="Runtime_structures_are_those_sos_prints"/>.
/// </summary>
public sealed partial class SosAgreementTests
{
    private const string LayoutTypes = "DumpMiner.Corpus.Scenarios.Layouts.";

    // type-layouts: the named types of Layouts, and the field of Layouts.Holder that holds an array of each struct.
    private static readonly string[] LayoutClasses = ["Holder", "Ticket", "Circle", "IShape"];
    private static readonly (string Struct, string Array)[] LayoutStructs =
    [
        ("Padded", "PaddedArray"), ("Overlay", "OverlayArray"), ("Packed", "PackedArray"),
        ("Small", "SmallArray"), ("Mixed", "MixedArray"), ("Nested", "NestedArray"),
    ];

    public static TheoryData<string> TypeLayoutCases() => Cases(["type-layouts"]);

    [Theory]
    [MemberData(nameof(TypeLayoutCases))]
    public void Method_tables_of_each_kind_decode_to_what_dumpmt_prints(string id)
    {
        (string sos, string dump, _, string runtimeDirectory) = SosCase(id);
        LayoutObjects objects = ReadLayoutObjects(dump);

        // Classes with and without a finalizer, an interface and structs by name; arrays of structs, Nullable<int>, an
        // array of it and object[] by the method tables of objects, since runtime finds no array or generic instantiation
        // by name.
        string[] targets =
        [
            .. LayoutClasses.Concat(LayoutStructs.Select(s => s.Struct)).Select(t => LayoutTypes + t),
            .. objects.Arrays.Values.Select(a => a.MethodTable!),
            objects.Arrays["MaybeArray"].Elements!.ElementMethodTable!,
            objects.ObjectArray,
        ];
        RuntimeType[] types = [.. targets.Select(t => Read(AnalysisJsonContext.Default.RuntimeReport, "runtime", dump, "--offline", "--type", t).Type!)];
        string[] outputs = Sos(sos, dump, runtimeDirectory, [.. types.Select(t => $"dumpmt {t.MethodTable}")]);

        foreach ((RuntimeType type, string output) in types.Zip(outputs))
        {
            AssertSameLayout(type, output);
        }

        // What the declarations make of the flags, which dumpmt does not print.
        MethodTableLayout Layout(string name) => Assert.Single(types, t => t.Name == name).Layout!;
        Assert.Equal(1, FlagBits(Layout(LayoutTypes + "Ticket"), MethodTableBit.Finalizer));
        Assert.Equal(0, FlagBits(Layout(LayoutTypes + "Holder"), MethodTableBit.Finalizer));
        Assert.Equal(MethodTableCategory.Interface, Layout(LayoutTypes + "IShape").Category);
        Assert.Equal(MethodTableCategory.Nullable, Layout("System.Nullable<System.Int32>").Category);
        Assert.All(LayoutStructs, s => Assert.Equal(MethodTableCategory.ValueType, Layout(LayoutTypes + s.Struct).Category));
        Assert.All(types.Where(t => t.Name.EndsWith("[]", StringComparison.Ordinal)), t => Assert.Equal(MethodTableCategory.SingleDimensionArray, t.Layout!.Category));
    }

    [Theory]
    [MemberData(nameof(TypeLayoutCases))]
    public void Struct_shapes_put_each_field_where_dumpvc_and_dumpobj_print_it(string id)
    {
        (string sos, string dump, RuntimeSummary runtime, string runtimeDirectory) = SosCase(id);
        LayoutObjects objects = ReadLayoutObjects(dump);
        // dumpobj of this SOS crashes on .NET 10 dumps of Linux, as DumpMiner_lists_what_sos_prints says.
        bool dumpObj = runtime.Version is { } version && Version.Parse(version).Major >= 11;

        // Each struct with the array of it, and Nullable<int> with Holder.MaybeArray, which has no box: a boxed
        // Nullable<int> is a boxed int.
        var structs = new List<(RuntimeType Type, ObjectReport Array, ObjectReport? Box)>();
        foreach ((string name, string array) in LayoutStructs.Append(("Maybe", "MaybeArray")))
        {
            string type = name == "Maybe" ? objects.Arrays[array].Elements!.ElementMethodTable! : LayoutTypes + name;
            RuntimeType read = Read(AnalysisJsonContext.Default.RuntimeReport, "runtime", dump, "--offline", "--type", type).Type!;
            ObjectReport? box = objects.Boxes.GetValueOrDefault(Address(read.MethodTable));
            structs.Add((read, objects.Arrays[array], box));
        }

        // dumpmt of each array, for its component size, then dumpobj of each box.
        string[] outputs = Sos(sos, dump, runtimeDirectory, [
            .. structs.Select(s => $"dumpmt {s.Array.MethodTable}"),
            .. dumpObj ? structs.Where(s => s.Box is not null).Select(s => $"dumpobj {s.Box!.Target!.Address}") : []]);
        List<(string Name, long Offset, ulong MethodTable)>[] printed = SosStructFields(
            sos, dump, runtimeDirectory, [.. structs.Select(s => (Address(s.Type.MethodTable), Address(s.Array.Elements!.Items[0].Address!), s.Type.Struct!))]);
        int boxes = structs.Count;

        for (int i = 0; i < structs.Count; i++)
        {
            (RuntimeType type, ObjectReport array, ObjectReport? box) = structs[i];
            StructShape shape = type.Struct!;
            StructShape element = array.Layout!.Element!;
            Assert.Equal(StructSizeSource.Fields, shape.SizeFrom);
            Assert.Equal(StructSizeSource.ArrayElement, element.SizeFrom);

            // The size the runtime gave each element, which DumpMiner works out from the fields for the type itself.
            long componentSize = (long)Address(SosField(outputs[i], "ComponentSize"));
            (string, long, ulong)[] fields = [.. printed[i].OrderBy(f => f.Offset).ThenBy(f => f.Name, StringComparer.Ordinal)];
            foreach (StructShape s in (StructShape[])[shape, element])
            {
                Assert.Equal(componentSize, s.Size);
                (string Name, long Offset, ulong MethodTable)[] mine = [.. ShapeFields(s)];
                Assert.Equal(fields.Select(f => (f.Item1, f.Item2)), mine.Select(f => (f.Name, f.Offset)));

                // dumpvc prints the method table of a field's type as the runtime finds it from the field without
                // loading a type (GetFieldDescData calls FieldDesc::LookupFieldTypeHandle), and 0 where that finds none,
                // as for a byte or a short on Windows .NET 10. DumpMiner names the type's method table all the same.
                foreach (((_, _, ulong sosTable), (string name, _, ulong table)) in fields.Zip(mine))
                {
                    if (sosTable != 0)
                    {
                        Assert.Equal(sosTable, table);
                    }
                    else if (table != 0)
                    {
                        string typeName = Assert.Single(s.Fields, f => (f.StoredName ?? f.Name) == name).Type!;
                        Assert.Equal(table, Address(Read(AnalysisJsonContext.Default.RuntimeReport, "runtime", dump, "--offline", "--type", typeName).Type!.MethodTable));
                    }
                }

                AssertCovered(s);
            }

            // Nullable<T> from .NET 10: its method table holds the size and offset of its value field.
            if (type.Layout!.Parts.SingleOrDefault(p => p.Kind == MethodTablePartKind.NullableValue) is { } nullable)
            {
                LayoutPart value = Assert.Single(shape.Parts, p => p.Field == "value");
                Assert.Equal(value.Offset, Assert.Single(nullable.Bits!, b => b.Meaning == MethodTableBit.NullableValueOffset).Value);
                Assert.Equal(value.Size, Assert.Single(nullable.Bits!, b => b.Meaning == MethodTableBit.NullableValueSize).Value);
                Assert.Equal(fields.Single(f => f.Item1 == "value").Item2, value.Offset);
            }

            if (box is null)
            {
                continue;
            }

            // A box puts the struct's bytes right after its method table pointer.
            int pointer = box.Layout!.PointerSize;
            Assert.True(box.Layout.Boxed);
            Assert.Equal(
                ShapeFields(shape).Select(f => (f.Name, f.Offset + pointer)),
                box.Layout.Parts.Where(p => p.Kind == LayoutPartKind.Field).Select(p => (p.Field!, p.Offset)).OrderBy(f => f.Item2).ThenBy(f => f.Item1, StringComparer.Ordinal));
            if (dumpObj)
            {
                // dumpobj prints the struct's own fields, a struct held inline as one row at its first byte.
                Match[] rows = InstanceField().Matches(outputs[boxes++]).ToArray();
                Assert.Equal(
                    rows.Select(r => (r.Groups["name"].Value, (long)Parse(r.Groups["offset"].Value))).Order(),
                    ShapeFields(shape).GroupBy(f => f.Name.Split('.')[0]).Select(g => (g.Key, g.Min(f => f.Offset) + pointer)).Order());
            }
        }
    }

    // dumpmt, from the bytes of the method table: the base size, which for a string the DAC prints without the
    // terminating character (GetMethodTableData in the runtime's request.cpp takes 2 bytes off), the component size in
    // the flags' low 16 bits when they say the type has one (dumpmt prints none of 0), whether the type holds
    // references, the type's token from its row, the parent's and the module's addresses, and the number of interfaces.
    private static void AssertSameLayout(RuntimeType type, string output)
    {
        MethodTableLayout layout = Assert.IsType<MethodTableLayout>(type.Layout);
        Assert.True(layout.FormatKnown, $"{type.Name}: DumpMiner does not know the method table format of {layout.Format}.");
        MethodTablePart Part(MethodTablePartKind kind) => Assert.Single(layout.Parts, p => p.Kind == kind);

        ulong baseSize = Address(Part(MethodTablePartKind.BaseSize).Value!);
        Assert.Equal(type.Name == "System.String" ? baseSize - 2 : baseSize, Address(SosField(output, "BaseSize")));
        long componentSize = FlagBits(layout, MethodTableBit.HasComponentSize) == 1 ? FlagBits(layout, MethodTableBit.ComponentSize) : 0;
        Assert.Equal(componentSize, (long)(SosComponentSize().Match(output) is { Success: true } printed ? Parse(printed.Groups[1].Value) : 0));
        Assert.Equal(FlagBits(layout, MethodTableBit.ContainsPointers) == 1, bool.Parse(SosField(output, "Has GC Pointers")));

        // Before .NET 9 the row has its own 16 bits; from .NET 9 it is the high 24 bits of the word it shares with flags.
        MethodTablePart token = Assert.Single(layout.Parts, p => p.Kind is MethodTablePartKind.Token or MethodTablePartKind.Flags2AndToken);
        long row = token.Kind == MethodTablePartKind.Token ? (long)Address(token.Value!) : Assert.Single(token.Bits!, b => b.Meaning == MethodTableBit.Token).Value;
        Assert.Equal(0x02000000UL | (ulong)row, Address(SosField(output, "mdToken")));

        Assert.Equal(Address(Part(MethodTablePartKind.Parent).Value!), Address(SosField(output, "Parent")));
        Assert.Equal(Address(Part(MethodTablePartKind.Module).Value!), Address(SosField(output, "Module")));
        Assert.Equal(Address(Part(MethodTablePartKind.InterfaceCount).Value!), ulong.Parse(SosField(output, "Number of IFaces in IFaceMap"), CultureInfo.InvariantCulture));
    }

    // The value of a run of the flags' bits.
    private static long FlagBits(MethodTableLayout layout, MethodTableBit meaning) =>
        Assert.Single(Assert.Single(layout.Parts, p => p.Kind == MethodTablePartKind.Flags).Bits!, b => b.Meaning == meaning).Value;

    // The fields of a shape as dumpvc names them, flattened: its stored names, a struct's own fields after its name and a
    // dot, at offsets from the first byte, each with the method table of its declared type.
    private static IEnumerable<(string Name, long Offset, ulong MethodTable)> ShapeFields(StructShape shape) =>
        shape.Parts.Where(p => p.Kind == LayoutPartKind.Field)
            .Select(p => (Field: Assert.Single(shape.Fields, f => f.Name == p.Field), p.Offset))
            .Select(f => (f.Field.StoredName ?? f.Field.Name, f.Offset, Address(f.Field.TypeMethodTable ?? "0")))
            .OrderBy(f => f.Offset).ThenBy(f => f.Item1, StringComparer.Ordinal);

    // Every byte up to the struct's size is in a field or in padding, and no padding is in a field: fields overlap only
    // where an explicit layout puts them at the same bytes.
    private static void AssertCovered(StructShape shape)
    {
        int[] uses = new int[shape.Size!.Value];
        foreach (LayoutPart part in shape.Parts)
        {
            for (long b = part.Offset; b < part.Offset + part.Size; b++)
            {
                uses[b] |= part.Kind == LayoutPartKind.Padding ? 2 : 1;
            }
        }

        Assert.All(uses, use => Assert.True(use is 1 or 2, $"{shape.Type}: a byte is {(use == 0 ? "in no part" : "in a field and in padding")}."));
    }

    // dumpvc of each struct at its address, and of each struct it holds inline at the address dumpvc prints for it, round
    // after round: each field named and placed as the shape does, after the names of the fields that hold it and at its
    // offset from the outer struct's first byte, with the method table of its declared type.
    private static List<(string Name, long Offset, ulong MethodTable)>[] SosStructFields(string sos, string dump, string runtimeDirectory, (ulong MethodTable, ulong Address, StructShape Shape)[] structs)
    {
        List<(string, long, ulong)>[] fields = [.. structs.Select(_ => new List<(string, long, ulong)>())];
        List<(int Index, string Prefix, long Offset, ulong MethodTable, ulong Address)> pending = [.. structs.Select((s, i) => (i, string.Empty, 0L, s.MethodTable, s.Address))];
        while (pending.Count > 0)
        {
            string[] outputs = Sos(sos, dump, runtimeDirectory, [.. pending.Select(p => $"dumpvc {p.MethodTable:x} {p.Address:x}")]);
            List<(int, string, long, ulong, ulong)> next = [];
            foreach (((int index, string prefix, long offset, _, _), string output) in pending.Zip(outputs))
            {
                Match[] rows = InstanceField().Matches(output).ToArray();
                Assert.True(rows.Length > 0, output);
                foreach (Match row in rows)
                {
                    string name = prefix + row.Groups["name"].Value;
                    long at = offset + (long)Parse(row.Groups["offset"].Value);
                    ulong methodTable = Parse(row.Groups["mt"].Value);
                    if (structs[index].Shape.Parts.Any(p => p.Field?.StartsWith(name + ".", StringComparison.Ordinal) == true))
                    {
                        next.Add((index, name + ".", at, methodTable, Parse(row.Groups["value"].Value)));
                    }
                    else
                    {
                        fields[index].Add((name, at, methodTable));
                    }
                }
            }

            pending = next;
        }

        return fields;
    }

    // Layouts.Holder as the object command reads it, its arrays of structs, each boxed struct of Layouts by its method
    // table, and an object[].
    private sealed record LayoutObjects(ObjectReport Holder, Dictionary<string, ObjectReport> Arrays, Dictionary<ulong, ObjectReport> Boxes, string ObjectArray);

    private static LayoutObjects ReadLayoutObjects(string dump)
    {
        using var session = DumpSession.Open(dump, cancellationToken: TestContext.Current.CancellationToken);
        ClrObject[] objects = [.. session.Runtime!.Heap.EnumerateObjects().Where(o => o.Type?.Name is { } name && name.StartsWith(LayoutTypes, StringComparison.Ordinal))];
        ObjectReport Report(ulong address) => ObjectReport.Read(session, address, new ObjectOptions { MaxElements = 1 }, TestContext.Current.CancellationToken);
        ObjectReport holder = Report(Assert.Single(objects, o => o.Type!.Name == LayoutTypes + "Holder").Address);
        Dictionary<string, ObjectReport> arrays = holder.Fields!.Where(f => f.Name.EndsWith("Array", StringComparison.Ordinal)).ToDictionary(f => f.Name, f => Report(Address(f.Address!)));
        Dictionary<ulong, ObjectReport> boxes = objects.Where(o => o.Type!.IsValueType).DistinctBy(o => o.Type!.MethodTable).ToDictionary(o => o.Type!.MethodTable, o => Report(o.Address));
        ClrObject array = session.Runtime.Heap.EnumerateObjects().First(o => o.Type?.Name == "System.Object[]");
        return new LayoutObjects(holder, arrays, boxes, $"0x{array.Type!.MethodTable:x}");
    }

    [GeneratedRegex(@"^ComponentSize:\s+(?:0x)?([0-9a-fA-F]+)", RegexOptions.Multiline)]
    private static partial Regex SosComponentSize();
}
