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
    };

    private static string Write(ThreadReport report)
    {
        using var writer = new StringWriter { NewLine = "\n" };
        MarkdownThreadWriter.Write(report, writer);
        return writer.ToString();
    }
}
