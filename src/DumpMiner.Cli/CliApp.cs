// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using DumpMiner.Dumps;

namespace DumpMiner.Cli;

/// <summary>Command-line entry point, separated from <c>Program</c> so it can be tested in-process.</summary>
internal static class CliApp
{
    /// <summary>Exit code for success.</summary>
    public const int Success = 0;

    /// <summary>Exit code when the dump was read but at least one runtime in it could not be opened.</summary>
    public const int RuntimeError = 1;

    /// <summary>Exit code for invalid arguments, a missing file or a file that is not a readable dump.</summary>
    public const int UsageError = 2;

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        var dumpArgument = new Argument<FileInfo>("dump") { Description = "Path of the dump file." };
        var dacOption = new Option<FileInfo?>("--dac") { Description = "DAC library to use instead of searching for one." };
        var noVerifyOption = new Option<bool>("--no-verify-dac-signature")
        {
            Description = "Do not check the DAC signature on Windows (for dumps from a trusted source).",
        };
        var jsonOption = new Option<bool>("--json") { Description = "Write the result as JSON." };

        var info = new Command("info", "Show the operating system, architecture and .NET runtimes found in a dump.")
        {
            dumpArgument,
            dacOption,
            noVerifyOption,
            jsonOption,
        };
        info.SetAction(parse => Info(
            parse.GetRequiredValue(dumpArgument),
            parse.GetValue(dacOption),
            verifySignature: !parse.GetValue(noVerifyOption),
            json: parse.GetValue(jsonOption),
            output,
            error));

        var root = new RootCommand("DumpMiner: explained diagnoses from .NET memory dumps.") { info };
        var configuration = new InvocationConfiguration { Output = output, Error = error };
        ParseResult parsed = root.Parse(args);
        int exitCode = parsed.Invoke(configuration);
        return parsed.Errors.Count > 0 ? UsageError : exitCode;
    }

    private static int Info(FileInfo dump, FileInfo? dac, bool verifySignature, bool json, TextWriter output, TextWriter error)
    {
        if (!dump.Exists)
        {
            error.WriteLine($"Dump not found: {dump.FullName}");
            return UsageError;
        }

        if (dac is { Exists: false })
        {
            error.WriteLine($"DAC not found: {dac.FullName}");
            return UsageError;
        }

        DumpSummary summary;
        try
        {
            summary = DumpInspector.Summarize(dump.FullName, new DumpOpenOptions { DacPath = dac?.FullName, VerifyDacSignature = verifySignature });
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException)
        {
            error.WriteLine($"Cannot read {dump.FullName}: {ex.Message}");
            return UsageError;
        }

        if (json)
        {
            output.WriteLine(JsonSerializer.Serialize(summary, CliJsonContext.Default.DumpSummary));
        }
        else
        {
            WriteText(summary, output);
        }

        return summary.Runtimes.Any(r => r.Error is not null) ? RuntimeError : Success;
    }

    private static void WriteText(DumpSummary summary, TextWriter output)
    {
        var c = CultureInfo.InvariantCulture;
        output.WriteLine(string.Create(c, $"Dump:          {summary.Path}"));
        output.WriteLine(string.Create(c, $"OS:            {summary.OS}"));
        output.WriteLine(string.Create(c, $"Architecture:  {summary.Architecture}"));
        if (summary.Runtimes.Count == 0)
        {
            output.WriteLine("Runtimes:      none (no .NET runtime found in this dump)");
            return;
        }

        foreach (var runtime in summary.Runtimes)
        {
            output.WriteLine();
            output.WriteLine(string.Create(c, $"Runtime:       {runtime.Kind} {runtime.Version ?? "(version unknown)"}"));
            output.WriteLine(string.Create(c, $"Module:        {runtime.RuntimeModulePath}"));
            output.WriteLine(string.Create(c, $"DAC:           {DescribeDac(runtime.Dac)}"));
            if (runtime.Error is not null)
            {
                output.WriteLine(string.Create(c, $"Error:         {runtime.Error}"));
                foreach (string note in runtime.DacNotes)
                {
                    output.WriteLine(string.Create(c, $"               {note}"));
                }

                continue;
            }

            output.WriteLine(string.Create(c, $"Threads:       {runtime.Threads}"));
            output.WriteLine(string.Create(c, $"Managed heap:  {runtime.ManagedHeapBytes:N0} bytes ({(runtime.IsServerGC == true ? "server" : "workstation")} GC)"));
        }
    }

    private static string DescribeDac(DacCandidate? dac) => dac switch
    {
        null => "not found",
        { Source: DacSource.ClrMD } => "located by ClrMD",
        { Source: DacSource.UserSpecified } => $"{dac.Path} (given by the user, not verified)",
        _ => $"{dac.Path} (same runtime build, verified)",
    };
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(DumpSummary))]
internal sealed partial class CliJsonContext : JsonSerializerContext;
