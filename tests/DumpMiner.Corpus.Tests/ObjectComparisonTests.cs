// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>Compares objects of corpus dumps and checks each result against the values the object report and ClrMD read.</summary>
public sealed class ObjectComparisonTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Two_objects_differ_where_their_fields_elements_or_text_do(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrHeap heap = session.Runtime!.Heap;
        ClrObject[] objects = [.. heap.EnumerateObjects().Where(o => o is { IsValid: true, IsFree: false, Type: not null })];

        // The type with the most instances that have fields, its first two instances, and the same for byte arrays and strings.
        ClrObject[] plain = [.. objects.Where(o => !o.Type!.IsString && !o.Type.IsArray && o.Type.Fields.Length > 1)
            .GroupBy(o => o.Type!.MethodTable).MaxBy(g => g.Count())!.Take(2)];
        ClrObject[] bytes = [.. objects.Where(o => o.Type!.DisplayName == "System.Byte[]").OrderByDescending(o => o.Size).Take(2)];
        long comparedElements = 0;
        long differingInBoth = 0;
        ClrObject[] strings = [.. objects.Where(o => o.Type!.IsString).OrderByDescending(o => o.Size).Take(2)];

        // An object is equal to itself, whatever it holds, but for structs nested too deep to list their fields, and for
        // elements the dump lacks: macOS leaves memory out that the process never wrote, as in a web server's new buffer.
        int lacking = Values(bytes[0]).Count(static v => v is null);
        foreach (ClrObject obj in (ClrObject[])[plain[0], bytes[0], strings[0]])
        {
            ObjectComparison self = Compare(session, obj, obj);
            long unknown = obj == bytes[0] ? lacking : self.Fields?.Count(f => f.Equal is null && f.Left!.Kind == ObjectValueKind.Struct) ?? 0;
            Assert.Equal((true, unknown == 0 ? true : null, 0L, unknown), (self.SameType, self.Equal, self.Differences, self.NotCompared));
        }

        // Fields: equal exactly where the object report reads the same value or reference on both sides.
        ObjectComparison fields = Compare(session, plain[0], plain[1]);
        ObjectReport left = ObjectReport.Read(session, plain[0].Address, new ObjectOptions(), TestContext.Current.CancellationToken);
        ObjectReport right = ObjectReport.Read(session, plain[1].Address, new ObjectOptions(), TestContext.Current.CancellationToken);
        Assert.Equal((true, ComparedContent.Fields), (fields.SameType, fields.Compared));
        Assert.Equal(left.Fields, fields.Fields!.Select(f => f.Left));
        Assert.Equal(right.Fields, fields.Fields!.Select(f => f.Right));
        // A struct whose fields are not listed, of one type on both sides, is equal when it has no fields and otherwise unknown.
        Assert.All(fields.Fields!.Where(f => f.Left!.Kind == ObjectValueKind.Struct), f => Assert.NotEqual(false, f.Equal));
        foreach (FieldComparison field in fields.Fields!.Where(f => f.Left!.Kind != ObjectValueKind.Struct))
        {
            bool? expected = field.Left!.Kind == ObjectValueKind.Value && (field.Left.Value is null || field.Right!.Value is null)
                ? null
                : field.Left.Value == field.Right!.Value && field.Left.Address == field.Right.Address;
            Assert.True(expected == field.Equal, $"{field.Name}: {field.Left.Value ?? field.Left.Address} and {field.Right!.Value ?? field.Right.Address} compared {field.Equal}.");
        }

        Assert.Equal(fields.Fields!.Count(f => f.Equal == false), fields.Differences);

        // Elements: every index where the values differ, and each index only one array has, listed a page at a time.
        // The three largest arrays of bytes and of objects, each pair of them. Arrays of millions of elements that all
        // differ are listed up to a bound, past which the counts and the next index still cover every element.
        const int Listed = 1 << 16;
        foreach (string arrayType in (string[])["System.Byte[]", "System.Object[]"])
        {
            ClrObject[] arrays = [.. objects.Where(o => o.Type!.DisplayName == arrayType).OrderByDescending(o => o.Size).Take(3)];
            Dictionary<ulong, string?[]> values = arrays.ToDictionary(o => o.Address, Values);
            foreach ((ClrObject a, ClrObject b) in (ValueTuple<ClrObject, ClrObject>[])[.. arrays.SelectMany((a, i) => arrays.Skip(i + 1).Select(b => (a, b)))])
            {
                string?[] leftValues = values[a.Address];
                string?[] rightValues = values[b.Address];
                int shared = Math.Min(leftValues.Length, rightValues.Length);
                // An element the dump lacks on either side is not compared: listed, but counted apart from the differences.
                int[] unreadable = [.. Enumerable.Range(0, shared).Where(i => leftValues[i] is null || rightValues[i] is null)];
                int[] differing = [.. Enumerable.Range(0, Math.Max(leftValues.Length, rightValues.Length))
                    .Where(i => i >= shared || (leftValues[i] is { } l && rightValues[i] is { } r && l != r))];
                int[] listed = [.. differing.Union(unreadable).Order()];
                ObjectComparison all = Compare(session, a, b, new ComparisonOptions { MaxElements = listed.Length > Listed ? Listed : 0 });
                Assert.Equal(
                    (ComparedContent.Elements, (long)differing.Length, (long)unreadable.Length, listed.Length > Listed ? listed[Listed] : (int?)null),
                    (all.Compared, all.Differences, all.NotCompared, all.Elements!.NextElement));
                Assert.Equal((listed.Length, 0, listed.Length > Listed), (all.Elements.Total, all.Elements.Skip, all.Elements.Truncated));
                Assert.Equal(listed.Take(Listed), all.Elements.Items.Select(i => i.Index));
                // An element only one array has is listed as the object report reads it: one the dump lacks reads as null.
                HashSet<int> notRead = [.. unreadable];
                Assert.All(all.Elements.Items.Where(i => !notRead.Contains(i.Index)), i => Assert.Equal(
                    (i.Index < leftValues.Length ? leftValues[i.Index] ?? "null" : null, i.Index < rightValues.Length ? rightValues[i.Index] ?? "null" : null, (bool?)false),
                    (i.Left is { } l ? l.Value ?? l.Address ?? "null" : null, i.Right is { } r ? r.Value ?? r.Address ?? "null" : null, i.Equal)));
                Assert.All(all.Elements.Items.Where(i => notRead.Contains(i.Index)), i => Assert.Null(i.Equal));

                ObjectComparison page = Compare(session, a, b, new ComparisonOptions { ElementOffset = 1, MaxElements = 5 });
                int[] fromOne = [.. listed.Where(i => i >= 1)];
                Assert.Equal(fromOne.Take(5), page.Elements!.Items.Select(i => i.Index));
                Assert.Equal(fromOne.Length > 5 ? fromOne[5] : null, page.Elements.NextElement);
                Assert.Equal((listed.Length, listed.Length - fromOne.Length, fromOne.Length > 5), (page.Elements.Total, page.Elements.Skip, page.Elements.Truncated));

                ObjectComparison pastEnd = Compare(session, a, b, new ComparisonOptions { ElementOffset = int.MaxValue, MaxElements = 5 });
                Assert.Equal((listed.Length, listed.Length, false, 0), (pastEnd.Elements!.Total, pastEnd.Elements.Skip, pastEnd.Elements.Truncated, pastEnd.Elements.Items.Count));
                comparedElements += shared - unreadable.Length;
                differingInBoth += differing.Count(i => i < shared);
            }
        }

        // Text: the characters that differ and where the first one is, never the text.
        string leftText = strings[0].AsString(int.MaxValue)!;
        string rightText = strings[1].AsString(int.MaxValue)!;
        int common = Math.Min(leftText.Length, rightText.Length);
        int[] differingCharacters = [.. Enumerable.Range(0, common).Where(i => leftText[i] != rightText[i])];
        ObjectComparison text = Compare(session, strings[0], strings[1]);
        Assert.Equal(ComparedContent.Text, text.Compared);
        Assert.Equal(differingCharacters.Length + Math.Abs(leftText.Length - rightText.Length), text.Differences);
        Assert.Equal(new TextComparison(leftText.Length, rightText.Length, differingCharacters.Length > 0 ? differingCharacters[0] : leftText.Length == rightText.Length ? null : common), text.Text);

        // Both outcomes were met: elements that two arrays hold equal, and elements they hold different.
        Assert.InRange(differingInBoth, 1, comparedElements - 1);

        // A string and an array do not compare.
        ObjectComparison none = Compare(session, strings[0], bytes[0]);
        Assert.Equal((false, ComparedContent.None, false, (long?)null), (none.SameType, none.Compared, none.Equal, none.Differences));
    }

    // An element's value as the object report writes it: a number, or a referenced object's address or "null"; null when
    // the dump lacks the element's memory. ClrMD reads a run of elements whole or not at all, so a run it cannot read is
    // read again one element at a time.
    private static string?[] Values(ClrObject array)
    {
        ClrArray elements = array.AsArray();
        return array.Type!.DisplayName == "System.Byte[]"
            ? Read<byte>(elements, b => b.ToString(System.Globalization.CultureInfo.InvariantCulture))
            : Read<nuint>(elements, p => p == 0 ? "null" : $"0x{p:x}");
    }

    private static string?[] Read<T>(ClrArray elements, Func<T, string> format)
        where T : unmanaged
    {
        if (elements.Length == 0)
        {
            return [];
        }

        return elements.ReadValues<T>(0, elements.Length) is { } all
            ? [.. all.Select(format)]
            : [.. Enumerable.Range(0, elements.Length).Select(i => elements.ReadValues<T>(i, 1) is [var value] ? format(value) : null)];
    }

    private static ObjectComparison Compare(DumpSession session, ClrObject left, ClrObject right, ComparisonOptions? options = null)
    {
        ObjectComparison comparison = ObjectComparison.Compare(session, left.Address, right.Address, options ?? new ComparisonOptions(), TestContext.Current.CancellationToken);
        Assert.Equal((AnalysisStatus.Complete, $"0x{left.Address:x}", $"0x{right.Address:x}"), (comparison.Status, comparison.Left!.Address, comparison.Right!.Address));
        return comparison;
    }
}
