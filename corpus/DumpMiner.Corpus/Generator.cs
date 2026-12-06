// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.Versioning;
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
    public const string MiniDumpFileName = "dump.mini.dmp";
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
            error.WriteLine($"Framework {framework} is not built or cannot run here. Available: {string.Join(", ", available.Keys)}.");
            return 2;
        }

        output.Create();
        int failures = 0;
        HashSet<string> generated = new(StringComparer.Ordinal);
        foreach (string framework in selected)
        {
            var host = available[framework];
            HashSet<string> hosted;
            try
            {
                hosted = HostedScenarios(host, timeout);
            }
            catch (CorpusException ex)
            {
                failures++;
                error.WriteLine($"FAIL  {framework}: {ex.Message}");
                continue;
            }

            foreach (var scenario in scenarios)
            {
                string caseId = $"{scenario.Name}.{framework}";
                if (!hosted.Contains(scenario.Name))
                {
                    if (scenarioNames.Length > 0)
                    {
                        log.WriteLine($"skip  {caseId,-36} the {framework} build does not run it");
                    }

                    continue;
                }

                generated.Add(scenario.Name);
                var directory = new DirectoryInfo(Path.Combine(output.FullName, caseId));
                if (directory.Exists)
                {
                    directory.Delete(recursive: true);
                }

                directory.Create();
                var stopwatch = Stopwatch.StartNew();
                try
                {
                    var labels = Generate(scenario, framework, host, directory, heapGigabytes, timeout);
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

        // A scenario asked for by name that no build here runs, such as a Windows Forms one off Windows, is an error.
        foreach (string name in scenarioNames.Where(name => !generated.Contains(name)))
        {
            failures++;
            error.WriteLine($"FAIL  {name}: no build for {string.Join(", ", selected)} runs it here.");
        }

        return failures == 0 ? 0 : 1;
    }

    private static JsonObject Generate(
        Scenario scenario,
        string framework,
        HostBuild host,
        DirectoryInfo directory,
        double heapGigabytes,
        TimeSpan timeout)
    {
        string dumpPath = Path.Combine(directory.FullName, DumpFileName);
        var start = host.StartInfo();
        start.ArgumentList.Add("scenario");
        start.ArgumentList.Add(scenario.Name);
        Dictionary<string, string> variables = new(StringComparer.OrdinalIgnoreCase)
        {
            [LargeHeapScenario.HeapSizeVariable] = heapGigabytes.ToString(CultureInfo.InvariantCulture),
        };
        if (scenario.Trigger == DumpTrigger.Crash)
        {
            // Ask the runtime to write a dump (with heap) when the process crashes.
            variables["DOTNET_DbgEnableMiniDump"] = "1";
            variables["DOTNET_DbgMiniDumpType"] = "2";
            variables["DOTNET_DbgMiniDumpName"] = dumpPath;
        }

        foreach ((string name, string value) in scenario.ProcessEnvironment)
        {
            if (!variables.TryAdd(name, value))
            {
                throw new CorpusException($"Scenario {scenario.Name} sets {name}, which the generator sets itself.");
            }
        }

        foreach ((string name, string value) in variables)
        {
            start.Environment[name] = value;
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

            JsonObject? memory = null;
            if (scenario.Trigger == DumpTrigger.Live)
            {
                int pid = message["pid"]!.GetValue<int>();
                if (Environment.GetEnvironmentVariable("DUMPMINER_PROBE_HOOK") is { Length: > 0 } hook)
                {
                    using Process probe = Process.Start("bash", [hook, pid.ToString(System.Globalization.CultureInfo.InvariantCulture), dumpPath])!;
                    probe.WaitForExit();
                }

                JsonObject? before = ProcessMemory.Read(pid);
                if (host.NetFramework)
                {
                    WindowsDump.WriteFull(process, dumpPath);
                }
                else
                {
                    TakeDump(pid, DumpType.WithHeap, dumpPath, timeout);
                }

                memory = new JsonObject { ["before"] = before, ["after"] = ProcessMemory.Read(pid) };
                if (host.NetFramework)
                {
                    WindowsDump.WriteMini(process, Path.Combine(directory.FullName, MiniDumpFileName));
                }
                else
                {
                    TakeDump(pid, DumpType.Normal, Path.Combine(directory.FullName, MiniDumpFileName), timeout);
                }
            }

            return Labels(scenario, framework, message, dumpPath, host.NetFramework, memory);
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
    private static void TakeDump(int pid, DumpType type, string dumpPath, TimeSpan timeout)
    {
        var client = new DiagnosticsClient(pid);
        var write = Task.Run(() => client.WriteDump(type, dumpPath, logDumpGeneration: false));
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

    private static JsonObject Labels(Scenario scenario, string framework, JsonObject message, string dumpPath, bool netFramework, JsonObject? processMemory)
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
                ["type"] = netFramework ? "full" : "heap",
                ["os"] = OSName(),
                ["architecture"] = message["architecture"]?.GetValue<string>(),
                // A crash dump is written once, by the runtime, so a crash has no variants.
                ["variants"] = scenario.Trigger == DumpTrigger.Live
                    ? new JsonArray(new JsonObject { ["file"] = MiniDumpFileName, ["type"] = "mini" })
                    : new JsonArray(),

                // The operating system's memory counters for the process right before and after the main dump was
                // written; null for a crash dump, which the runtime writes as the process dies.
                ["processMemory"] = processMemory,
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

    /// <summary>Maps each target framework this tool was built for, and can run here, to its build.</summary>
    private static Dictionary<string, HostBuild> AvailableFrameworks()
    {
        // Multi-targeted output sits in sibling folders: bin/<configuration>/<framework>/DumpMiner.Corpus.dll
        string self = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        string parent = Path.GetDirectoryName(self)!;
        string assemblyName = Path.GetFileNameWithoutExtension(typeof(Generator).Assembly.Location);
        var builds = new Dictionary<string, HostBuild>(StringComparer.Ordinal);
        foreach (string directory in Directory.EnumerateDirectories(parent, "net*"))
        {
            if (directory.EndsWith("-windows", StringComparison.Ordinal) && !OperatingSystem.IsWindows())
            {
                continue;
            }

            string dll = Path.Combine(directory, assemblyName + ".dll");
            string exe = Path.Combine(directory, assemblyName + ".exe");
            if (File.Exists(dll))
            {
                builds[Path.GetFileName(directory)] = new HostBuild(dll, NetFramework: false);
            }
            else if (File.Exists(exe) && OperatingSystem.IsWindows())
            {
                // A .NET Framework build is an .exe with no .dll beside it.
                builds[Path.GetFileName(directory)] = new HostBuild(exe, NetFramework: true);
            }
        }

        return builds;
    }

    /// <summary>Names of the scenarios a build hosts, from its <c>hosted</c> command.</summary>
    private static HashSet<string> HostedScenarios(HostBuild host, TimeSpan timeout)
    {
        var start = host.StartInfo();
        start.ArgumentList.Add("hosted");
        using var process = Process.Start(start) ?? throw new CorpusException($"Could not start {host.AssemblyPath}.");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(timeout))
        {
            process.Kill();
            throw new CorpusException($"{host.AssemblyPath} did not list its scenarios within {timeout.TotalSeconds:F0} s.");
        }

        if (process.ExitCode != 0)
        {
            throw new CorpusException($"{host.AssemblyPath} could not list its scenarios: {errors.Result}");
        }

        return [.. output.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
    }

    private static string OSName() =>
        OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";
}

/// <summary>One build of this tool: a .NET assembly that runs under the dotnet host, or a .NET Framework executable.</summary>
/// <param name="AssemblyPath">The .NET assembly or the .NET Framework executable.</param>
/// <param name="NetFramework">Whether this is the .NET Framework build, which is only used on Windows.</param>
internal sealed record HostBuild(string AssemblyPath, [property: SupportedOSPlatformGuard("windows")] bool NetFramework)
{
    public ProcessStartInfo StartInfo()
    {
        var start = new ProcessStartInfo(NetFramework ? AssemblyPath : DotnetHost())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        if (!NetFramework)
        {
            start.ArgumentList.Add(AssemblyPath);
        }

        return start;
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
}

/// <summary>A corpus case could not be generated.</summary>
internal sealed class CorpusException(string message) : Exception(message);
