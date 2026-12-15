// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>Runs <c>decompile</c> on real dumps from the generated corpus; skipped when there is none.</summary>
public sealed class DecompileCommandTests
{
    private const string Case = "deadlock.net11.0";

    [Fact]
    public void A_frame_of_the_deadlock_decompiles_into_its_locks()
    {
        string dump = CorpusDump(Case);
        string address = Frames(dump).First(f => f.Name.EndsWith("Ledger.Transfer", StringComparison.Ordinal)).InstructionPointer;

        var (exitCode, json, error) = Run("decompile", dump, address, "--json");

        Assert.True(exitCode == CliApp.Success, error);
        DecompileReport report = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.DecompileReport)!;
        Assert.Equal(CodeItemKind.Method, report.Item!.Kind);
        Assert.Equal("DumpMiner.Corpus.Scenarios.Banking.Ledger.Transfer", report.Item.Name);
        Assert.Contains("lock (from)", report.Code, StringComparison.Ordinal);
        Assert.Equal(0, report.WithheldStrings);

        // What the decompiler had to read on this machine depends on the machine; each one is a file here, and the note counts them.
        Assert.All(report.ReadOnThisMachine, a => Assert.True(File.Exists(a.Path), a.Path));
        Assert.All(report.ReadOnThisMachine.Where(a => a.ForwardedTypesUsed.Count > 0), a => Assert.True(a.Direct, a.Name));
        if (report.ReadOnThisMachine.Count > 1)
        {
            Assert.Contains(report.Notes, n => n.StartsWith($"The process had not loaded {report.ReadOnThisMachine.Count} assemblies", StringComparison.Ordinal));
        }

        (exitCode, string markdown, error) = Run("decompile", dump, address);
        Assert.True(exitCode == CliApp.Success, error);
        markdown = markdown.ReplaceLineEndings("\n");
        Assert.Contains("# DumpMiner.Corpus.Scenarios.Banking.Ledger.Transfer(", markdown, StringComparison.Ordinal);
        Assert.Contains($"- Method of DumpMiner.Corpus.dll, metadata token {report.Item.MetadataToken}, method descriptor {report.Item.Method!.MethodDesc}", markdown, StringComparison.Ordinal);
        Assert.Contains("## C#\n\n```csharp\n", markdown, StringComparison.Ordinal);
        Assert.Contains("\tlock (from)\n", markdown, StringComparison.Ordinal);
        Assert.Equal(report.ReadOnThisMachine.Count > 0, markdown.Contains("## Read on this machine\n", StringComparison.Ordinal));
    }

    [Fact]
    public void A_type_decompiles_with_all_its_members()
    {
        var (exitCode, json, error) = Run("decompile", CorpusDump(Case), "DumpMiner.Corpus.dll!DumpMiner.Corpus.Scenarios.Banking.Ledger", "--json");

        Assert.True(exitCode == CliApp.Success, error);
        DecompileReport report = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.DecompileReport)!;
        Assert.Equal(CodeItemKind.Type, report.Item!.Kind);
        Assert.Null(report.Item.Method);
        Assert.Contains("public static void Transfer(", report.Code, StringComparison.Ordinal);
        Assert.Contains("public static void TransferGuarded(", report.Code, StringComparison.Ordinal);
    }

    [Fact]
    public void A_module_becomes_a_project_in_the_folder()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"dumpminer-cli-decompile-{Guid.NewGuid():N}");
        try
        {
            var (exitCode, markdown, error) = Run("decompile", CorpusDump(Case), "DumpMiner.Corpus.dll", "--project", folder);

            Assert.True(exitCode == CliApp.Success, error);
            Assert.Contains("## Project", markdown, StringComparison.Ordinal);
            // Markdown escapes the backslashes of a Windows path.
            Assert.Contains($"- Folder: {Regex.Replace(Path.GetFullPath(folder), @"[\\`*_~\[\]<>|#]", @"\$0")}", markdown, StringComparison.Ordinal);
            Assert.Single(Directory.EnumerateFiles(folder, "*.csproj"));
            Assert.NotEmpty(Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories));
            Assert.DoesNotContain("## C#", markdown, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    [Fact]
    public void A_folder_that_is_not_empty_is_refused_before_the_dump_is_read()
    {
        string folder = Directory.CreateTempSubdirectory("dumpminer-cli-decompile-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "keep.txt"), "mine");

            var (exitCode, json, _) = Run("decompile", "any.dmp", "App.dll", "--project", folder, "--json");

            Assert.Equal(CliApp.UsageError, exitCode);
            Assert.Equal(ErrorCode.OutputNotWritable, JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
            Assert.Equal(["keep.txt"], Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("DumpMiner.Corpus.Scenarios.NoSuchType", ErrorCode.UnknownType)]
    [InlineData("0x10", ErrorCode.UnknownMethod)]
    [InlineData("DumpMiner.Corpus.dll", ErrorCode.InvalidArguments)]
    public void A_target_that_is_no_method_or_type_is_an_error(string target, ErrorCode code)
    {
        var (exitCode, json, _) = Run("decompile", CorpusDump(Case), target, "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        ErrorDetail error = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error;
        Assert.Equal(code, error.Code);
        Assert.Equal(code switch { ErrorCode.UnknownType => DecompileReport.TargetHint, ErrorCode.UnknownMethod => MethodReport.AddressHint, _ => null }, error.Hint);
    }

    private static IEnumerable<Frame> Frames(string dump)
    {
        var (exitCode, json, error) = Run("threads", dump, "--json");
        Assert.True(exitCode == CliApp.Success, error);
        return JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ThreadReport)!.Groups.SelectMany(g => g.Frames).Where(f => f.Kind == FrameKind.Managed);
    }
}
