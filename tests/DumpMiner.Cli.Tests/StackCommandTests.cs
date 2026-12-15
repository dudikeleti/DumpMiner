// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>Runs <c>stack</c> on real dumps from the generated corpus; skipped when there is none.</summary>
public sealed class StackCommandTests
{
    [Fact]
    public void A_deadlocked_thread_s_stack_shows_where_it_waits_in_the_program_s_source()
    {
        string dump = CorpusDump("deadlock.net11.0");
        int thread = DeadlockedThread(dump);

        StackReport report = Stack(dump, "--thread", thread.ToString(CultureInfo.InvariantCulture));
        var (exitCode, markdown, _) = Run("stack", dump, "--thread", thread.ToString(CultureInfo.InvariantCulture), "--offline");

        Assert.Equal((AnalysisStatus.Complete, null, null), (report.Status, report.ReasonCode, report.RootsNote));
        Assert.Equal(thread, report.Thread!.ManagedThreadId);
        Assert.Equal((0, false), (report.Frames!.Skip, report.Frames.Truncated));
        Assert.Equal(report.Frames.Total, report.Frames.Items.Count);
        // The program's own frames name a line of its sources; the monitor it waits on is a root of a frame.
        ThreadFrame[] program = [.. report.Frames.Items.Where(f => f.Module == "DumpMiner.Corpus.dll")];
        Assert.NotEmpty(program);
        Assert.All(program, f => Assert.EndsWith(".cs", f.Source!.File, StringComparison.Ordinal));
        ThreadFrame own = program[0];
        Assert.Contains(report.Frames.Items, f => f.Roots is { Count: > 0 });

        Assert.Equal(CliApp.Success, exitCode);
        Assert.StartsWith($"# Stack of thread {thread} (OS 0x{report.Thread.OSThreadId:x})", markdown, StringComparison.Ordinal);
        Assert.Contains("| # | Frame | Stack pointer | MethodDesc | IL offset | Source |", markdown, StringComparison.Ordinal);
        Assert.Contains($"| {own.Index} | {own.Method!.Signature} ({own.Module}) | {own.StackPointer} | {own.Method.MethodDesc} |", markdown.Replace("\\", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        // The text escapes the path's punctuation, such as the underscores of a deterministic build's "/_/".
        Assert.Contains($"{Path.GetFileName(own.Source!.File)}:{own.Source.Line} |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Frames_come_a_page_at_a_time()
    {
        string dump = CorpusDump("deadlock.net11.0");
        string thread = DeadlockedThread(dump).ToString(CultureInfo.InvariantCulture);

        StackFrames all = Stack(dump, "--thread", thread, "--top", "0").Frames!;
        StackFrames page = Stack(dump, "--thread", thread, "--skip", "1", "--top", "2").Frames!;

        Assert.Equal((all.Total, 1, true), (page.Total, page.Skip, page.Truncated));
        Assert.Equal(all.Items.Skip(1).Take(2).Select(f => (f.Index, f.StackPointer, f.Name)), page.Items.Select(f => (f.Index, f.StackPointer, f.Name)));
    }

    [Fact]
    public void A_thread_s_header_is_its_row_of_the_thread_table_and_its_os_thread_id_gives_the_same_stack()
    {
        string dump = CorpusDump("deadlock.net11.0");
        int thread = DeadlockedThread(dump);
        ThreadDetails row = ThreadList(dump).Single(t => t.ManagedThreadId == thread && t.IsAlive);

        StackReport byId = Stack(dump, "--thread", thread.ToString(CultureInfo.InvariantCulture));
        StackReport byOSThread = Stack(dump, "--os-thread", $"0x{row.OSThreadId:x}");
        StackReport byDecimal = Stack(dump, "--os-thread", row.OSThreadId.ToString(CultureInfo.InvariantCulture));

        Assert.Equal(Serialize(row), Serialize(byId.ThreadDetails!));
        Assert.Null(byId.ThreadNote);
        Assert.Equal(Serialize(byId), Serialize(byOSThread));
        Assert.Equal(Serialize(byId), Serialize(byDecimal));
    }

    [Fact]
    public void An_os_thread_the_runtime_does_not_know_gives_its_row_and_its_native_frames()
    {
        string dump = CorpusDump("deadlock.net11.0");
        ThreadDetails row = ThreadList(dump).First(t => t.ManagedThreadId is null);

        StackReport report = Stack(dump, "--os-thread", $"0x{row.OSThreadId:x}");
        var (exitCode, markdown, _) = Run("stack", dump, "--os-thread", $"0x{row.OSThreadId:x}", "--offline");

        Assert.Equal((AnalysisStatus.Complete, null, null, StackThreadNote.NoRuntimeThread), (report.Status, report.Thread, report.RootsNote, report.ThreadNote));
        Assert.All(report.Frames!.Items, f => Assert.Equal(FrameKind.Native, f.Kind));
        Assert.Equal(report.NativeFramesNote is null, report.Frames.Total > 0);
        Assert.Equal(Serialize(row), Serialize(report.ThreadDetails!));
        Assert.Equal(CliApp.Success, exitCode);
        Assert.StartsWith($"# Stack of OS thread 0x{row.OSThreadId:x}", markdown, StringComparison.Ordinal);
        Assert.Contains("The runtime has no record of this thread", markdown, StringComparison.Ordinal);
        Assert.Contains("its frames are all native", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_stack_needs_one_thread_and_an_os_thread_the_dump_does_not_have_is_an_unknown_thread()
    {
        string dump = CorpusDump("deadlock.net11.0");

        var (bothExit, both, _) = Run("stack", dump, "--thread", "1", "--os-thread", "0x1", "--offline", "--json");
        var (neitherExit, neither, _) = Run("stack", dump, "--offline", "--json");
        var (badExit, bad, _) = Run("stack", dump, "--os-thread", "0xnope", "--offline", "--json");
        var (unknownExit, unknown, _) = Run("stack", dump, "--os-thread", "0x1", "--offline", "--json");

        Assert.Equal((CliApp.UsageError, ErrorCode.InvalidArguments), (bothExit, Error(both).Code));
        Assert.Equal((CliApp.UsageError, ErrorCode.InvalidArguments), (neitherExit, Error(neither).Code));
        Assert.Equal((CliApp.UsageError, ErrorCode.InvalidArguments), (badExit, Error(bad).Code));
        ErrorDetail error = Error(unknown);
        Assert.Equal((CliApp.UsageError, ErrorCode.UnknownThread), (unknownExit, error.Code));
        Assert.Equal("The dump has no thread with OS thread ID 0x1.", error.Message);
        Assert.Contains("--os-thread", error.Hint, StringComparison.Ordinal);
    }

    [Fact]
    public void A_thread_the_dump_does_not_have_is_a_usage_error_that_says_where_ids_come_from()
    {
        var (exitCode, json, _) = Run("stack", CorpusDump("deadlock.net11.0"), "--thread", "999999", "--offline", "--json");
        var (negativeExit, negative, _) = Run("stack", CorpusDump("deadlock.net11.0"), "--thread", "1", "--top", "-1", "--offline", "--json");

        ErrorDetail error = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error;
        Assert.Equal((CliApp.UsageError, ErrorCode.UnknownThread), (exitCode, error.Code));
        Assert.Equal("The dump has no managed thread 999999.", error.Message);
        Assert.Contains("dumpminer threads", error.Hint, StringComparison.Ordinal);
        Assert.Equal((CliApp.UsageError, ErrorCode.InvalidArguments), (negativeExit, JsonSerializer.Deserialize(negative, AnalysisJsonContext.Default.ErrorReport)!.Error.Code));
    }

    // A thread of the deadlock: it waits for a monitor the other holds.
    private static int DeadlockedThread(string dump)
    {
        var (_, json, _) = Run("threads", dump, "--offline", "--json");
        ThreadReport threads = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ThreadReport)!;
        return threads.Groups.First(g => g.Threads.Count == 2 && g.Frames.Any(f => f.Name.Contains("Monitor", StringComparison.Ordinal))).Threads[0].ManagedThreadId;
    }

    private static ThreadDetails[] ThreadList(string dump)
    {
        var (_, json, _) = Run("threads", dump, "--offline", "--json");
        return [.. JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ThreadReport)!.ThreadList];
    }

    private static ErrorDetail Error(string json) => JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error;

    private static string Serialize(ThreadDetails thread) => JsonSerializer.Serialize(thread, AnalysisJsonContext.Default.ThreadDetails);

    private static string Serialize(StackReport report) => JsonSerializer.Serialize(report, AnalysisJsonContext.Default.StackReport);

    private static StackReport Stack(string dump, params string[] options)
    {
        var (exitCode, json, error) = Run(["stack", dump, .. options, "--offline", "--json"]);
        Assert.True(exitCode == CliApp.Success, error);
        return JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.StackReport)!;
    }
}
