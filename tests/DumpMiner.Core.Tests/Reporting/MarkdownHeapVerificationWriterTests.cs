// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Tests.Reporting;

public sealed class MarkdownHeapVerificationWriterTests
{
    [Fact]
    public void A_dump_written_during_a_garbage_collection_is_not_said_to_lack_the_heap()
    {
        string markdown = Write(Report(coverage: 1, walkable: false));

        Assert.Contains("- Status: failed, not checked because the dump was written during a garbage collection, so a heap walk can miss objects\n", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("heap not in dump", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_dump_without_the_whole_heap_says_so()
    {
        string markdown = Write(Report(coverage: 0.2, walkable: false));

        Assert.Contains("- Status: failed, heap not in dump\n", markdown, StringComparison.Ordinal);
    }

    private static HeapVerificationReport Report(double coverage, bool walkable) => new()
    {
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Tool = new ToolInfo { Name = "DumpMiner", Version = "2.0.0-test" },
        Dump = new DumpSummary(
            "/dumps/shop.dmp",
            DumpOS.Linux,
            "X64",
            [new RuntimeSummary(RuntimeKind.Core, "11.0.0", null, "/usr/share/dotnet/libcoreclr.so", null, [], 3, 1 << 20, coverage, walkable, false, null, null)]),
        Status = AnalysisStatus.Failed,
        ReasonCode = OutcomeReason.HeapNotInDump,
        Objects = 0,
        Segments = 0,
        SyncBlocks = 0,
        SyncBlockSource = null,
        Corruptions = null,
    };

    private static string Write(HeapVerificationReport report)
    {
        using var writer = new StringWriter { NewLine = "\n" };
        MarkdownHeapVerificationWriter.Write(report, writer);
        return writer.ToString();
    }
}
