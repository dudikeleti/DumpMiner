// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Cli;

/// <summary>
/// The layout of an array of each shape the runtime lays out differently puts its elements where SOS's
/// <c>dumparray</c> prints them, and its bounds give the indexes <c>dumparray</c> prints, for corpus dumps of .NET 10 and 11.
/// </summary>
public sealed partial class SosAgreementTests
{
    // memory-shapes: the arrays of Shapes.Cabinet, of every shape but one. Its long[*] is left out: dumparray reads it as
    // a long[] (the bounds as elements, and the length's 4 bytes of padding as part of the length), and prints 11
    // elements from the wrong address.
    private static readonly string[] ArrayShapes = ["Grid", "Cube", "Jagged", "Points", "Mixed", "Words", "Letters", "Odd"];

    public static TheoryData<string> ArrayShapeCases() => Cases(["memory-shapes"]);

    [Theory]
    [MemberData(nameof(ArrayShapeCases))]
    public void Array_layouts_put_each_element_where_dumparray_prints_it(string id)
    {
        (string sos, string dump, _, string runtimeDirectory) = SosCase(id);
        using var session = DumpSession.Open(dump, cancellationToken: TestContext.Current.CancellationToken);
        IDataReader memory = session.Runtime!.DataTarget.DataReader;
        ClrObject cabinet = Assert.Single(session.Runtime.Heap.EnumerateObjects(), o => o.Type?.Name == "DumpMiner.Corpus.Scenarios.Shapes.Cabinet");
        ClrObject[] arrays = [.. ArrayShapes.Select(f => cabinet.ReadObjectField(f))];
        ObjectReport[] reports = [.. arrays.Select(a => ObjectReport.Read(session, a.Address, new ObjectOptions { MaxElements = 1 }, TestContext.Current.CancellationToken))];
        string[] outputs = Sos(sos, dump, runtimeDirectory, [.. arrays.Select(a => $"dumparray 0x{a.Address:x}")]);

        foreach ((ClrObject array, ObjectReport report, string output) in arrays.Zip(reports, outputs))
        {
            IReadOnlyList<LayoutPart> parts = report.Layout!.Parts;
            LayoutPart elements = Assert.Single(parts, p => p.Kind == LayoutPartKind.Elements);
            LayoutPart? bounds = parts.SingleOrDefault(p => p.Kind == LayoutPartKind.ArrayBounds);

            // The lengths of the dimensions, then their lower bounds, 4 bytes each; one dimension from 0 without them.
            int rank = (int)(bounds?.Count ?? 1);
            byte[] boundBytes = new byte[8 * rank];
            Assert.True(bounds is null || memory.Read(array.Address + (ulong)bounds.Offset, boundBytes) == boundBytes.Length);
            int[] lengths = bounds is null ? [(int)elements.Count!] : [.. Enumerable.Range(0, rank).Select(d => BinaryPrimitives.ReadInt32LittleEndian(boundBytes.AsSpan(4 * d)))];
            int[] lowerBounds = bounds is null ? [0] : [.. Enumerable.Range(0, rank).Select(d => BinaryPrimitives.ReadInt32LittleEndian(boundBytes.AsSpan(4 * (rank + d))))];

            Match header = ArrayShapeLine().Match(output);
            Assert.True(header.Success, output);
            Assert.Equal((rank, elements.Count), (int.Parse(header.Groups["rank"].Value), long.Parse(header.Groups["count"].Value)));

            // Each element in storage order, the last index changing fastest: dumparray prints where a value element is,
            // and what a reference element references.
            Match[] rows = [.. ArrayIndexedElementLine().Matches(output).Cast<Match>()];
            Assert.Equal(elements.Count, rows.Length);
            long size = elements.Size / elements.Count!.Value;
            bool references = array.Type!.ComponentType!.IsObjectReference;
            for (int k = 0; k < rows.Length; k++)
            {
                ulong at = array.Address + (ulong)(elements.Offset + (k * size));
                string value = rows[k].Groups["value"].Value;
                Assert.Equal(Index(k, lengths, lowerBounds), rows[k].Groups["index"].Value);
                Assert.Equal(references ? memory.ReadPointer(at) : at, value == "null" ? 0 : Parse(value));
            }
        }
    }

    // The indexes of the element at storage position k, as dumparray prints them: [i][j]...
    private static string Index(int k, int[] lengths, int[] lowerBounds)
    {
        int[] indexes = new int[lengths.Length];
        for (int d = lengths.Length - 1; d >= 0; d--)
        {
            indexes[d] = lowerBounds[d] + (k % lengths[d]);
            k /= lengths[d];
        }

        return string.Concat(indexes.Select(i => $"[{i}]"));
    }

    [GeneratedRegex(@"^Array:\s+Rank (?<rank>\d+), Number of elements (?<count>\d+)", RegexOptions.Multiline)]
    private static partial Regex ArrayShapeLine();

    [GeneratedRegex(@"^(?<index>(?:\[\d+\])+) (?<value>[0-9a-fA-F]{16}|null)\s*$", RegexOptions.Multiline)]
    private static partial Regex ArrayIndexedElementLine();
}
