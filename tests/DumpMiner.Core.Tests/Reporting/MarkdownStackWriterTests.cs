// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Reporting;

namespace DumpMiner.Tests.Reporting;

public sealed class MarkdownStackWriterTests
{
    [Fact]
    public void Frames_are_a_table_of_where_each_stands_in_its_il_and_source()
    {
        string markdown = Write(Golden());

        Assert.Contains("# Stack of thread 7 (OS 0x5f6)", markdown, StringComparison.Ordinal);
        Assert.Contains("- Thread: running, native thread object 0x55c41f503050, stack bounds not recorded in the dump", markdown, StringComparison.Ordinal);
        Assert.Contains("- Current exception: 0x7f3a29c0d210 (System.InvalidOperationException)", markdown, StringComparison.Ordinal);
        Assert.Contains("16 frames, innermost first, 0 to 4 shown.", markdown, StringComparison.Ordinal);
        Assert.Contains("| 1 | [InlinedCallFrame] | 0x7f3a24ffd838 |  |  |  |", markdown, StringComparison.Ordinal);
        Assert.Contains("| 2 | Shop.Banking.Account.Transfer(Shop.Banking.Account, Int32) (Shop.dll) | 0x7f3a24ffdbd0 | 0x7f3a3a2071c8 | IL_002a | /src/Shop/Banking/Account.cs:28 |", markdown, StringComparison.Ordinal);
        Assert.Contains("| 3 | System.Threading.Thread.StartCallback() (System.Private.CoreLib.dll) | 0x7f3a24ffdd70 | 0x7f3a39a1c3e0 | no IL map | IL offset unknown |", markdown, StringComparison.Ordinal);
        Assert.Contains("- Name: Checkout-1", markdown, StringComparison.Ordinal);
        Assert.Contains("- State: 0x2021220 (legal to join, background, clr owns, fully initialized, interruptible)", markdown, StringComparison.Ordinal);
        Assert.Contains("- GC mode: cooperative; lock count -1; apartment none; background", markdown, StringComparison.Ordinal);
        Assert.Contains("- Debugger index: 9", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Native_frames_are_named_by_module_and_export_without_repeating_the_module()
    {
        string markdown = Write(Golden());

        Assert.Contains("| 0 | libc.so.6!pthread\\_cond\\_wait+0x20d | 0x7f3a24ffd740 |  |  |  |", markdown, StringComparison.Ordinal);
        Assert.Contains("| 4 | libcoreclr.so+0x3b1e69 | 0x7f3a24ffde10 |  |  |  |", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("Native frames are not listed", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("could not be followed", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_native_frame_says_when_its_name_is_the_nearest_export_and_where_the_thread_was_interrupted()
    {
        StackReport report = Golden();
        ThreadFrame native = report.Frames!.Items[0] with
        {
            Name = "ntdll.dll!RtlUserThreadStart+0x21",
            SymbolIsExact = false,
        };
        ThreadFrame interrupted = report.Frames.Items[4] with { FoundBy = NativeFrameSource.InterruptedContext };

        string markdown = Write(report with { Frames = report.Frames with { Items = [native, interrupted] } });

        Assert.Contains("| 0 | ntdll.dll!RtlUserThreadStart+0x21 (nearest exported name) |", markdown, StringComparison.Ordinal);
        Assert.Contains("| 4 | libcoreclr.so+0x3b1e69, where the thread was interrupted |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_stack_that_ends_for_want_of_memory_says_that_the_thread_did_not_start_there()
    {
        StackReport report = Golden();
        ThreadFrame last = report.Frames!.Items[4] with { UnwindNote = UnwindNote.CallerMemoryMissing };

        string markdown = Write(report with { Frames = report.Frames with { Items = [last] } });

        Assert.Contains("Frame 4 is not where the thread started: the frames past it are not shown, because the dump lacks", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("Where native frames could not be followed further", markdown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(UnwindNote.ImageNotFound, "its module is not in the dump, and no file of the same build was found")]
    [InlineData(UnwindNote.NotInModule, "its code is in no module")]
    [InlineData(UnwindNote.NoCallerRegisters, "native code called it; the runtime kept no record of the caller's registers, and DumpMiner reads unwind information only for precompiled methods.")]
    public void Where_unwinding_stopped_is_said_with_why(UnwindNote note, string text)
    {
        StackReport report = Golden();
        ThreadFrame stopped = report.Frames!.Items[4] with { UnwindNote = note };

        string markdown = Write(report with { Frames = report.Frames with { Items = [stopped] } }).ReplaceLineEndings("\n");

        Assert.Contains($"Where native frames could not be followed further, so none is shown past it:\n\n- Frame 4: {text}", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_thread_unknown_to_dotnet_lists_its_native_frames()
    {
        StackReport report = Golden();
        ThreadFrame[] native = [.. report.Frames!.Items.Where(f => f.Kind == FrameKind.Native).Select((f, i) => f with { Index = i })];

        string markdown = Write(report with
        {
            Thread = null,
            ThreadNote = StackThreadNote.NoRuntimeThread,
            ThreadDetails = report.ThreadDetails! with { ManagedThreadId = null, Address = null },
            Frames = new StackFrames(native.Length, TotalIsLowerBound: false, 0, false, native),
        });

        Assert.Contains("# Stack of OS thread 0x5f6", markdown, StringComparison.Ordinal);
        Assert.Contains("its frames are all native.", markdown, StringComparison.Ordinal);
        Assert.Contains("2 frames, innermost first.", markdown, StringComparison.Ordinal);
        Assert.Contains("| 1 | libcoreclr.so+0x3b1e69 |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_platform_without_native_frames_says_so()
    {
        StackReport report = Golden();

        string markdown = Write(report with { Dump = report.Dump with { Architecture = "Arm64" }, NativeFramesNote = NativeFramesNote.UnsupportedPlatform });

        Assert.Contains("Native frames are not listed: DumpMiner unwinds native code on x64 Windows and Linux dumps, not on Linux Arm64.", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Each_frame_lists_the_objects_it_keeps_alive_and_where_it_holds_them()
    {
        StackReport report = Golden();
        ThreadFrame frame = report.Frames!.Items[2];
        StackRoot[] roots = [.. frame.Roots!, new StackRoot("0x7f3a24ffdc08", null, null, Interior: true, Pinned: true, InteriorAddress: null)];

        string markdown = Write(report with { Frames = report.Frames with { Items = [frame with { Roots = roots }] } }).ReplaceLineEndings("\n");

        Assert.Contains(
            "- Frame 2, Shop.Banking.Account.Transfer:\n"
            + "  - 0x7f3a29c0b088 (Shop.Banking.Account) in slot 0x7f3a24ffdc00 (rbp-0x30)\n"
            + "  - 0x7f3a29c0c100 (Shop.Banking.Account) in register rbx\n"
            + "  - not a valid object in slot 0x7f3a24ffdc08, inside the object, pinned\n",
            markdown,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Each_frame_lists_its_arguments_and_locals_with_their_values_or_why_not()
    {
        string markdown = Write(Golden()).ReplaceLineEndings("\n");

        Assert.Contains(
            "- Frame 2, Shop.Banking.Account.Transfer:\n"
            + "  - Argument this (Shop.Banking.Account) = 0x7f3a29c0b088 (Shop.Banking.Account), at 0x7f3a24ffdc08\n"
            + "  - Argument to (Shop.Banking.Account) = 0x7f3a29c0b0e0 (Shop.Banking.Account), at 0x7f3a24ffdc00\n"
            + "  - Argument amount (System.Int32) = 25, in a register\n"
            + "  - Local 0 (Shop.Banking.Account) = 0x7f3a29c0b088 (Shop.Banking.Account), at 0x7f3a24ffdbf8\n"
            + "  - Local 1 (System.Boolean) = true, at 0x7f3a24ffdbf0\n"
            + "  - Local state (Shop.Banking.TransferState) = 1 (Debited), at 0x7f3a24ffdbec\n"
            + "  - Local startedAt (System.DateTime) = struct { \\_dateData = 5249301628419072000 }, at 0x7f3a24ffdbe0\n"
            + "  - Local fee (System.Decimal): no location recorded here by the JIT compiler\n"
            + "\n"
            + "- Frame 3, System.Threading.Thread.StartCallback:\n"
            + "  - Locals not read: the dump lacks the method's IL header, which lists them.\n",
            markdown,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Variables_that_were_not_read_for_the_whole_stack_say_why_once()
    {
        StackReport report = Golden();

        string markdown = Write(report with { VariablesNote = "DumpMiner reads arguments and local variables from dumps of x64 processes only." });

        Assert.Contains("The frames' arguments and local variables were not read: DumpMiner reads arguments and local variables from dumps of x64 processes only.", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("- Argument", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Roots_that_were_not_read_are_said_to_be_not_read_rather_than_none()
    {
        StackReport report = Golden();

        string markdown = Write(report with
        {
            Frames = report.Frames! with { Items = [.. report.Frames.Items.Select(f => f with { Roots = null })] },
            RootsNote = StackRootsNote.ExceptionDispatch,
        });

        Assert.Contains("The objects the frames keep alive were not read: the thread is throwing an exception,", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("Objects the frames keep alive:", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_thread_the_dump_holds_no_registers_for_says_why_it_has_no_frames()
    {
        StackReport report = Golden();

        string markdown = Write(report with { Frames = new StackFrames(0, TotalIsLowerBound: false, 0, false, []), RootsNote = StackRootsNote.NoThreadContext });

        Assert.Contains("0 frames, innermost first.", markdown, StringComparison.Ordinal);
        Assert.Contains("The stack was not walked: the dump holds no registers for this thread.", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_stack_whose_walk_stopped_says_the_thread_has_more_frames()
    {
        StackReport report = Golden();

        string markdown = Write(report with { Frames = report.Frames! with { TotalIsLowerBound = true } });

        Assert.Contains($"{report.Frames.Total} frames read, innermost first, 0 to 4 shown.", markdown, StringComparison.Ordinal);
        Assert.Contains("The runtime's walk stopped at 4,096 frames, as in runaway recursion or a corrupt stack: the thread has more, and its outermost frames are not listed.", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("frames read", Write(report), StringComparison.Ordinal);
    }

    [Fact]
    public void A_thread_whose_walk_found_no_frame_says_why_it_has_none()
    {
        StackReport report = Golden();

        string markdown = Write(report with { Frames = new StackFrames(0, TotalIsLowerBound: false, 0, false, []), RootsNote = StackRootsNote.NoFrames });

        Assert.Contains("0 frames, innermost first.", markdown, StringComparison.Ordinal);
        Assert.Contains("The runtime's stack walk found no .NET frame: the thread runs no managed code, or it stopped in native code that the walk cannot get past", markdown, StringComparison.Ordinal);
        Assert.Contains("For a stack overflow, `analyze` reads the methods that recursed from return addresses on the stack (DM0013).", markdown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(SourceNote.NoPdb, IlOffsetNote.Prolog, "| prolog | no PDB |")]
    [InlineData(SourceNote.PdbNotFound, IlOffsetNote.Epilog, "| epilog | PDB not found |")]
    [InlineData(SourceNote.NoIlOffset, IlOffsetNote.MapNotRead, "| IL map not read | IL offset unknown |")]
    [InlineData(SourceNote.NoIlOffset, IlOffsetNote.OtherCode, "| other code version | IL offset unknown |")]
    [InlineData(SourceNote.NoIlOffset, IlOffsetNote.AsyncWrapper, "| runtime's async wrapper | IL offset unknown |")]
    [InlineData(SourceNote.WindowsPdb, null, "|  | Windows PDB, not read |")]
    [InlineData(SourceNote.NoSequencePoint, null, "|  | no source line |")]
    public void A_frame_without_a_line_says_why(SourceNote note, IlOffsetNote? ilNote, string cells)
    {
        StackReport report = Golden();
        ThreadFrame frame = report.Frames!.Items[2] with { IlOffset = null, IlOffsetNote = ilNote, Source = null, SourceNote = note };

        string markdown = Write(report with { Frames = report.Frames with { Items = [frame] } });

        Assert.Contains(cells, markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_stack_that_was_not_read_says_why()
    {
        string markdown = Write(Golden() with { Status = AnalysisStatus.Failed, ReasonCode = OutcomeReason.NoRuntime, Thread = null, Frames = null, ThreadDetails = null });

        Assert.Contains("# Stack in shop.dmp", markdown, StringComparison.Ordinal);
        Assert.Contains("- Status: failed, no runtime", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("frames", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void An_os_thread_the_runtime_does_not_know_gives_its_row_and_says_why_it_has_no_frames()
    {
        StackReport golden = Golden();
        ThreadDetails native = golden.ThreadDetails! with
        {
            ManagedThreadId = null,
            OSThreadId = 0x6cf,
            DebuggerIndex = 1,
            Address = null,
            Name = null,
            State = null,
            StateFlags = null,
            GcMode = null,
            LockCount = null,
            Apartment = null,
            IsBackground = null,
            CurrentException = null,
            AllocationContext = null,
            Domain = null,
            StackSignature = null,
        };

        string markdown = Write(golden with { Thread = null, Frames = new StackFrames(0, TotalIsLowerBound: false, 0, Truncated: false, []), ThreadDetails = native, ThreadNote = StackThreadNote.NoRuntimeThread });

        Assert.Contains("# Stack of OS thread 0x6cf", markdown, StringComparison.Ordinal);
        Assert.Contains("- Debugger index: 1", markdown, StringComparison.Ordinal);
        Assert.Contains("The runtime has no record of this thread, so it never ran .NET code", markdown, StringComparison.Ordinal);
        // Its frames are native ones, none here.
        Assert.Contains("0 frames, innermost first.", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_frame_the_runtime_may_report_wrongly_says_why_and_those_it_reports_nothing_of_share_one_paragraph()
    {
        StackReport report = Golden();
        ThreadFrame[] items = [.. report.Frames!.Items];
        items[2] = items[2] with { RootsNote = FrameRootsNote.StoppedOutsideSafePoint };
        items[3] = items[3] with { Roots = [], RootsNote = FrameRootsNote.GCInformationMissing };
        ThreadFrame[] frames = [.. items, items[3] with { Index = 5 }];

        string markdown = Write(report with { Frames = report.Frames with { Items = frames } });
        string one = Write(report with { Frames = report.Frames with { Items = items } });

        Assert.Contains("The objects listed for frame 2 may not be those it keeps alive: the thread stopped in it at an instruction where the runtime never stops a thread for a garbage collection", markdown, StringComparison.Ordinal);
        Assert.Contains("Frames 3, 5 keep no object alive by the runtime's report, which may be wrong: neither the dump nor the module's file holds the GC information of the code, which the runtime reads to find what a frame holds, so it reports nothing;", markdown, StringComparison.Ordinal);
        Assert.Contains("Frame 3 keeps no object alive by the runtime's report, which may be wrong: neither the dump", one, StringComparison.Ordinal);
    }

    // The golden sample: an ended frame, a frame with a line and two roots, and a frame the runtime maps no IL to.
    private static StackReport Golden() =>
        JsonSerializer.Deserialize(RepositoryFiles.ReadText($"tests/golden/{AnalysisReport.CurrentSchemaVersion}/stack-report.json"), AnalysisJsonContext.Default.StackReport)!;

    private static string Write(StackReport report)
    {
        using var writer = new StringWriter();
        MarkdownStackWriter.Write(report, writer);
        return writer.ToString();
    }
}
