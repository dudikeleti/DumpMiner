// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;
using HeapObject = DumpMiner.Analysis.HeapObject;

namespace DumpMiner.Tests.Reporting;

public sealed class MarkdownRootPathWriterTests
{
    private static readonly HeapObject Entry = new("0x40", "Shop.CacheEntry", 48, ObjectGeneration.Gen2);

    [Fact]
    public void A_cut_chain_numbers_its_steps_by_their_place_in_the_whole_chain()
    {
        RootPath path = new()
        {
            Root = new PathRoot { Kind = RootKind.StaticField, Name = "Shop.Cache.Entries" },
            Length = 4,
            Steps = [Step("0x10", "Shop.Cache", null), Step("0x30", "Shop.Node", "_next"), Step("0x40", "Shop.CacheEntry", "_value")],
            OmittedAfter = 1,
            Signature = "05a8be1074ad9528",
            Thread = null,
            StackSlots = null,
            StackSlotsNote = null,
            UnreportedFrames = null,
        };

        string markdown = Write(Report(Entry, live: true, new RootPaths(3, Skip: 0, Truncated: true, [path])));

        Assert.Contains("- Live: yes, 3 roots reach it; the 1 nearest are shown.", markdown, StringComparison.Ordinal);
        Assert.Contains("## 1. static field Shop.Cache.Entries, 4 steps\n\n1. Shop.Cache at 0x10\n- (1 step left out)\n3. Shop.Node at 0x30, referenced by field \\_next\n4. Shop.CacheEntry at 0x40, referenced by field \\_value\n", markdown.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("Signature `05a8be1074ad9528`.", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_later_page_numbers_its_roots_on_from_those_before_it()
    {
        RootPath path = new()
        {
            Root = new PathRoot { Kind = RootKind.StaticField, Name = "Shop.Cache.Entries" },
            Length = 1,
            Steps = [Step("0x40", "Shop.CacheEntry", null)],
            OmittedAfter = null,
            Signature = "05a8be1074ad9528",
            Thread = null,
            StackSlots = null,
            StackSlotsNote = null,
            UnreportedFrames = null,
        };

        string markdown = Write(Report(Entry, live: true, new RootPaths(12, Skip: 10, Truncated: true, [path])));
        string past = Write(Report(Entry, live: true, new RootPaths(12, Skip: 12, Truncated: false, [])));

        Assert.Contains("- Live: yes, 12 roots reach it; roots 11 to 11, nearest first, are shown.", markdown, StringComparison.Ordinal);
        Assert.Contains("## 11. static field Shop.Cache.Entries, 1 step", markdown, StringComparison.Ordinal);
        Assert.Contains("- Live: yes, 12 roots reach it; none is shown after the 12 nearest.", past, StringComparison.Ordinal);
    }

    [Fact]
    public void An_object_no_root_reaches_in_a_damaged_dump_is_not_called_garbage()
    {
        string markdown = Write(Report(Entry, live: null, new RootPaths(0, Skip: 0, Truncated: false, [])) with { Status = AnalysisStatus.Partial, ReasonCode = OutcomeReason.DumpDamaged });

        Assert.Contains("- Status: partial, dump damaged", markdown, StringComparison.Ordinal);
        Assert.Contains("- Live: not known. No root reaches it in what is left of the dump, and what kept it alive can be in the lost part.", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("garbage", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void An_object_no_root_reaches_is_garbage_unless_it_is_frozen()
    {
        string garbage = Write(Report(Entry, live: false, new RootPaths(0, Skip: 0, Truncated: false, [])) with { UnscannedThreadStacks = 2 });
        string frozen = Write(Report(Entry with { Generation = ObjectGeneration.Frozen }, live: false, new RootPaths(0, Skip: 0, Truncated: false, [])));

        Assert.Contains("- Live: no. No root reaches it: it is garbage, which a collection of its generation frees, after running its finalizer if it has one.", garbage, StringComparison.Ordinal);
        Assert.Contains("- Unscanned threads: 2.", garbage, StringComparison.Ordinal);
        Assert.Contains("- Live: no root reaches it, but it is in a frozen segment, which the garbage collector never frees.", frozen, StringComparison.Ordinal);
        Assert.DoesNotContain("## ", garbage, StringComparison.Ordinal);
    }

    [Fact]
    public void A_stack_root_lists_each_slot_of_its_frames_and_says_the_stack_counts_once()
    {
        RootPath path = new()
        {
            Root = new PathRoot { Kind = RootKind.Stack, Name = "stack of thread 4" },
            Length = 1,
            Steps = [Step("0x40", "Shop.CacheEntry", null)],
            OmittedAfter = null,
            Signature = "9c696bb08c07918e",
            Thread = new ThreadRef { ManagedThreadId = 4, OSThreadId = 0x6d5 },
            StackSlots =
            [
                Slot(4, "Shop.Ledger.Transfer(Shop.Account, Shop.Account)", new StackRoot("0x7f80", "rbp-0x30", new ObjectRef { Address = "0x40", Type = "Shop.CacheEntry" }, Interior: false, Pinned: false, InteriorAddress: null), 1),
                Slot(5, "Shop.Worker.Run()", new StackRoot(null, "rbx", new ObjectRef { Address = "0x50", Type = "Shop.Worker" }, Interior: false, Pinned: false, InteriorAddress: null), 2),
            ],
            StackSlotsNote = null,
            UnreportedFrames = null,
        };
        RootPath unread = path with { Root = path.Root with { Name = "stack of thread 5" }, StackSlots = null, StackSlotsNote = StackRootsNote.ExceptionDispatch };

        string markdown = Write(Report(Entry, live: true, new RootPaths(2, Skip: 0, Truncated: false, [path, unread])));

        Assert.Contains("- A thread's stack counts as one root: the 2 stack slots and registers of the frames listed hold it or an object that leads to it, each of which SOS's gcroot counts as a root.", markdown, StringComparison.Ordinal);
        Assert.Contains("- Frame 4, Shop.Ledger.Transfer(Shop.Account, Shop.Account), sp 0x7f00: 0x40 (Shop.CacheEntry) in slot 0x7f80 (rbp-0x30), the object itself", markdown, StringComparison.Ordinal);
        Assert.Contains("- Frame 5, Shop.Worker.Run(), sp 0x7f00: 0x50 (Shop.Worker) in register rbx, 2 objects on the chain", markdown, StringComparison.Ordinal);
        Assert.Contains("Which frames hold it was not read: the thread is throwing an exception", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_stack_root_whose_frames_report_none_of_it_names_the_frames_the_runtime_reports_nothing_of()
    {
        RootPath path = new()
        {
            Root = new PathRoot { Kind = RootKind.Stack, Name = "stack of thread 4" },
            Length = 1,
            Steps = [Step("0x40", "Shop.CacheEntry", null)],
            OmittedAfter = null,
            Signature = "9c696bb08c07918e",
            Thread = new ThreadRef { ManagedThreadId = 4, OSThreadId = 0x6d5 },
            StackSlots = [],
            StackSlotsNote = null,
            UnreportedFrames = [],
        };
        RootPath unreported = path with { UnreportedFrames = [3, 6] };
        RootPath held = unreported with
        {
            StackSlots = [Slot(4, "Shop.Worker.Run()", new StackRoot(null, "rbx", new ObjectRef { Address = "0x40", Type = "Shop.CacheEntry" }, Interior: false, Pinned: false, InteriorAddress: null), 1)],
        };

        string stale = Write(Report(Entry, live: true, new RootPaths(1, Skip: 0, Truncated: false, [path])));
        string missing = Write(Report(Entry, live: true, new RootPaths(1, Skip: 0, Truncated: false, [unreported])));
        string more = Write(Report(Entry, live: true, new RootPaths(1, Skip: 0, Truncated: false, [held])));

        Assert.Contains("No frame reports a reference that reaches it: the stack holds its address in a word that no frame uses any more, and a garbage collection can free it.", stale, StringComparison.Ordinal);
        Assert.Contains("No frame reports a reference that reaches it, but the runtime reports nothing of frames 3, 6, as neither the dump nor the module's file holds the GC information of their code: one of them may hold it, or the stack holds its address in a word that no frame uses any more.", missing, StringComparison.Ordinal);
        Assert.DoesNotContain("can free it", missing, StringComparison.Ordinal);
        Assert.Contains("Other frames may hold it too: the runtime reports nothing of frames 3, 6, as neither", more, StringComparison.Ordinal);
    }

    private static StackRootSlot Slot(int frame, string signature, StackRoot root, int length, FrameRootsNote? note = null) => new()
    {
        FrameIndex = frame,
        Frame = signature[..signature.IndexOf('(', StringComparison.Ordinal)],
        Method = new MethodRef { Name = signature[..signature.IndexOf('(', StringComparison.Ordinal)], Signature = signature, MethodDesc = "0x7f2baa738bd0" },
        StackPointer = "0x7f00",
        InstructionPointer = "0x7f2baa0b4492",
        Root = root,
        RootsNote = note,
        Length = length,
    };

    [Fact]
    public void A_dump_without_the_heap_says_why_and_lists_nothing()
    {
        string markdown = Write(Report(target: null, live: null, roots: null) with { Status = AnalysisStatus.Failed, ReasonCode = OutcomeReason.HeapNotInDump });

        Assert.StartsWith("# Roots of an object in app.dmp", markdown, StringComparison.Ordinal);
        Assert.Contains("- Status: failed, heap not in dump", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("- Live:", markdown, StringComparison.Ordinal);
    }

    private static PathStep Step(string address, string type, string? field) => new() { Address = address, Type = type, Field = field };

    private static RootPathReport Report(HeapObject? target, bool? live, RootPaths? roots) => new()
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
    };

    private static string Write(RootPathReport report)
    {
        using var writer = new StringWriter();
        MarkdownRootPathWriter.Write(report, writer);
        return writer.ToString();
    }
}
