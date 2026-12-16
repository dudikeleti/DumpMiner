// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Tests.Reporting;

public sealed class MarkdownObjectComparisonWriterTests
{
    [Fact]
    public void Fields_are_side_by_side_with_whether_each_is_the_same()
    {
        FieldComparison[] fields =
        [
            new() { Name = "_buffer", DeclaringType = null, Left = Field("0x10"), Right = Field("0x20"), Equal = false },
            new() { Name = "_count", DeclaringType = null, Left = Field(value: "3"), Right = null, Equal = false },
            new() { Name = "_inner", DeclaringType = "Shop.Base", Left = Field(kind: ObjectValueKind.Struct), Right = Field(kind: ObjectValueKind.Struct), Equal = null },
        ];

        string markdown = Write(Comparison("Shop.Cart", "Shop.Cart") with { Compared = ComparedContent.Fields, Equal = false, Differences = 2, NotCompared = 1, Fields = fields });

        Assert.Contains("# 0x100 and 0x200 compared", markdown, StringComparison.Ordinal);
        Assert.Contains("- Result: 2 differences (same type), 1 not compared because the dump lacks their memory or the fields of a struct are not listed", markdown, StringComparison.Ordinal);
        Assert.Contains("| \\_buffer | 0x10 (System.Byte\\[\\]) | 0x20 (System.Byte\\[\\]) | no |", markdown, StringComparison.Ordinal);
        Assert.Contains("| \\_count | 3 | (none) | no |", markdown, StringComparison.Ordinal);
        const string Deep = "(struct nested 4 levels deep: the fields of structs are listed 3 levels deep)";
        Assert.Contains($"| \\_inner (of Shop.Base) | {Deep} | {Deep} | unknown |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Differing_elements_and_the_next_index_are_listed()
    {
        ElementDifference[] items =
        [
            new(3, Element(3, "0"), Element(3, "7"), false),
            new(9, Element(9, "1"), null, false),
        ];

        ObjectComparison comparison = Comparison("System.Byte[]", "System.Byte[]") with
        {
            Compared = ComparedContent.Elements,
            Equal = false,
            Differences = 40,
            NotCompared = 0,
            Elements = new ElementComparison(10, 9, 40, 0, true, 12, items),
        };
        string markdown = Write(comparison);
        string whole = Write(comparison with { Elements = new ElementComparison(10, 9, 2, 0, false, null, items) });
        string later = Write(comparison with { Elements = new ElementComparison(10, 9, 40, 5, true, 12, items) });

        Assert.Contains("The left array has 10 elements, the right 9.", markdown, StringComparison.Ordinal);
        Assert.Contains("Elements that differ, 1 to 2 of 40, at indexes 3 to 9; more from index 12:", markdown, StringComparison.Ordinal);
        Assert.Contains("Elements that differ, 3 to 9:", whole, StringComparison.Ordinal);
        Assert.Contains("Elements that differ, 6 to 7 of 40, at indexes 3 to 9; more from index 12:", later, StringComparison.Ordinal);
        Assert.Contains("| 3 | 0 | 7 | no |", markdown, StringComparison.Ordinal);
        Assert.Contains("| 9 | 1 | (none) | no |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Strings_say_where_they_first_differ_and_objects_of_other_kinds_say_why_nothing_compares()
    {
        string text = Write(Comparison("System.String", "System.String") with { Compared = ComparedContent.Text, Equal = false, Differences = 3, NotCompared = 0, Text = new TextComparison(5, 5, 2) });
        string none = Write(Comparison("System.String", "System.Byte[]") with { SameType = false, Compared = ComparedContent.None, Equal = false });

        Assert.Contains("Both strings have 5 characters.\nThey first differ at index 2.", text.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("- Result: not compared (different types): an array compares only with an array of its type or of references", none, StringComparison.Ordinal);
    }

    private static ObjectComparison Comparison(string leftType, string rightType) => new()
    {
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Tool = ToolInfo.Current,
        Dump = new DumpSummary("/dumps/app.dmp", DumpOS.Linux, "X64", []),
        Status = AnalysisStatus.Complete,
        ReasonCode = null,
        Left = new ComparedObject("0x100", leftType, "0x7f10", 48, ObjectGeneration.Gen2),
        Right = new ComparedObject("0x200", rightType, leftType == rightType ? "0x7f10" : "0x7f20", 48, ObjectGeneration.Gen0),
        SameType = leftType == rightType,
        Compared = null,
        Equal = null,
        Differences = null,
        NotCompared = null,
        Fields = null,
        Elements = null,
        Text = null,
    };

    private static ObjectField Field(string? address = null, string? value = null, ObjectValueKind? kind = null) => new()
    {
        Name = "f",
        StoredName = null,
        DeclaringType = null,
        Type = null,
        TypeMethodTable = null,
        Offset = 8,
        Token = null,
        Kind = kind ?? (address is null ? ObjectValueKind.Value : ObjectValueKind.Reference),
        StructNote = kind == ObjectValueKind.Struct ? StructNote.TooDeep : null,
        Value = value,
        EnumMember = null,
        Address = address,
        ObjectType = address is null ? null : "System.Byte[]",
    };

    private static ArrayElement Element(int index, string value) =>
        new() { Index = index, Kind = ObjectValueKind.Value, Value = value, EnumMember = null, Address = null, ObjectType = null, Fields = null, StructNote = null };

    private static string Write(ObjectComparison comparison)
    {
        using var writer = new StringWriter();
        MarkdownObjectComparisonWriter.Write(comparison, writer);
        return writer.ToString();
    }
}
