// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios;
using Microsoft.Diagnostics.NETCore.Client;

namespace DumpMiner.Corpus;

/// <summary>Runs scenarios in child processes, dumps them and writes a label file next to each dump.</summary>
internal static class Generator
{
    public const string LabelsFileName = "labels.json";
    public const string DumpFileName = "dump.dmp";
    private const int SchemaVersion = 2;

    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // labels are never embedded in HTML
    };

    public static int Run(
        DirectoryInfo output,
        string[] scenarioNames,
        string[] frameworks,
        double heapGigabytes,
        TimeSpan timeout,
        TextWriter log,
        TextWriter error)
    {
        var scenarios = new List<Scenario>();
        foreach (string name in scenarioNames.Length == 0 ? ScenarioCatalog.All.Where(s => !s.OnDemand).Select(s => s.Name) : scenarioNames)
        {
            if (ScenarioCatalog.Find(name) is not { } scenario)
            {
                error.WriteLine($"Unknown scenario: {name}. Run 'list' to see them.");
                return 2;
            }

            scenarios.Add(scenario);
        }

        var available = AvailableFrameworks();
        var selected = frameworks.Length == 0 ? available.Keys.Order(StringComparer.Ordinal).ToList() : [.. frameworks];
        foreach (string framework in selected.Where(f => !available.ContainsKey(f)))
        {
            error.WriteLine($"Framework {framework} is not built. Available: {string.Join(", ", available.Keys)}.");
            return 2;
        }

        output.Create();
        int failures = 0;
        foreach (string framework in selected)
        {
            foreach (var scenario in scenarios)
            {
                string caseId = $"{scenario.Name}.{framework}";
                var directory = new DirectoryInfo(Path.Combine(output.FullName, caseId));
                if (directory.Exists)
                {
                    directory.Delete(recursive: true);
                }

                directory.Create();
                var stopwatch = Stopwatch.StartNew();
                try
                {
                    var labels = Generate(scenario, framework, available[framework], directory, heapGigabytes, timeout);
                    labels["case"] = caseId;
                    File.WriteAllText(Path.Combine(directory.FullName, LabelsFileName), labels.ToJsonString(Indented) + Environment.NewLine);
                    long size = new FileInfo(Path.Combine(directory.FullName, DumpFileName)).Length;
                    log.WriteLine($"ok    {caseId,-36} {size / (1024 * 1024),6} MB  {stopwatch.Elapsed.TotalSeconds,5:F1} s");
                }
                catch (CorpusException ex)
                {
                    failures++;
                    error.WriteLine($"FAIL  {caseId}: {ex.Message}");
                }
            }
        }

        return failures == 0 ? 0 : 1;
    }

    private static JsonObject Generate(
        Scenario scenario,
        string framework,
        string assemblyPath,
        DirectoryInfo directory,
        double heapGigabytes,
        TimeSpan timeout)
    {
        string dumpPath = Path.Combine(directory.FullName, DumpFileName);
        var start = new ProcessStartInfo(DotnetHost())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(assemblyPath);
        start.ArgumentList.Add("scenario");
        start.ArgumentList.Add(scenario.Name);
        start.Environment[LargeHeapScenario.HeapSizeVariable] = heapGigabytes.ToString(CultureInfo.InvariantCulture);
        if (scenario.Trigger == DumpTrigger.Crash)
        {
            // Ask the runtime to write a dump (with heap) when the process crashes.
            start.Environment["DOTNET_DbgEnableMiniDump"] = "1";
            start.Environment["DOTNET_DbgMiniDumpType"] = "2";
            start.Environment["DOTNET_DbgMiniDumpName"] = dumpPath;
        }

        using var process = Process.Start(start) ?? throw new CorpusException("Could not start the scenario process.");
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            string marker = scenario.Trigger == DumpTrigger.Crash ? ScenarioHost.FactsMarker : ScenarioHost.ReadyMarker;
            JsonObject message = WaitForMessage(process, marker, timeout, stderr);
            if (scenario.Trigger == DumpTrigger.Crash)
            {
                if (!process.WaitForExit(timeout))
                {
                    throw new CorpusException("The scenario did not crash in time.");
                }

                if (!File.Exists(dumpPath))
                {
                    throw new CorpusException($"The process exited with code {process.ExitCode} but wrote no dump. {stderr.Result}");
                }
            }
            else
            {
                TakeDump(message["pid"]!.GetValue<int>(), dumpPath, timeout);
            }

            return Labels(scenario, framework, message, dumpPath);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }
        }
    }

    private static JsonObject WaitForMessage(Process process, string marker, TimeSpan timeout, Task<string> stderr)
    {
        var read = Task.Run(() =>
        {
            while (process.StandardOutput.ReadLine() is { } line)
            {
                if (line.StartsWith(marker, StringComparison.Ordinal))
                {
                    return JsonNode.Parse(line[marker.Length..])!.AsObject();
                }
            }

            return null;
        });

        if (!read.Wait(timeout))
        {
            throw new CorpusException($"The scenario did not get ready within {timeout.TotalSeconds:F0} s.");
        }

        return read.Result ?? throw new CorpusException($"The scenario exited before it was ready: {stderr.Result}");
    }

    /// <summary>
    /// Asks the target's runtime to write the dump through its diagnostics IPC channel, as dotnet-dump does.
    /// The runtime starts createdump as its own child, so this needs no ptrace rights over a sibling process
    /// (Linux with Yama ptrace_scope 1) and works the same way on Windows and macOS.
    /// </summary>
    private static void TakeDump(int pid, string dumpPath, TimeSpan timeout)
    {
        var client = new DiagnosticsClient(pid);
        var write = Task.Run(() => client.WriteDump(DumpType.WithHeap, dumpPath, logDumpGeneration: false));
        try
        {
            if (!write.Wait(timeout))
            {
                throw new CorpusException("The runtime did not finish writing the dump in time.");
            }
        }
        catch (AggregateException ex) when (ex.InnerException is ServerErrorException or ServerNotAvailableException)
        {
            throw new CorpusException($"The runtime could not write the dump: {ex.InnerException.Message}");
        }

        if (!File.Exists(dumpPath))
        {
            throw new CorpusException("The runtime reported success but no dump file exists.");
        }
    }

    private static JsonObject Labels(Scenario scenario, string framework, JsonObject message, string dumpPath)
    {
        var facts = message["facts"]?.DeepClone().AsObject() ?? [];
        return new()
        {
            ["schemaVersion"] = SchemaVersion,
            ["case"] = null,
            ["scenario"] = new JsonObject
            {
                ["name"] = scenario.Name,
                ["title"] = scenario.Title,
                ["description"] = scenario.Description,
                ["problem"] = scenario.Problem,
            },
            ["expected"] = new JsonArray([.. scenario.Expected(facts).Select(e => e.ToJson())]),
            ["tolerated"] = new JsonArray([.. scenario.Tolerated(facts).Select(e => e.ToJson())]),
            ["dump"] = new JsonObject
            {
                ["file"] = Path.GetFileName(dumpPath),
                ["trigger"] = scenario.Trigger == DumpTrigger.Crash ? "crash" : "live",
                ["type"] = "heap",
                ["os"] = OSName(),
                ["architecture"] = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
            },
            ["runtime"] = new JsonObject
            {
                ["targetFramework"] = framework,
                ["version"] = message["runtimeVersion"]?.GetValue<string>(),
            },
            ["facts"] = facts,
            ["generator"] = new JsonObject
            {
                ["version"] = typeof(Generator).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            },
        };
    }

    /// <summary>Maps each target framework this tool was built for to its DumpMiner.Corpus.dll.</summary>
    private static Dictionary<string, string> AvailableFrameworks()
    {
        // Multi-targeted output sits in sibling folders: bin/<configuration>/<framework>/DumpMiner.Corpus.dll
        string self = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        string parent = Path.GetDirectoryName(self)!;
        string assemblyName = Path.GetFileName(typeof(Generator).Assembly.Location);
        return Directory.EnumerateDirectories(parent)
            .Select(d => (Framework: Path.GetFileName(d), Assembly: Path.Combine(d, assemblyName)))
            .Where(x => x.Framework.StartsWith("net", StringComparison.Ordinal) && File.Exists(x.Assembly))
            .ToDictionary(x => x.Framework, x => x.Assembly, StringComparer.Ordinal);
    }

    private static string DotnetHost()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } hostPath)
        {
            return hostPath;
        }

        string? processPath = Environment.ProcessPath;
        if (processPath is not null && Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            return processPath;
        }

        return OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
    }

    private static string OSName() =>
        OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";
}

/// <summary>A corpus case could not be generated.</summary>
internal sealed class CorpusException(string message) : Exception(message);
