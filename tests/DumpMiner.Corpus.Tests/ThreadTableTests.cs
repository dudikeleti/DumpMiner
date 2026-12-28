// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Symbols;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>The roles of the thread table, checked against what each corpus dump tells of its threads on its own.</summary>
public sealed class ThreadTableTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    public static TheoryData<string> UnstartedCases => [.. CorpusCase.IdsOf("dedicated-workers")];

    [Theory]
    [MemberData(nameof(Cases))]
    public void Main_s_thread_is_the_one_in_the_foreground_whose_stack_starts_in_the_program_s_entry_point(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using DumpSession session = DumpSession.Open(
            corpusCase.DumpPath, corpusCase.OpenOptions with { Symbols = new SymbolStoreOptions { Offline = true } }, TestContext.Current.CancellationToken);
        using OpenDump dump = corpusCase.Open();
        ThreadDetails[] main = [.. ThreadReport.Read(session, TestContext.Current.CancellationToken).ThreadList.Where(t => t.Roles.Contains(ThreadRole.Main))];

        // .NET Framework can run Main on a thread of its host, in any domain: no thread is named the main one there.
        if (corpusCase.IsNetFramework)
        {
            Assert.Empty(main);
            return;
        }

        // Read here from the runtime's own stack walk, whole: the program's Main runs or waits, in the foreground, called from native code; from .NET 11 on, the runtime calls it from Environment.CallEntryPoint.
        int[] startedInMain =
        [
            .. dump.Runtime.Threads
                .Where(t => t.IsAlive && (t.State & ClrThreadState.TS_Background) == 0)
                .Where(t => OpenDump.Frames(t) is [.., var outermost] && (outermost is "Program.<Main>$" or "TeaShop.Program.Main" or "System.Environment.CallEntryPoint"))
                .Select(t => t.ManagedThreadId),
        ];
        IDataReader reader = dump.Runtime.DataTarget.DataReader;
        if (corpusCase.Scenario == "damaged-reference" && (reader.TargetPlatform, reader.Architecture) != (OSPlatform.Linux, Architecture.X64) && startedInMain is [])
        {
            // Main crashed in the runtime's own code, which its walk gets past only from the registers that native unwinding
            // finds: without them, only Linux tells the thread.
            Assert.Equal(reader.TargetPlatform == OSPlatform.Linux ? [(uint)reader.ProcessId] : [], main.Select(static t => t.OSThreadId));
            return;
        }

        ThreadDetails thread = Assert.Single(main);
        Assert.Equal([thread.ManagedThreadId!.Value], startedInMain);

        // Linux names the main thread by the process's ID; Windows lists the process's first thread first.
        if (reader.TargetPlatform == OSPlatform.Linux)
        {
            Assert.Equal((uint)reader.ProcessId, thread.OSThreadId);
        }
        else if (reader.TargetPlatform == OSPlatform.Windows)
        {
            Assert.Equal(0, thread.DebuggerIndex);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_dump_s_summary_counts_the_threads_the_thread_report_groups(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using DumpSession session = DumpSession.Open(
            corpusCase.DumpPath, corpusCase.OpenOptions with { Symbols = new SymbolStoreOptions { Offline = true } }, TestContext.Current.CancellationToken);
        ThreadReport report = ThreadReport.Read(session, TestContext.Current.CancellationToken);

        Assert.Equal(report.Threads, Assert.Single(session.Summary.Runtimes).Threads);
        Assert.Equal(report.Threads, report.Groups.Sum(g => g.Threads.Count));
    }

    [Theory]
    [MemberData(nameof(UnstartedCases))]
    public void A_thread_that_has_not_started_is_not_one_that_ended(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using DumpSession session = DumpSession.Open(
            corpusCase.DumpPath, corpusCase.OpenOptions with { Symbols = new SymbolStoreOptions { Offline = true } }, TestContext.Current.CancellationToken);
        int unstarted = corpusCase.Facts["unstartedThread"]!.GetValue<int>();

        ThreadDetails thread = Assert.Single(ThreadReport.Read(session, TestContext.Current.CancellationToken).ThreadList, t => t.ManagedThreadId == unstarted);

        Assert.Equal(("Spare print worker", false, true, 0U), (thread.Name, thread.IsAlive, thread.IsUnstarted, thread.OSThreadId));
    }

    [Theory]
    [InlineData("Program.Main", true)]
    [InlineData("Program.<Main>", true)]
    [InlineData("Program.<Main>$", true)]
    [InlineData("Program.main", true)]
    [InlineData("App.Program+Nested.Main", true)]
    [InlineData("System.Threading.Thread.StartCallback", false)]
    [InlineData("Program.MainLoop", false)]
    [InlineData("Program.<Main>b__0_0", false)]
    [InlineData("Program+<Main>d__0.MoveNext", false)]
    public void An_entry_point_is_told_by_its_method_s_name(string frame, bool entryPoint) =>
        Assert.Equal(entryPoint, ThreadTable.IsEntryPointName(frame));
}
