// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Tests.Reporting;

public sealed class MarkdownRetainedWriterTests
{
    private const string Cache = "Shop.Cache.Entries";

    private static readonly RetainedOwner List = Owner("0000000000000001", null, new OwnerRoot(RootKind.StaticField, Cache), [new OwnerStep("System.Collections.Generic.List<Shop.Item>", null)], 80 << 20);
    private static readonly RetainedOwner Items = Owner("0000000000000002", List.Signature, List.Root, [.. List.Steps, new OwnerStep("Shop.Item[]", "_items")], 79 << 20);
    private static readonly RetainedOwner Orphan = Owner("0000000000000003", "00000000000000ff", new OwnerRoot(RootKind.Stack, null), [new OwnerStep("Shop.Batch", null), new OwnerStep("System.Byte[]", "buffer")], 3 << 20);

    [Fact]
    public void Owners_nest_under_listed_parents_and_others_show_their_whole_chain()
    {
        string markdown = Write(Measured(truncated: false));

        Assert.Contains(
            """
            - 80.0 MiB: static field Shop.Cache.Entries > System.Collections.Generic.List\<Shop.Item\> (1 object, 1.0 KiB own)
              - 79.0 MiB: \_items: Shop.Item\[\] (1 object, 1.0 KiB own)
            - 3.0 MiB: thread stacks > Shop.Batch > buffer: System.Byte\[\] (1 object, 1.0 KiB own)

            """,
            markdown,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Root_names_say_the_kind_once()
    {
        string markdown = Write(Measured(truncated: false));

        Assert.Contains($"| 80.0 MiB | static field {Cache} |", markdown, StringComparison.Ordinal);
        Assert.Contains("| 3.0 MiB | strong handle to Shop.Session |", markdown, StringComparison.Ordinal);
        Assert.Contains("| 2.0 MiB | stack of thread 7 |", markdown, StringComparison.Ordinal);
        Assert.Contains("| 1.0 MiB | thread-static field Shop.Printer.t\\_pages |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_truncated_list_says_how_many_there_are()
    {
        string markdown = Write(Measured(truncated: true));

        Assert.Contains("The largest 4 of the 40 roots that retain at least 1.0 MiB.", markdown, StringComparison.Ordinal);
        Assert.Contains("The largest 3 of the 12 owners that retain at least 1.0 MiB.", markdown, StringComparison.Ordinal);
        Assert.Contains("Measured in 1235 ms.", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_later_page_says_where_it_starts()
    {
        RetainedReport report = Measured(truncated: true);
        string markdown = Write(report with
        {
            Roots = report.Roots! with { Skip = 10 },
            Owners = report.Owners! with { Skip = 12, Truncated = false, Items = [] },
        });

        Assert.Contains("The roots 11 to 14, largest first, of the 40 that retain at least 1.0 MiB.", markdown, StringComparison.Ordinal);
        Assert.Contains("No owner after the largest 12 of the 12 that retain at least 1.0 MiB.", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_report_without_a_heap_says_why_and_lists_nothing()
    {
        string markdown = Write(Report() with
        {
            Status = AnalysisStatus.Failed,
            ReasonCode = OutcomeReason.HeapNotInDump,
            Timing = new RetainedTiming(2.5, null, null),
        });

        Assert.Contains("- Status: failed, heap not in dump\n", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("## Roots", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("## Owners", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("Measured in", markdown, StringComparison.Ordinal);
    }

    private static RetainedReport Measured(bool truncated) => Report() with
    {
        Heap = new RetainedHeap(1_000, 90 << 20, 40, 1 << 20),
        Roots = new RetainedRoots(
            truncated ? 40 : 4,
            0,
            truncated,
            [
                new RetainedRoot(RootKind.StaticField, Cache, 80 << 20),
                new RetainedRoot(RootKind.Handle, "strong handle to Shop.Session", 3 << 20),
                new RetainedRoot(RootKind.Stack, "stack of thread 7", 2 << 20),
                new RetainedRoot(RootKind.ThreadStatic, "Shop.Printer.t_pages", 1 << 20),
            ]),
        Owners = new RetainedOwners(OwnerSignature.Version, truncated ? 12 : 3, 0, truncated, [List, Items, Orphan]),
    };

    private static RetainedReport Report() => new()
    {
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Tool = new ToolInfo { Name = "DumpMiner", Version = "2.0.0-test" },
        Dump = new DumpSummary("/dumps/shop.dmp", DumpOS.Linux, "X64", []),
        Status = AnalysisStatus.Complete,
        ReasonCode = null,
        Thresholds = new RetainedThresholds(3, 1 << 20),
        Heap = null,
        Roots = null,
        Owners = null,
        Timing = new RetainedTiming(1234.5, 1000, 234.5),
    };

    private static RetainedOwner Owner(string signature, string? parent, OwnerRoot root, IReadOnlyList<OwnerStep> steps, long retained) =>
        new(signature, parent, root, steps, retained, 1024, 1);

    private static string Write(RetainedReport report)
    {
        using var writer = new StringWriter { NewLine = "\n" };
        MarkdownRetainedWriter.Write(report, writer);
        return writer.ToString();
    }
}
