// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using DumpMiner.Dumps;
using DumpMiner.Engine;

namespace DumpMiner.Tests.Cli;

/// <summary>
/// A file that is not a dump, a dump cut short, and DumpMiner running out of memory each say what happened and what
/// helps, and none of them reads as a bug. The cut copies of corpus dumps need the corpus; the rest run without it.
/// </summary>
public sealed class DamagedDumpCommandTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dumpminer-damaged-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void An_empty_file_is_named_as_such()
    {
        string file = Write("empty.dmp", []);

        var (exitCode, error) = EngineHooks.Fail(["info", file, "--json"]);

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal((ErrorCode.DumpUnreadable, $"Cannot read {file}. This file is empty."), (error.Code, error.Message));
        Assert.Equal("The dump was not written, or its copy did not finish. Copy it again, or take a new dump.", error.Hint);
    }

    [Theory]
    [InlineData("info")]
    [InlineData("analyze")]
    public void A_file_that_is_not_a_dump_says_so_and_names_the_dumps_DumpMiner_reads(string command)
    {
        string file = Write("report.dmp", Encoding.UTF8.GetBytes("{\"schemaVersion\":\"1.0\"}"));

        var (exitCode, error) = EngineHooks.Fail([command, file, "--json"]);

        Assert.Equal((CliApp.UsageError, ErrorCode.DumpUnreadable), (exitCode, error.Code));
        Assert.EndsWith("This file is not a memory dump: it does not start with a minidump, ELF core or Mach-O core header.", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("stream", error.Message, StringComparison.Ordinal);
        Assert.Contains("Windows minidumps", error.Hint, StringComparison.Ordinal);
    }

    [Fact]
    public void Running_out_of_memory_in_a_command_is_a_resource_limit_not_a_bug()
    {
        string file = Write("report.dmp", Encoding.UTF8.GetBytes("{}"));

        var (exitCode, error) = EngineHooks.Fail(["info", file, "--json"], (EngineProtocol.OutOfMemoryOnVariable, "info"));

        Assert.Equal((CliApp.UsageError, ErrorCode.ResourceLimit), (exitCode, error.Code));
        Assert.Equal("DumpMiner ran out of memory while it ran the info command.", error.Message);
        Assert.StartsWith("This is a limit of the machine, not a bug:", error.Hint, StringComparison.Ordinal);
        Assert.Contains("command-line tool (dumpminer) on a machine with more memory", error.Hint, StringComparison.Ordinal);
    }

    [Fact]
    public void Running_out_of_memory_in_the_engine_is_a_resource_limit_not_a_bug()
    {
        string file = Write("report.dmp", Encoding.UTF8.GetBytes("{}"));

        var (exitCode, error) = EngineHooks.Fail(["analyze", file, "--json"], (EngineProtocol.OutOfMemoryOnVariable, EngineProtocol.Open));

        Assert.Equal((CliApp.UsageError, ErrorCode.ResourceLimit), (exitCode, error.Code));
        Assert.Equal("DumpMiner ran out of memory while it worked on the open request.", error.Message);
        Assert.StartsWith("This is a limit of the machine, not a bug:", error.Hint, StringComparison.Ordinal);
    }

    [Fact]
    public void Running_out_of_memory_while_the_heap_is_measured_is_a_resource_limit_not_a_bug()
    {
        var (exitCode, error) = EngineHooks.Fail(["retained", EngineHooks.Dump("deadlock.net11.0"), "--json"], (EngineProtocol.OutOfMemoryOnVariable, "retained"));

        Assert.Equal((CliApp.UsageError, ErrorCode.ResourceLimit), (exitCode, error.Code));
        Assert.Equal("DumpMiner ran out of memory while the heap was being measured.", error.Message);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(0.99)]
    [InlineData(1.0)]
    public void A_dump_cut_short_is_reported_as_incomplete_and_not_as_a_missing_dac(double share)
    {
        string source = EngineHooks.Dump("deadlock.net11.0");
        long length = new FileInfo(source).Length;
        long kept = share == 1.0 ? length - 1 : (long)(length * share);
        string cut = Cut(source, kept);

        string incomplete = string.Create(CultureInfo.InvariantCulture, $"This dump file is incomplete: it has {kept:N0} of the {length:N0} bytes its headers describe.");

        var (infoExit, info) = EngineHooks.Run(["info", cut, "--json", "--offline"], TextWriter.Null, TestContext.Current.CancellationToken);
        var (analyzeExit, output) = EngineHooks.Run(["analyze", cut, "--json", "--offline"], TextWriter.Null, TestContext.Current.CancellationToken);
        if (JsonNode.Parse(output)?["error"] is { } failure)
        {
            // A Mach-O core cut short may not open at all: then the file itself is the error, in the same words, which info
            // puts after the file's path. Linux and Windows dumps open, and their runtime is what cannot be read, unless the
            // cut falls in the header of the runtime's library, which some dumps have at 99% of the file.
            Assert.True(OperatingSystem.IsMacOS() || share < 1.0, output);
            JsonNode? infoFailure = JsonNode.Parse(info)?["error"];
            Assert.Equal(
                (CliApp.UsageError, CliApp.UsageError, "dump-truncated", "dump-truncated", incomplete, $"Cannot read {cut}. {incomplete}"),
                (infoExit, analyzeExit, infoFailure?["code"]?.GetValue<string>(), failure["code"]?.GetValue<string>(),
                    failure["message"]?.GetValue<string>(), infoFailure?["message"]?.GetValue<string>()));
            return;
        }

        AnalysisReport report = JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.AnalysisReport)!;
        Assert.Equal((CliApp.Incomplete, CliApp.Incomplete), (infoExit, analyzeExit));
        RuntimeSummary runtime = Assert.Single(JsonSerializer.Deserialize(info, AnalysisJsonContext.Default.DumpInfo)!.Dump.Runtimes);
        Assert.Equal(RuntimeOpenError.DumpTruncated, runtime.ErrorCode);
        Assert.Equal(incomplete, runtime.Error);
        Assert.Empty(runtime.DacNotes);
        Assert.Equal(VerdictKind.NotAnalyzed, report.Verdict.Kind);
        Assert.StartsWith("The dump was not analysed: the dump file is incomplete", report.Verdict.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("DAC", report.Verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_dump_cut_inside_its_headers_is_an_incomplete_file_error()
    {
        string dump = EngineHooks.Dump("deadlock.net11.0");
        // A minidump's stream directory follows its 32-byte header and fits in a page, so a cut inside it keeps one entry
        // of it; the program headers of an ELF core take more than a page.
        long at = IsMinidump(dump) ? 32 + 12 + 4 : 4096;
        string cut = Cut(dump, at);

        var (exitCode, error) = EngineHooks.Fail(["analyze", cut, "--json", "--offline"]);

        Assert.Equal((CliApp.UsageError, ErrorCode.DumpTruncated), (exitCode, error.Code));
        Assert.StartsWith(
            string.Create(CultureInfo.InvariantCulture, $"This dump file is incomplete: it has {at:N0} bytes, but its headers describe at least "),
            error.Message,
            StringComparison.Ordinal);
        Assert.Equal("Copy it again, or take a new dump.", error.Hint);
    }

    private static bool IsMinidump(string path)
    {
        Span<byte> magic = stackalloc byte[4];
        using FileStream file = File.OpenRead(path);
        file.ReadExactly(magic);
        return magic.SequenceEqual("MDMP"u8);
    }

    private string Write(string name, byte[] content)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, content);
        return path;
    }

    private string Cut(string source, long length)
    {
        string path = Path.Combine(_folder, "cut.dmp");
        File.Copy(source, path);
        using FileStream stream = File.Open(path, FileMode.Open, FileAccess.ReadWrite);
        stream.SetLength(length);
        return path;
    }
}
