// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using DumpMiner.Engine;

namespace DumpMiner.Tests.Cli;

/// <summary>
/// The analysis runs in an engine process, so an engine that crashes or hangs on a damaged dump ends the command with
/// a partial report that keeps the rules that finished. Which damaged bytes make the runtime's DAC crash or loop
/// depends on the dump, so the engine's test hooks stand in for them. Uses the generated corpus; skipped when there is
/// none.
/// </summary>
public sealed class EngineFailureTests
{
    [Fact]
    public void Rules_that_finished_before_the_engine_crashed_keep_their_results()
    {
        var (exitCode, report) = EngineHooks.Analyze(EngineHooks.Dump("deadlock.net11.0"), [], (EngineProtocol.CrashOnVariable, "DM0003"));

        Assert.Equal(CliApp.Incomplete, exitCode);
        Assert.Equal(AnalysisStatus.Partial, report.Status);
        RuleRun deadlock = Assert.Single(report.Rules, r => r.RuleId == "DM0003");
        Assert.Equal(RuleOutcome.Found, deadlock.Outcome);
        Assert.All(deadlock.FindingIds, id => Assert.Contains(report.Findings, f => f.Id == id));

        // DM0004 runs after DM0003, so it was running when the engine stopped; the rules after it never started.
        RuleRun[] after = [.. report.Rules.SkipWhile(r => r.RuleId != "DM0004")];
        Assert.Equal((RuleOutcome.Failed, OutcomeReason.EngineCrashed), (after[0].Outcome, after[0].ReasonCode));
        Assert.StartsWith("The analysis engine stopped while the check ran (exit code ", after[0].Message, StringComparison.Ordinal);
        Assert.All(after[1..], r => Assert.Equal((RuleOutcome.Cancelled, OutcomeReason.EngineCrashed), (r.Outcome, r.ReasonCode)));
        Assert.Contains("checks did not finish, because the analysis engine stopped", report.Verdict.Text, StringComparison.Ordinal);
        Assert.EndsWith(" Leaving out the check that stopped the engine (Lock contention) can check the others.", report.Verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void An_engine_that_crashes_while_opening_the_dump_is_an_engine_crashed_error()
    {
        var (exitCode, error) = EngineHooks.Fail(["analyze", EngineHooks.Dump("deadlock.net11.0"), "--json"], (EngineProtocol.CrashOnVariable, EngineProtocol.Open));

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.EngineCrashed, error.Code);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("3000000")]
    public void A_time_limit_out_of_range_is_an_invalid_argument(string seconds)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exitCode = CliApp.Run(["analyze", "missing.dmp", "--time-limit", seconds, "--json"], output, error, TestContext.Current.CancellationToken);

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.InvalidArguments, JsonSerializer.Deserialize(output.ToString(), AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }
}

/// <summary>A hang past the time limit, which takes about 30 seconds; in a class of its own, so that it runs in parallel with the others.</summary>
public sealed class EngineTimeLimitTests
{
    [Fact]
    public void An_analysis_that_hangs_past_the_time_limit_reports_the_rules_that_finished()
    {
        // The limit covers opening the dump, which can take seconds on a slow runner.
        var (exitCode, report) = EngineHooks.Analyze(EngineHooks.Dump("deadlock.net11.0"), ["--time-limit", "15"], (EngineProtocol.HangOnVariable, "DM0003"));

        Assert.Equal(CliApp.Incomplete, exitCode);
        Assert.Equal(RuleOutcome.Found, Assert.Single(report.Rules, r => r.RuleId == "DM0003").Outcome);
        RuleRun[] after = [.. report.Rules.SkipWhile(r => r.RuleId != "DM0004")];
        Assert.All(after, r => Assert.Equal((RuleOutcome.Cancelled, OutcomeReason.TimeLimit), (r.Outcome, r.ReasonCode)));
        Assert.Equal("The analysis ran past its time limit, and the check did not stop, so the engine process that ran it was ended.", after[0].Message);
        Assert.Equal("The analysis ran past its time limit before the check started.", after[1].Message);
    }
}

/// <summary>Analyses stopped while the engine hangs, which each wait out a 10-second grace period; in a class of their own, so that they run in parallel with the others.</summary>
public sealed class EngineStopTests
{
    [Fact]
    public void Cancelling_an_analysis_that_hangs_still_reports_the_rules_that_finished()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var error = new EngineHooks.LineWatcher("made the engine hang", () => _ = cancellation.CancelAsync());

