// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>Runs <c>locks</c> on real dumps from the generated corpus; skipped when there is none.</summary>
public sealed class LocksCommandTests
{
    [Theory]
    [InlineData("deadlock.net11.0", 2)]
    [InlineData("deadlock-three-way.net11.0", 3)]
    [InlineData("threading-lock-deadlock.net11.0", 2)]
    public void The_threads_of_a_deadlock_each_hold_the_lock_another_waits_for(string corpusCase, int threads)
    {
        LockReport report = Locks(CorpusDump(corpusCase));

        Assert.Equal((AnalysisReport.CurrentSchemaVersion, AnalysisStatus.Complete, null), (report.SchemaVersion, report.Status, report.ReasonCode));
        Assert.Equal((threads, threads), (report.Waiting, report.Locks.Items.Count));
        Assert.Empty(report.UnknownWaiters);
        Assert.All(report.Locks.Items, l => Assert.Single(l.Waiters));
        int[] owners = [.. report.Locks.Items.Select(l => l.Owner!.ManagedThreadId).Order()];
        int[] waiters = [.. report.Locks.Items.Select(l => l.Waiters[0].ManagedThreadId).Order()];
        Assert.Equal(owners, waiters);
        Assert.All(report.Locks.Items, l => Assert.NotEqual(l.Owner!.ManagedThreadId, l.Waiters[0].ManagedThreadId));
        Assert.Equal(report.Locks.Items.Select(l => l.Waiters[0].ManagedThreadId).Order(), report.Locks.Items.Select(l => l.Waiters[0].ManagedThreadId));
    }

    [Theory]
    [InlineData("deadlock.net11.0")]
    [InlineData("deadlock-three-way.net11.0")]
    [InlineData("threading-lock-deadlock.net11.0")]
    [InlineData("busy-lock.net11.0")]
    [InlineData("finalizer-lock-wait.net11.0")]
    public void The_locks_are_those_the_analysis_cites(string corpusCase)
    {
        string dump = CorpusDump(corpusCase);
        LockReport report = Locks(dump);
        var (exitCode, json, error) = Run("analyze", dump, "--json");
        Assert.True(exitCode is CliApp.Success or CliApp.Incomplete, error);
        AnalysisReport analysis = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.AnalysisReport)!;

        LockEntry[] cited = [.. analysis.Evidence.Values.OfType<LockTableEvidence>().SelectMany(t => t.Locks)];
        Assert.NotEmpty(cited);
        Assert.All(report.Locks.Items, l => Assert.NotNull(l.State));
        Assert.All(cited, entry => Assert.Null(entry.State));
        Dictionary<string, string> locks = report.Locks.Items.ToDictionary(l => l.LockObject.Address, l => Serialize(l with { State = null }));
        Assert.All(cited, entry => Assert.Equal(locks[entry.LockObject.Address], Serialize(entry)));
    }

    [Fact]
    public void The_locks_come_a_page_at_a_time_and_the_waiting_threads_are_counted_on_each()
    {
        string dump = CorpusDump("deadlock-three-way.net11.0");
        LockReport all = Locks(dump);

        LockReport first = Locks(dump, "--top", "2");
        LockReport rest = Locks(dump, "--skip", "2");
        LockReport past = Locks(dump, "--skip", "3", "--top", "2");

        Assert.Equal((3, 0, false), Where(all.Locks));
        Assert.Equal(((3, 0, true), (3, 2, false), (3, 3, false)), (Where(first.Locks), Where(rest.Locks), Where(past.Locks)));
        Assert.Equal(all.Locks.Items.Select(Serialize), [.. first.Locks.Items.Select(Serialize), .. rest.Locks.Items.Select(Serialize)]);
        Assert.Empty(past.Locks.Items);
        Assert.All([first, rest, past], page => Assert.Equal((all.Waiting, all.UnknownWaiters.Count), (page.Waiting, page.UnknownWaiters.Count)));

        var (exitCode, markdown, _) = Run("locks", dump, "--skip", "2");
        Assert.Equal(CliApp.Success, exitCode);
        Assert.Contains($"- Threads waiting for a lock: {all.Waiting}, for 3 locks", markdown, StringComparison.Ordinal);
        Assert.Contains("Locks 3 to 3 of 3.", markdown, StringComparison.Ordinal);
        Assert.Contains($"| {all.Locks.Items[2].LockObject.Type} at {all.Locks.Items[2].LockObject.Address} |", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain($" at {all.Locks.Items[0].LockObject.Address} |", markdown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--top")]
    [InlineData("--skip")]
    public void A_negative_limit_is_a_usage_error(string option)
    {
        var (exitCode, json, _) = Run("locks", "missing.dmp", option, "-1", "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.InvalidArguments, JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    [Fact]
    public void Threads_that_wait_for_no_lock_list_none()
    {
        LockReport report = Locks(CorpusDump("idle.net11.0"));

        Assert.Equal((AnalysisStatus.Complete, 0), (report.Status, report.Waiting));
        Assert.Empty(report.Locks.Items);
        Assert.Empty(report.UnknownWaiters);
    }

    [Fact]
    public void A_dump_without_the_heap_reads_no_locks_and_says_why()
    {
        string dump = CorpusDump("deadlock.net11.0", "dump.mini.dmp");

        var (exitCode, json, _) = Run("locks", dump, "--json");
        var (_, markdown, _) = Run("locks", dump);

        Assert.Equal(CliApp.Incomplete, exitCode);
        LockReport report = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.LockReport)!;
        Assert.Equal((AnalysisStatus.Failed, OutcomeReason.HeapNotInDump, 0), (report.Status, report.ReasonCode, report.Waiting));
        Assert.Empty(report.Locks.Items);
        Assert.Contains("- Status: failed, heap not in dump", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("Threads waiting", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void The_markdown_report_shows_each_lock_with_its_owner_and_waiters()
    {
        string dump = CorpusDump("busy-lock.net11.0");
        LockReport report = Locks(dump);

        var (exitCode, markdown, _) = Run("locks", dump);

        Assert.Equal(CliApp.Success, exitCode);
        Assert.StartsWith("# Locks of dump.dmp", markdown, StringComparison.Ordinal);
        LockEntry busiest = Assert.Single(report.Locks.Items);
        Assert.Contains($"- Threads waiting for a lock: {busiest.Waiters.Count}, for 1 lock", markdown, StringComparison.Ordinal);
        Assert.Contains("| Lock | Kind | Owner | Waiters |", markdown, StringComparison.Ordinal);
        Assert.Contains($"| {busiest.LockObject.Type} at {busiest.LockObject.Address} |", markdown, StringComparison.Ordinal);
    }

    private static LockReport Locks(string dump, params string[] options)
    {
        var (exitCode, json, error) = Run(["locks", dump, "--json", .. options]);
        Assert.True(exitCode == CliApp.Success, error);
        return JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.LockReport)!;
    }

    private static string Serialize(LockEntry entry) => JsonSerializer.Serialize(entry, AnalysisJsonContext.Default.LockEntry);

    private static string CorpusDump(string corpusCase, string file = "dump.dmp")
    {
        string? root = Environment.GetEnvironmentVariable("DUMPMINER_CORPUS");
        Assert.SkipWhen(string.IsNullOrEmpty(root), "Set DUMPMINER_CORPUS to a folder created by 'DumpMiner.Corpus generate'.");
        return Path.Combine(root, corpusCase, file);
    }

    private static (int Total, int Skip, bool Truncated) Where(LockEntryList locks) => (locks.Total, locks.Skip, locks.Truncated);
}
