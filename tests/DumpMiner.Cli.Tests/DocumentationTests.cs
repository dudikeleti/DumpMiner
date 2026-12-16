// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;
using DumpMiner.Cli;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

public sealed partial class DocumentationTests
{
    [Fact]
    public void The_root_help_is_not_padded_to_the_schema_names()
    {
        var (exitCode, output, _) = Run("--help");

        // Off a terminal, help is not wrapped: an argument listed with every name it accepts once padded every line to 1,313 columns.
        Assert.Equal(CliApp.Success, exitCode);
        Assert.Contains("schema <name>", output, StringComparison.Ordinal);
        Assert.DoesNotMatch(" {61}", output);
    }

    [Fact]
    public void The_schema_help_lists_every_name_on_a_line_of_its_own()
    {
        var (exitCode, output, _) = Run("schema", "--help");

        string[] lines = output.ReplaceLineEndings("\n").Split('\n');
        Assert.Equal(CliApp.Success, exitCode);
        Assert.All(CliApp.Schemas, schema => Assert.Contains(lines, line => line.Trim() == schema.Name));
        Assert.All(lines, line => Assert.True(line.Length <= 80, line));
    }

    [Fact]
    public void The_command_line_documentation_lists_every_schema()
    {
        string text = RepositoryFiles.ReadText("docs/cli.md");
        int start = text.IndexOf("### `schema [<name>]`", StringComparison.Ordinal);
        int end = text.IndexOf("\n## ", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "docs/cli.md has no schema section.");

        string[] listed = [.. Code().Matches(text[start..end]).Select(m => m.Groups[1].Value).Where(name => !name.Contains(' ', StringComparison.Ordinal))];

        Assert.Equal(CliApp.Schemas.Select(s => s.Name).Order(StringComparer.Ordinal), listed.Order(StringComparer.Ordinal));
    }

    [GeneratedRegex("`([^`]+)`")]
    private static partial Regex Code();
}
