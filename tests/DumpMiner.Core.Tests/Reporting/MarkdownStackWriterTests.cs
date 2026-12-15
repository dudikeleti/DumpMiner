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
        Assert.Contains("14 frames, innermost first, 1 to 3 shown.", markdown, StringComparison.Ordinal);
        Assert.Contains("| 1 | [InlinedCallFrame] | 0x7f3a24ffd838 |  |  |  |", markdown, StringComparison.Ordinal);
        Assert.Contains("| 2 | Shop.Banking.Account.Transfer(Shop.Banking.Account, Int32) (Shop.dll) | 0x7f3a24ffdbd0 | 0x7f3a3a2071c8 | IL_002a | /src/Shop/Banking/Account.cs:28 |", markdown, StringComparison.Ordinal);
        Assert.Contains("| 3 | System.Threading.Thread.StartCallback() (System.Private.CoreLib.dll) | 0x7f3a24ffdd70 | 0x7f3a39a1c3e0 | no IL map | IL offset unknown |", markdown, StringComparison.Ordinal);
        Assert.Contains("- Name: Checkout-1", markdown, StringComparison.Ordinal);
        Assert.Contains("- State: 0x2021220 (legal to join, background, clr owns, fully initialized, interruptible)", markdown, StringComparison.Ordinal);
        Assert.Contains("- GC mode: cooperative; lock count -1; apartment none; background", markdown, StringComparison.Ordinal);
        Assert.Contains("- Debugger index: 9", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Each_frame_lists_the_objects_it_keeps_alive_and_where_it_holds_them()
    {
        StackReport report = Golden();
        ThreadFrame frame = report.Frames!.Items[1];
        StackRoot[] roots = [.. frame.Roots!, new StackRoot("0x7f3a24ffdc08", null, null, Interior: true, Pinned: true)];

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
            + "  - Local fee (System.Decimal): not kept here by the code\n"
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

        string markdown = Write(report with { Frames = new StackFrames(0, 0, false, []), RootsNote = StackRootsNote.NoThreadContext });

        Assert.Contains("0 frames, innermost first.", markdown, StringComparison.Ordinal);
        Assert.Contains("The stack was not walked: the dump holds no registers for this thread.", markdown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(SourceNote.NoPdb, IlOffsetNote.Prolog, "| prolog | no PDB |")]
    [InlineData(SourceNote.PdbNotFound, IlOffsetNote.Epilog, "| epilog | PDB not found |")]
    [InlineData(SourceNote.NoIlOffset, IlOffsetNote.MapNotRead, "| IL map not read | IL offset unknown |")]
    [InlineData(SourceNote.NoIlOffset, IlOffsetNote.OtherCode, "| other code version | IL offset unknown |")]
    [InlineData(SourceNote.WindowsPdb, null, "|  | Windows PDB, not read |")]
    [InlineData(SourceNote.NoSequencePoint, null, "|  | no source line |")]
    public void A_frame_without_a_line_says_why(SourceNote note, IlOffsetNote? ilNote, string cells)
    {
        StackReport report = Golden();
        ThreadFrame frame = report.Frames!.Items[1] with { IlOffset = null, IlOffsetNote = ilNote, Source = null, SourceNote = note };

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

        string markdown = Write(golden with { Thread = null, Frames = new StackFrames(0, 0, Truncated: false, []), ThreadDetails = native, ThreadNote = StackThreadNote.NoRuntimeThread });

        Assert.Contains("# Stack of OS thread 0x6cf", markdown, StringComparison.Ordinal);
        Assert.Contains("- Debugger index: 1", markdown, StringComparison.Ordinal);
        Assert.Contains("The runtime has no record of this thread, so it never ran .NET code", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("frames, innermost first", markdown, StringComparison.Ordinal);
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
