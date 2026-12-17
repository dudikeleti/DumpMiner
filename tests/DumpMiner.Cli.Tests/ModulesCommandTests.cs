// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using DumpMiner.Dumps;
using DumpMiner.Modules;

namespace DumpMiner.Tests.Cli;

/// <summary>Runs <c>modules</c> on a real dump from the generated corpus; skipped when there is none.</summary>
public sealed class ModulesCommandTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("dumpminer-modules-cli-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void The_named_module_is_extracted_and_reported_as_json()
    {
        string output = Path.Combine(_directory, "out");

        var (exitCode, json, _) = Run("modules", CorpusDump(), "--extract", output, "--name", "dumpminer.corpus", "--json", "--offline", "--symbol-cache", Path.Combine(_directory, "cache"));

        Assert.Equal(CliApp.Success, exitCode);
        ModuleReport report = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ModuleReport)!;
        Assert.Equal(AnalysisReport.CurrentSchemaVersion, report.SchemaVersion);
        DumpModule module = Assert.Single(report.Modules);
        Assert.Equal(("DumpMiner.Corpus.dll", true), (module.Name, module.InRuntimeList));
        ModuleExtraction extraction = Assert.Single(report.Extractions);
        Assert.True(extraction.IsComplete, string.Join(" ", extraction.Notes));
        Assert.Equal(Path.Combine(output, "DumpMiner.Corpus.dll"), extraction.OutputPath);
        Assert.True(File.Exists(extraction.OutputPath));
    }

    [Fact]
    public void Without_a_runtime_the_result_is_incomplete()
    {
        string notADac = Path.Combine(_directory, "not-a-dac.so");
        File.WriteAllText(notADac, "not a library");

        // Without the signature check, which rejects the file first on Windows, every OS fails at loading it.
        var (exitCode, json, _) = Run("modules", CorpusDump(), "--dac", notADac, "--no-verify-dac-signature", "--json");

        Assert.Equal(CliApp.Incomplete, exitCode);
        ModuleReport report = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ModuleReport)!;
        Assert.Equal(RuntimeOpenError.DacLoadFailed, Assert.Single(report.Dump.Runtimes).ErrorCode);
        Assert.DoesNotContain(report.Modules, m => m.InRuntimeList);
    }

    [Fact]
    public void Text_output_lists_the_modules()
    {
        var (exitCode, output, _) = Run("modules", CorpusDump(), "--offline", "--symbol-cache", Path.Combine(_directory, "cache"));

        Assert.Equal(CliApp.Success, exitCode);
        Assert.Contains("DumpMiner.Corpus.dll", output, StringComparison.Ordinal);
        if (OperatingSystem.IsLinux())
        {
            Assert.Contains("native libraries, ELF files, not PE modules: --extract and --image do not read them.", output, StringComparison.Ordinal);
            Assert.Matches(@"0x[0-9a-f]+ +[0-9,]+  [0-9.]+ +[0-9a-f]{40}  /\S+/libcoreclr\.so\n", output.ReplaceLineEndings("\n"));
            Assert.Contains("ld-linux", output, StringComparison.Ordinal);
        }
        else if (OperatingSystem.IsWindows())
        {
            Assert.DoesNotContain("native libraries", output, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Names_choose_native_libraries_too()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux dumps have native libraries apart from the PE modules.");
        var (exitCode, json, _) = Run("modules", CorpusDump(), "--name", "coreclr", "--json", "--offline", "--symbol-cache", Path.Combine(_directory, "cache"));

        Assert.Equal(CliApp.Success, exitCode);
        ModuleReport report = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ModuleReport)!;
        Assert.Empty(report.Modules);
        NativeLibrary runtime = Assert.Single(report.NativeLibraries);
        Assert.Equal("libcoreclr.so", runtime.Name);
        Assert.Equal(NativeLibraryFormat.Elf, runtime.Format);
        Assert.Equal(report.Dump.Runtimes[0].FileVersion, runtime.Version);
    }

    private static string CorpusDump()
    {
        string? root = Environment.GetEnvironmentVariable("DUMPMINER_CORPUS");
        Assert.SkipWhen(string.IsNullOrEmpty(root), "Set DUMPMINER_CORPUS to a folder created by 'DumpMiner.Corpus generate'.");
        return Path.Combine(root, "deadlock.net11.0", "dump.dmp");
    }

    private static (int ExitCode, string Output, string Error) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(args, output, error, TestContext.Current.CancellationToken);
        return (exitCode, output.ToString(), error.ToString());
    }
}
