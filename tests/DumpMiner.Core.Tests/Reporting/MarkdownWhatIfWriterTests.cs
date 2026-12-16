// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Tests.Reporting;

public sealed class MarkdownWhatIfWriterTests
{
    [Fact]
    public void A_measured_report_shows_the_cuts_what_they_free_and_who_keeps_the_rest()
    {
        string markdown = Write(Report() with
        {
            Cuts = [new WhatIfCut("root:Shop.Cache.Entries", 1), new WhatIfCut("field:Shop.Tile._image", 1_200)],
            Before = new HeapTotals(10_000, 90 << 20),
            After = new HeapTotals(7_000, 10 << 20),
            Freed = new FreedObjects(3_000, 80 << 20, new FreedTypes(3, 0, true, [new FreedType("System.Byte[]", 1_200, 75 << 20), new FreedType("Shop.Tile", 1_800, 5 << 20)])),
            Owners = new RetainedOwners(OwnerSignature.Version, 0, 0, false, []),
        });

        Assert.Contains("| root:Shop.Cache.Entries | 1 |\n| field:Shop.Tile.\\_image | 1,200 |\n", markdown, StringComparison.Ordinal);
        Assert.Contains("3,000 objects, 80.0 MiB (83,886,080 bytes): the live heap goes from 90.0 MiB to 10.0 MiB.", markdown, StringComparison.Ordinal);
        Assert.Contains("The largest 2 of the 3 types that free at least 1.0 MiB.", markdown, StringComparison.Ordinal);
        Assert.Contains("| 75.0 MiB | 1,200 | System.Byte\\[\\] |", markdown, StringComparison.Ordinal);
        Assert.Contains("0 owners retain at least 1.0 MiB.", markdown, StringComparison.Ordinal);
        Assert.Contains("Measured in 1500 ms.", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_report_without_a_heap_lists_the_cuts_and_nothing_else()
    {
        string markdown = Write(Report());

        Assert.Contains("- Status: failed, heap not in dump\n", markdown, StringComparison.Ordinal);
        Assert.Contains("| root:Shop.Cache.Entries | not measured |", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("## Freed", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("Measured in", markdown, StringComparison.Ordinal);
    }

    private static WhatIfReport Report() => new()
    {
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Tool = new ToolInfo { Name = "DumpMiner", Version = "2.0.0-test" },
        Dump = new DumpSummary("/dumps/shop.dmp", DumpOS.Linux, "X64", []),
        Status = AnalysisStatus.Failed,
        ReasonCode = OutcomeReason.HeapNotInDump,
        Thresholds = new RetainedThresholds(2, 1 << 20),
        Cuts = [new WhatIfCut("root:Shop.Cache.Entries", null)],
        Before = null,
        After = null,
        Freed = null,
        Owners = null,
        Timing = new WhatIfTiming(1500, 1000, 500),
    };

    private static string Write(WhatIfReport report)
    {
        using var writer = new StringWriter { NewLine = "\n" };
        MarkdownWhatIfWriter.Write(report, writer);
        return writer.ToString();
    }
}