        var (exitCode, output) = EngineHooks.Run(["analyze", EngineHooks.Dump("deadlock.net11.0"), "--json"], error, cancellation.Token, (EngineProtocol.HangOnVariable, "DM0003"));

        AnalysisReport report = JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.AnalysisReport)!;
        Assert.Equal(CliApp.Incomplete, exitCode);
        Assert.Equal(RuleOutcome.Found, Assert.Single(report.Rules, r => r.RuleId == "DM0003").Outcome);
        Assert.All(report.Rules.SkipWhile(r => r.RuleId != "DM0004"), r => Assert.Equal((RuleOutcome.Cancelled, (OutcomeReason?)null), (r.Outcome, r.ReasonCode)));
    }

    [Fact]
    public void Opening_a_dump_past_the_time_limit_is_a_time_limit_error()
    {
        var (exitCode, error) = EngineHooks.Fail(["analyze", EngineHooks.Dump("deadlock.net11.0"), "--json", "--time-limit", "1"], (EngineProtocol.HangOnVariable, EngineProtocol.Open));

        Assert.Equal(CliApp.Incomplete, exitCode);
        Assert.Equal((ErrorCode.TimeLimit, "Opening the dump took longer than the time limit of 1 s."), (error.Code, error.Message));
    }
}

/// <summary>Runs the command-line tool with the engine's test hooks set.</summary>
internal static class EngineHooks
{
    public static (int ExitCode, AnalysisReport Report) Analyze(string dump, string[] options, params (string Name, string Value)[] hooks)
    {
        using var error = new StringWriter();
        var (exitCode, output) = Run(["analyze", dump, "--json", .. options], error, TestContext.Current.CancellationToken, hooks);
        return (exitCode, JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.AnalysisReport)!);
    }

    public static (int ExitCode, ErrorDetail Error) Fail(string[] arguments, params (string Name, string Value)[] hooks)
    {
        using var error = new StringWriter();
        var (exitCode, output) = Run(arguments, error, TestContext.Current.CancellationToken, hooks);
        return (exitCode, JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.ErrorReport)!.Error);
    }

    public static (int ExitCode, string Output) Run(string[] arguments, TextWriter error, CancellationToken cancellationToken, params (string Name, string Value)[] hooks)
    {
        using var output = new StringWriter();
        Dictionary<string, string> environment = hooks.ToDictionary(h => h.Name, h => h.Value);
        int exitCode = CliApp.Run(arguments, output, error, name => environment.GetValueOrDefault(name) ?? Environment.GetEnvironmentVariable(name), cancellationToken);
        return (exitCode, output.ToString());
    }

    public static string Dump(string corpusCase)
    {
        string? root = Environment.GetEnvironmentVariable("DUMPMINER_CORPUS");
        Assert.SkipWhen(string.IsNullOrEmpty(root), "Set DUMPMINER_CORPUS to a folder created by 'DumpMiner.Corpus generate'.");
        return Path.Combine(root, corpusCase, "dump.dmp");
    }

    /// <summary>Standard error that calls <paramref name="onLine"/> once a line containing <paramref name="text"/> is written.</summary>
    public sealed class LineWatcher(string text, Action onLine) : StringWriter
    {
        public override void WriteLine(string? value)
        {
            base.WriteLine(value);
            if (value?.Contains(text, StringComparison.Ordinal) == true)
            {
                onLine();
            }
        }
    }
}
