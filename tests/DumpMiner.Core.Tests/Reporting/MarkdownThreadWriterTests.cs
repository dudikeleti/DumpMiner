// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Tests.Reporting;

public sealed class MarkdownThreadWriterTests
{
    [Fact]
    public void Each_group_shows_its_escaped_title_threads_signature_and_stack()
    {
        ThreadGroupEvidence group = new()
        {
            Title = "Thread 2 in Interop+Kernel32.<SleepEx>g____PInvoke|292_0",
            StackSignature = "d84d8098c0d93db4",
            Threads = [new ThreadRef { ManagedThreadId = 2, OSThreadId = 0x1dd0 }],
            Frames = [new Frame { Kind = FrameKind.Managed, Name = "Interop+Kernel32.<SleepEx>g____PInvoke|292_0", Module = "System.Private.CoreLib.dll", InstructionPointer = "0x7ff812341234" }],
            FrameCount = 1,
            FrameCountIsLowerBound = false,
        };

        string markdown = Write(Report([group]));

        Assert.Contains(
            """
            - Live managed threads: 1, in 1 group with identical stacks

            ## Thread 2 in Interop+Kernel32.\<SleepEx\>g\_\_\_\_PInvoke\|292\_0

            Threads: 2 (OS 0x1dd0). Stack signature `d84d8098c0d93db4`.
            """,
            markdown,
            StringComparison.Ordinal);
        Assert.Contains("   at Interop+Kernel32.<SleepEx>g____PInvoke|292_0 (System.Private.CoreLib.dll)", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void The_thread_table_comes_before_the_groups_with_the_columns_of_clrthreads()
    {
        ThreadDetails finalizer = new()
        {
            ManagedThreadId = 2,
            OSThreadId = 0x6d3,
            DebuggerIndex = 5,
            Address = "0x55d123cbefc0",
            Name = null,
            Roles = [ThreadRole.Finalizer],
            IsAlive = true,
            State = "0x21220",
            StateFlags = [ThreadStateBit.LegalToJoin, ThreadStateBit.Background, ThreadStateBit.ClrOwns, ThreadStateBit.FullyInitialized],
            GcMode = ThreadGcMode.Preemptive,
            LockCount = -1,
            Apartment = ThreadApartment.None,
            IsBackground = true,
            CurrentException = null,
            StackBase = null,
            StackLimit = null,
            AllocationContext = new ThreadAllocationContext("0x7f1f0dc17128", "0x7f1f0dc19050"),
            Domain = "0x55d123c905b0",
            StackSignature = "6e5970078a60c411",
        };
        ThreadDetails native = new()
        {
            ManagedThreadId = null,
            OSThreadId = 0x6cf,
            DebuggerIndex = 1,
            Address = null,
            Name = null,
            Roles = [],
            IsAlive = true,
            State = null,
            StateFlags = null,
            GcMode = null,
            LockCount = null,
            Apartment = null,
            IsBackground = null,
            CurrentException = null,
            StackBase = null,
            StackLimit = null,
            AllocationContext = null,
            Domain = null,
            StackSignature = null,
        };

        string markdown = Write(Report([]) with { ThreadList = [finalizer, native] });

        Assert.Contains("- Threads the runtime knows: 1, 0 of them ended; operating system threads in the dump: 2, 1 of them unknown to the runtime", markdown, StringComparison.Ordinal);
        Assert.Contains("| 5 | 2 | 0x6d3 | 0x55d123cbefc0 | 0x21220 | preemptive | 0x7f1f0dc17128:0x7f1f0dc19050 | 0x55d123c905b0 | -1 | none |  | finalizer |  |", markdown, StringComparison.Ordinal);
        Assert.Contains("| 1 |  | 0x6cf |  |  |  |  |  |  |  |  | no .NET thread |  |", markdown, StringComparison.Ordinal);

        // The runtime also lists the threads that ended and those that have not started.
        ThreadDetails ended = finalizer with { ManagedThreadId = 3, OSThreadId = 0, DebuggerIndex = null, Roles = [], IsAlive = false, StateFlags = [ThreadStateBit.Dead] };
        ThreadDetails unstarted = ended with { ManagedThreadId = 4, Name = "Spare", StateFlags = [ThreadStateBit.Background, ThreadStateBit.Unstarted, ThreadStateBit.ClrOwns] };
        markdown = Write(Report([]) with { ThreadList = [finalizer, native, ended, unstarted] });

        Assert.Contains("- Threads the runtime knows: 3, 1 of them ended, 1 not started; operating system threads in the dump: 2,", markdown, StringComparison.Ordinal);
        Assert.Contains("| none |  | ended |  |", markdown, StringComparison.Ordinal);
        Assert.Contains("| none | Spare | not started |  |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_dump_without_a_runtime_says_so_and_lists_no_group()
    {
        string markdown = Write(Report([]) with { Status = AnalysisStatus.Failed, ReasonCode = OutcomeReason.NoRuntime });

        Assert.Contains("- Status: failed, no runtime", markdown, StringComparison.Ordinal);
        Assert.Contains("- Live managed threads: 0, in 0 groups with identical stacks", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("## ", markdown, StringComparison.Ordinal);
    }

    private static ThreadReport Report(IReadOnlyList<ThreadGroupEvidence> groups) => new()
    {
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Tool = ToolInfo.Current,
        Dump = new DumpSummary("/dumps/app.dmp", DumpOS.Windows, "X64", []),
        Status = AnalysisStatus.Complete,
        ReasonCode = null,
        Threads = groups.Sum(g => g.Threads.Count),
        Groups = groups,
        ThreadList = [],
    };

    private static string Write(ThreadReport report)
    {
        using var writer = new StringWriter { NewLine = "\n" };
        MarkdownThreadWriter.Write(report, writer);
        return writer.ToString();
    }
}
