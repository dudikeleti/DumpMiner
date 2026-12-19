// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Reporting;
using DumpMiner.Serialization;

namespace DumpMiner.Tests.Reporting;

public sealed class MarkdownRuntimeWriterTests
{
    [Fact]
    public void A_types_method_table_is_written_part_by_part_and_its_flags_bit_by_bit()
    {
        RuntimeReport report = JsonSerializer.Deserialize(File.ReadAllText(RepositoryFiles.PathOf("tests/golden/1.1/runtime-report.json")), AnalysisJsonContext.Default.RuntimeReport)!;
        var shape = new StructShape
        {
            Type = "Shop.Money",
            MethodTable = "0x7f29a5ed4000",
            Size = 16,
            SizeFrom = StructSizeSource.Fields,
            Parts = [new LayoutPart(0, 8, LayoutPartKind.Field, "_units", null), new LayoutPart(8, 1, LayoutPartKind.Field, "_currency", null), new LayoutPart(9, 7, LayoutPartKind.Padding, null, null)],
            Fields = [new StructField("_units", null, "System.Int64", null, ObjectValueKind.Value, null), new StructField("_currency", null, "System.Byte", null, ObjectValueKind.Value, null)],
        };
        using var writer = new StringWriter();

        MarkdownRuntimeWriter.Write(report with { Type = report.Type! with { Struct = shape } }, writer);

        string text = writer.ToString();
        Assert.Contains("Read as .NET 11 lays it out; 64-bit.", text, StringComparison.Ordinal);
        Assert.Contains("| -24 | 8 | series[0].seriessize | 0xffffffffffffffd0 |  |", text, StringComparison.Ordinal);
        Assert.Contains("| +16 | 8 | m_pParentMethodTable | 0x7f29a5ed2028 | System.Runtime.ConstrainedExecution.CriticalFinalizerObject |", text, StringComparison.Ordinal);
        Assert.Contains("| 20 | 1 | enum_flag_HasFinalizer |", text, StringComparison.Ordinal);
        Assert.Contains("| 31-8 | 808 | enum_flag_TokenMask |", text, StringComparison.Ordinal);
        Assert.Contains("- +8, 40 bytes", text, StringComparison.Ordinal);
        Assert.Contains("16 bytes wherever it is stored", text, StringComparison.Ordinal);
        Assert.Contains("| +9 | 7 | padding |  |", text, StringComparison.Ordinal);

        // Without the metadata that decides its packing, its size is not known, and the text says why.
        using var unknown = new StringWriter();
        MarkdownRuntimeWriter.Write(report with { Type = report.Type! with { Struct = shape with { Size = null, SizeFrom = null, SizeNote = StructSizeNote.NoMetadata } } }, unknown);
        Assert.Contains("Its size is not known: its type is laid out sequentially or explicitly", unknown.ToString(), StringComparison.Ordinal);
    }
}
