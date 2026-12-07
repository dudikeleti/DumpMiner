// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;
using HeapObject = DumpMiner.Analysis.HeapObject;

namespace DumpMiner.Tests.Reporting;

public sealed class MarkdownObjectWriterTests
{
    [Fact]
    public void Struct_and_reference_elements_are_rows_and_the_shown_range_is_said()
    {
        ArrayElement[] items =
        [
            new() { Index = 1, Kind = ObjectValueKind.Struct, Value = null, EnumMember = null, Address = null, ObjectType = null, Fields = [Field("key", ObjectValueKind.Reference, address: "0x10", objectType: "System.String"), Field("value", ObjectValueKind.Value, value: "42")] },
            new() { Index = 2, Kind = ObjectValueKind.Reference, Value = null, EnumMember = null, Address = null, ObjectType = null, Fields = null },
        ];

        string markdown = Write(Report(new HeapObject("0x20", "Entry[]", 4096, ObjectGeneration.Large)) with { Elements = new ArrayElements(4, "Entry", Truncated: true, items) });

        Assert.Contains("- Size: 4.0 KiB (4,096 bytes), in the large object heap", markdown, StringComparison.Ordinal);
        Assert.Contains("4 elements of Entry, 1 to 2 shown.", markdown, StringComparison.Ordinal);
        Assert.Contains("| 1 | key = 0x10 (System.String); value = 42 |", markdown, StringComparison.Ordinal);
        Assert.Contains("| 2 | null |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Withheld_elements_say_none_shown()
    {
        string markdown = Write(Report(new HeapObject("0x20", "System.Byte[]", 2072, ObjectGeneration.Gen2)) with { Elements = new ArrayElements(2048, "System.Byte", Truncated: false, []) });

        Assert.Contains("2,048 elements of System.Byte, none shown.", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("| Index |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Text_is_fenced_past_its_backticks_and_cannot_send_controls_to_the_terminal()
    {
        string text = "a ``` b \u001B]52;c;eA==\u0007 \u202Egnp.exe\nline two";

        string markdown = Write(Report(new HeapObject("0x30", "System.String", 64, ObjectGeneration.Gen0)) with { Text = new StringText(text.Length, text, Truncated: false) });

        Assert.Contains("````\na ``` b U+001B]52;c;eA==U+0007 U+202Egnp.exe\nline two\n````", markdown.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.DoesNotContain('\u001B', markdown);
    }

    // Lone surrogates cannot be attribute arguments, so the cases are built here.
    [Fact]
    public void Half_of_a_surrogate_pair_becomes_the_replacement_character()
    {
        const char High = '\uD83D', Low = '\uDE00', Replacement = '\uFFFD';

        Assert.Equal("plain", ObjectReader.Sanitize("plain"));
        Assert.Equal($"a{High}{Low}b", ObjectReader.Sanitize($"a{High}{Low}b"));
        Assert.Equal($"a{Replacement}b", ObjectReader.Sanitize($"a{High}b"));
        Assert.Equal($"{Replacement}{Replacement}", ObjectReader.Sanitize($"{Low}{High}"));
        Assert.Equal($"end{Replacement}", ObjectReader.Sanitize($"end{High}"));
    }

    private static ObjectField Field(string name, ObjectValueKind kind, string? value = null, string? address = null, string? objectType = null) =>
        new() { Name = name, DeclaringType = null, Type = null, Kind = kind, Value = value, EnumMember = null, Address = address, ObjectType = objectType };

    private static ObjectReport Report(HeapObject target) => new()
    {
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Tool = ToolInfo.Current,
        Dump = new DumpSummary("/dumps/app.dmp", DumpOS.Linux, "X64", []),
        Status = AnalysisStatus.Complete,
        ReasonCode = null,
        Target = target,
        Fields = null,
        Elements = null,
        Text = null,
    };

    private static string Write(ObjectReport report)
    {
        using var writer = new StringWriter();
        MarkdownObjectWriter.Write(report, writer);
        return writer.ToString();
    }
}
