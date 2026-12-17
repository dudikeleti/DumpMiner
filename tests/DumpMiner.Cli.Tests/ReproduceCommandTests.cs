// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>
/// Runs <c>reproduce</c> on real dumps from the generated corpus; skipped when there is none. Where the machine offers
/// no sandbox, as on Windows and macOS, the frames are read but not run, and the report says so.
/// </summary>
public sealed class ReproduceCommandTests
{
    private const string Apply = "DumpMiner.Corpus.Scenarios.Orders.OrderService.Apply";

    // Set where the machine is known to make the sandbox, as CI's Linux runners do, so that a sandbox that cannot be
    // made fails the tests instead of leaving the frames not run.
    private static bool SandboxRequired => Environment.GetEnvironmentVariable("DUMPMINER_REQUIRE_SANDBOX") == "1";

    [Theory]
    [InlineData("unhandled-exception.net11.0")]
    [InlineData("unhandled-exception.net10.0")]
    public void The_failing_method_throws_the_dumps_exception_again(string corpusCase)
    {
        ReproduceReport report = Reproduce(CorpusDump(corpusCase));

        Assert.Equal("System.NullReferenceException", report.Exception?.Type);
        ReproducedFrame failing = report.Frames[0];
        Assert.Equal((0, Apply), (failing.Index, failing.Method.Name));
        Assert.Equal((CodeTier.QuickJitted, false), (failing.Tier, failing.Optimized));
        if (!IsX64(report))
        {
            Assert.Equal(RerunOutcome.ArgumentsUnavailable, failing.Outcome);
            return;
        }

        Assert.Equal(["this", "order"], failing.Arguments!.Select(a => a.Name));
        Assert.All(failing.Arguments!, a => Assert.True(a.Available, a.Name));
        if (report.Sandbox.Unavailable is not null)
        {
            Assert.False(SandboxRequired, $"This machine must make the sandbox: {report.Sandbox.Unavailable}");
            Assert.Equal((AnalysisStatus.Failed, OutcomeReason.SandboxUnavailable, false), (report.Status, report.ReasonCode, report.Reproduced));
            Assert.All(report.Frames, f => Assert.Equal(RerunOutcome.NotRun, f.Outcome));
            return;
        }

        Assert.Equal((AnalysisStatus.Complete, null, true), (report.Status, report.ReasonCode, report.Reproduced));
        Assert.Equal(OperatingSystem.IsWindows() ? SandboxKind.WindowsAppContainer : SandboxKind.LinuxNamespaces, report.Sandbox.Kind);
        Assert.Equal(RerunOutcome.Reproduced, failing.Outcome);
        Assert.Equal((report.Exception!.Type, report.Exception.Message), (failing.Thrown!.Type, failing.Thrown.Message));
        Assert.Equal(Apply, failing.Thrown.Frames[^1]);
        Assert.All(report.Frames.Skip(1), f => Assert.Equal(RerunOutcome.NotRun, f.Outcome));
        Assert.Contains(report.Program, a => a is { Name: "DumpMiner.Corpus", Source: ProgramAssemblySource.File });

        // The rerun sets the addresses its objects hold to zero: said once, naming every type, not once for each.
        string zeroed = Assert.Single(report.Notes, n => n.Contains("set to zero", StringComparison.Ordinal));
        Assert.Contains("IntPtr", zeroed, StringComparison.Ordinal);
    }

    [Fact]
    public void A_fixed_build_that_still_fails_is_not_a_fix()
    {
        string dump = CorpusDump("unhandled-exception.net11.0");
        ReproduceReport first = Reproduce(dump);
        Assert.SkipWhen(!first.Reproduced, $"The frames were not run: {first.Sandbox.Unavailable}");

        // The dump's own build, given as the fixed one, throws the same exception.
        string build = Path.GetDirectoryName(first.Program.Single(a => a.Name == "DumpMiner.Corpus").Path)!;
        ReproduceReport report = Reproduce(dump, "--fixed", build);

        Assert.Equal((true, false), (report.Reproduced, report.FixConfirmed));
        Assert.Equal(RerunOutcome.Reproduced, report.Frames[0].Fixed?.Outcome);
    }

    [Theory]
    [InlineData("async-void-crash.net11.0")]
    [InlineData("async-void-crash.net10.0")]
    public void A_frame_whose_stack_is_gone_is_not_run(string corpusCase)
    {
        ReproduceReport report = Reproduce(CorpusDump(corpusCase));

        Assert.Equal("System.InvalidOperationException", report.Exception?.Type);
        Assert.False(report.Reproduced);
        ReproducedFrame frame = Assert.Single(report.Frames);
        Assert.Null(frame.Arguments);
        Assert.Equal(IsX64(report) ? RerunOutcome.NotOnStack : RerunOutcome.ArgumentsUnavailable, frame.Outcome);
    }

    [Fact]
    public void A_dump_without_an_exception_runs_nothing()
    {
        ReproduceReport report = Reproduce(CorpusDump("idle.net11.0"));

        Assert.Equal((AnalysisStatus.Failed, OutcomeReason.NoException, false), (report.Status, report.ReasonCode, report.Reproduced));
        Assert.Null(report.Exception);
        Assert.Empty(report.Frames);
    }

    [Fact]
    public void A_dump_without_the_heap_runs_nothing()
    {
        ReproduceReport report = Reproduce(CorpusDump("handled-exception.net11.0", "dump.mini.dmp"));

        Assert.Equal((AnalysisStatus.Failed, OutcomeReason.HeapNotInDump), (report.Status, report.ReasonCode));
        Assert.Empty(report.Frames);
    }

    [Fact]
    public void The_markdown_report_names_each_frame_and_its_rerun()
    {
        var (exitCode, markdown, error) = Run("reproduce", CorpusDump("unhandled-exception.net11.0"), "--offline");

        Assert.True(exitCode is CliApp.Success or CliApp.Incomplete, error);
        Assert.Contains("| 0 | DumpMiner.Corpus.Scenarios.Orders.OrderService.Apply |", markdown, StringComparison.Ordinal);
        Assert.Contains("- Exception: System.NullReferenceException on ", markdown, StringComparison.Ordinal);
    }

    private static bool IsX64(ReproduceReport report) => report.Dump.Architecture == "X64";

    private static ReproduceReport Reproduce(string dump, params string[] options)
    {
        var (exitCode, json, error) = Run(["reproduce", dump, "--json", "--offline", .. options]);
        Assert.True(exitCode is CliApp.Success or CliApp.Incomplete, error);
        return JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ReproduceReport)!;
    }
}
