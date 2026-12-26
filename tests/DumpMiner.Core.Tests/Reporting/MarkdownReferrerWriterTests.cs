// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;
using HeapObject = DumpMiner.Analysis.HeapObject;

namespace DumpMiner.Tests.Reporting;

public sealed class MarkdownReferrerWriterTests
{
    private static readonly HeapObject Name = new("0x40", "System.String", 42, ObjectGeneration.Gen0);

    [Fact]
    public void Each_referrer_says_how_it_holds_the_object_and_a_page_says_where_it_is()
    {
        Referrer[] items =
        [
            Item("0x10", "Shop.Session", ReferenceKind.Field, "Owner.Name", index: null, slots: 1),
            Item("0x20", "Shop.Entry[]", ReferenceKind.Element, "key", index: 100, slots: 3),
            Item("0x30", "System.Object[]", ReferenceKind.Element, field: null, index: 7, slots: 2),
            Item("0x40", "Shop.Session", ReferenceKind.Field, field: null, index: null, slots: 1),
            Item("0x50", "Shop.Tag", ReferenceKind.DependentHandle, field: null, index: null, slots: 1),
        ];
        ReferrerTypeCount[] byType = [new("Shop.Session", 7), new("Shop.Entry[]", 1), new("System.Object[]", 1), new("Shop.Tag", 1)];
        var list = new ReferrerList(10, byType, Type: null, Matching: 10, Skip: 2, Truncated: true, items);

        string markdown = Write(Report(Name, live: true, [new PathRoot { Kind = RootKind.StaticField, Name = "Shop.Names.Last" }], list)).ReplaceLineEndings("\n");

        Assert.Contains("## Roots that reference it\n\n- static field Shop.Names.Last\n", markdown, StringComparison.Ordinal);
        Assert.Contains("10 objects of 4 types.\n\n| Objects | Type |\n|---:|---|\n| 7 | Shop.Session |\n| 1 | Shop.Entry\\[\\] |\n", markdown, StringComparison.Ordinal);
        Assert.Contains("Referrers 3 to 7 of 10, and how each references the object:", markdown, StringComparison.Ordinal);
        Assert.Contains("- Shop.Session at 0x10, in field Owner.Name.\n", markdown, StringComparison.Ordinal);
        Assert.Contains("- Shop.Entry\\[\\] at 0x20, in field key of element 100, and 2 more slots.\n", markdown, StringComparison.Ordinal);
        Assert.Contains("- System.Object\\[\\] at 0x30, in element 7, and 1 more slot.\n", markdown, StringComparison.Ordinal);
        Assert.Contains("- Shop.Session at 0x40, in a slot that no field of its type declares.\n", markdown, StringComparison.Ordinal);
        Assert.Contains("- Shop.Tag at 0x50, through a dependent handle whose key it is, as a ConditionalWeakTable entry.\n", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_type_filter_is_named_and_a_type_no_referrer_has_says_so()
    {
        ReferrerTypeCount[] byType = [new("Shop.Session", 1)];
        Referrer session = Item("0x10", "Shop.Session", ReferenceKind.Field, "Name", index: null, slots: 1);

        string filtered = Write(Report(Name, live: true, [], new ReferrerList(1, byType, "Shop.Session", 1, 0, Truncated: false, [session])));
        string missing = Write(Report(Name, live: true, [], new ReferrerList(1, byType, "Shop.Order", 0, 0, Truncated: false, [])));

        Assert.Contains("None: only other objects reference it.", filtered, StringComparison.Ordinal);
        Assert.Contains("1 object of 1 type.", filtered, StringComparison.Ordinal);
        Assert.DoesNotContain("| Objects | Type |", filtered, StringComparison.Ordinal);
        Assert.Contains("Each referrer of type Shop.Session, and how it references the object:", filtered, StringComparison.Ordinal);
        Assert.Contains("No referrer is of type Shop.Order.", missing, StringComparison.Ordinal);
    }

    [Fact]
    public void An_object_no_root_reaches_in_a_damaged_dump_is_not_called_garbage()
    {
        string markdown = Write(Report(Name, live: null, roots: null, referrers: null) with { Status = AnalysisStatus.Partial, ReasonCode = OutcomeReason.DumpDamaged });

        Assert.Contains(
            "- Live: not known. No root reaches it in what is left of the dump, and what kept it alive can be in the lost part. Only references between live objects are indexed, so its referrers are not listed.",
            markdown,
            StringComparison.Ordinal);
        Assert.DoesNotContain("garbage", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_garbage_object_lists_no_referrers_and_says_why()
    {
        string garbage = Write(Report(Name, live: false, roots: null, referrers: null) with { UnscannedThreadStacks = 2 });

        Assert.Contains("- Live: no. No root reaches it: it is garbage. Only references between live objects are indexed, so its referrers are not listed.", garbage, StringComparison.Ordinal);
        Assert.Contains("- Unscanned threads: 2.", garbage, StringComparison.Ordinal);
        Assert.DoesNotContain("## ", garbage, StringComparison.Ordinal);
    }

    [Fact]
    public void A_dump_without_the_heap_says_why_and_lists_nothing()
    {
        string markdown = Write(Report(target: null, live: null, roots: null, referrers: null) with { Status = AnalysisStatus.Failed, ReasonCode = OutcomeReason.HeapNotInDump });

        Assert.StartsWith("# Referrers of an object in app.dmp", markdown, StringComparison.Ordinal);
        Assert.Contains("- Status: failed, heap not in dump", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("- Live:", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("## ", markdown, StringComparison.Ordinal);
    }

    private static Referrer Item(string address, string type, ReferenceKind kind, string? field, int? index, int slots) => new()
    {
        Address = address,
        Type = type,
        Size = 32,
        Generation = ObjectGeneration.Gen0,
        Kind = kind,
        Field = field,
        Index = index,
        Slots = slots,
    };

    private static ReferrerReport Report(HeapObject? target, bool? live, IReadOnlyList<PathRoot>? roots, ReferrerList? referrers) => new()
    {
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Tool = ToolInfo.Current,
        Dump = new DumpSummary("/dumps/app.dmp", DumpOS.Linux, "X64", []),
        Status = AnalysisStatus.Complete,
        ReasonCode = null,
        Target = target,
        Live = live,
        UnscannedThreadStacks = target is null ? null : 0,
        Roots = roots,
        Referrers = referrers,
    };

    private static string Write(ReferrerReport report)
    {
        using var writer = new StringWriter();
        MarkdownReferrerWriter.Write(report, writer);
        return writer.ToString();
    }
}
