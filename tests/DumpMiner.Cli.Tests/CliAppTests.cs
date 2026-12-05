// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Cli;

namespace DumpMiner.Tests.Cli;

public sealed class CliAppTests
{
    [Fact]
    public void Missing_command_is_a_usage_error()
    {
        var (exitCode, _, _) = Run();

        Assert.Equal(CliApp.UsageError, exitCode);
    }

    [Fact]
    public void Unknown_option_is_a_usage_error()
    {
        var (exitCode, _, _) = Run("info", "x.dmp", "--bogus");

        Assert.Equal(CliApp.UsageError, exitCode);
    }

    [Fact]
    public void Missing_dump_is_reported()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".dmp");

        var (exitCode, _, error) = Run("info", path);

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Contains("Dump not found", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_dac_is_reported()
    {
        string dump = Path.GetTempFileName();
        try
        {
            var (exitCode, _, error) = Run("info", dump, "--dac", dump + ".missing");

            Assert.Equal(CliApp.UsageError, exitCode);
            Assert.Contains("DAC not found", error, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(dump);
        }
    }

    [Fact]
    public void File_that_is_not_a_dump_is_reported()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "not a dump");

            var (exitCode, _, error) = Run("info", path);

            Assert.Equal(CliApp.UsageError, exitCode);
            Assert.Contains("Cannot read", error, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Help_lists_the_info_command()
    {
        var (exitCode, output, _) = Run("--help");

        Assert.Equal(CliApp.Success, exitCode);
        Assert.Contains("info", output, StringComparison.Ordinal);
    }

    private static (int ExitCode, string Output, string Error) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(args, output, error);
        return (exitCode, output.ToString(), error.ToString());
    }
}
