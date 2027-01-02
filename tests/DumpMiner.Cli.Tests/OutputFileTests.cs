// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Cli;

namespace DumpMiner.Tests.Cli;

public sealed class OutputFileTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("dumpminer-output-");

    private FileInfo Output => new(Path.Combine(_folder.FullName, "report.json"));

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public void A_file_the_system_does_not_find_at_first_is_written()
    {
        int calls = 0;

        string? failure = OutputFile.Write(Output, "report", (source, target) =>
        {
            if (++calls < 4)
            {
                throw new FileNotFoundException(null, target);
            }

            File.Move(source, target, overwrite: true);
        });

        Assert.Null(failure);
        Assert.Equal(4, calls);
        Assert.Equal("report" + Environment.NewLine, File.ReadAllText(Assert.Single(_folder.GetFiles()).FullName));
    }

    [Fact]
    public void A_file_the_system_never_finds_is_named_and_removed()
    {
        string source = "";

        string? failure = OutputFile.Write(Output, "report", (from, target) =>
        {
            source = from;
            throw new FileNotFoundException(null, target);
        });

        Assert.Equal($"The text was written to {source} first, and the system does not find that file to rename it.", failure);
        Assert.Empty(_folder.GetFiles());
    }

    [Fact]
    public void A_file_that_something_else_removed_is_not_waited_for()
    {
        int calls = 0;
        string source = "";

        string? failure = OutputFile.Write(Output, "report", (from, target) =>
        {
            calls++;
            source = from;
            File.Delete(from);
            File.Move(from, target, overwrite: true);
        });

        Assert.Equal($"The text was written to {source} first, and that file is gone.", failure);
        Assert.Equal(1, calls);
    }
}
