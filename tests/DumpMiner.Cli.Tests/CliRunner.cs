// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;

namespace DumpMiner.Tests.Cli;

/// <summary>Runs the command line in-process and captures what it writes.</summary>
internal static class CliRunner
{
    public static (int ExitCode, string Output, string Error) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(args, output, error, TestContext.Current.CancellationToken);
        return (exitCode, output.ToString(), error.ToString());
    }

    /// <summary>A file of a case of the generated corpus; the test is skipped when there is no corpus.</summary>
    public static string CorpusDump(string corpusCase, string file = "dump.dmp")
    {
        string? root = Environment.GetEnvironmentVariable("DUMPMINER_CORPUS");
        Assert.SkipWhen(string.IsNullOrEmpty(root), "Set DUMPMINER_CORPUS to a folder created by 'DumpMiner.Corpus generate'.");
        return Path.Combine(root, corpusCase, file);
    }

    /// <summary>The object paths that one rule cites in its analysis of a dump.</summary>
    public static ObjectPathEvidence[] CitedPaths(string dump, string rule)
    {
        var (exitCode, json, error) = Run("analyze", dump, "--json", "--rule", rule);
        Assert.True(exitCode is CliApp.Success, error);
        return [.. JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.AnalysisReport)!.Evidence.Values.OfType<ObjectPathEvidence>()];
    }
}
