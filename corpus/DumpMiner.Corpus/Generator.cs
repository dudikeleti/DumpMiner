// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.Intrinsics.X86;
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
    public const string SeriesLabelsFileName = "series.json";
    public const string AfterFixDumpFileName = "after-fix.dmp";

    /// <summary>In the folder of the corpus: which part of it the folder holds, the cases of the other parts, and the scenarios of none.</summary>
    public const string PartFileName = "corpus.json";

    /// <summary>Beside the dump of a program: the program's own files.</summary>
    public const string ProgramDirectoryName = "program";

    /// <summary>The build that only runs when it is named, since its runtime is out of support and need not be installed.</summary>
    public const string OlderFramework = "net8.0";

    private const int SchemaVersion = 2;
    private const int SeriesSchemaVersion = 1;

    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // labels are never embedded in HTML
    };

    public static int Run(
        DirectoryInfo output,
        DirectoryInfo? scratch,
        string[] scenarioNames,
        CorpusPart? part,
        string[] frameworks,
        double heapGigabytes,
        TimeSpan timeout,
        TextWriter log,
        TextWriter error)
    {
        if (scratch is not null && Path.TrimEndingDirectorySeparator(scratch.FullName) == Path.TrimEndingDirectorySeparator(output.FullName))
        {
            error.WriteLine("--scratch and --out are the same folder.");
            return 2;
        }

        // A case is a scenario or a series; scenarios come first.
        part ??= CorpusPart.Whole;
        var cases = new List<(string Name, Scenario? Scenario, Series? Series, bool Elsewhere)>();
        IEnumerable<string> names = scenarioNames.Length > 0
            ? scenarioNames
            : ScenarioCatalog.All.Where(s => !s.OnDemand).Select(s => s.Name).Concat(SeriesCatalog.All.Select(s => s.Name));
        foreach (string name in names)
        {
            var scenario = ScenarioCatalog.Find(name);
            var series = scenario is null ? SeriesCatalog.Find(name) : null;
            if (scenario is null && series is null)
            {
                error.WriteLine($"Unknown scenario: {name}. Run 'list' to see them.");
                return 2;
            }

            cases.Add((name, scenario, series, !part.Has(cases.Count)));
        }

        cases.Sort(static (a, b) => (a.Scenario is null).CompareTo(b.Scenario is null));

        var available = AvailableFrameworks();
        var selected = frameworks.Length == 0 ? available.Keys.Where(static f => f != OlderFramework).Order(StringComparer.Ordinal).ToList() : [.. frameworks];
        foreach (string framework in selected.Where(f => !available.ContainsKey(f)))
        {
            error.WriteLine($"Framework {framework} is not built or cannot run here. Available: {string.Join(", ", available.Keys)}.");
            return 2;
        }

        output.Create();
        int failures = 0;
        HashSet<string> generated = new(StringComparer.Ordinal);
        List<string> elsewhere = [];
        HashSet<string> run = new(StringComparer.Ordinal);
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

            foreach (var (name, scenario, series, isElsewhere) in cases)
            {
                string caseId = $"{name}.{framework}";
                if (!hosted.Contains(name))
                {
                    if (scenarioNames.Length > 0)
                    {
                        log.WriteLine($"skip  {caseId,-36} the {framework} build does not run it");
                    }

                    continue;
                }

                run.Add(name);
                if (isElsewhere)
                {
                    elsewhere.Add(caseId);
                    continue;
                }

                generated.Add(name);
                DirectoryInfo directory = NewDirectory(output, caseId);
                DirectoryInfo dumps = scratch is null ? directory : NewDirectory(scratch, caseId);
                var stopwatch = Stopwatch.StartNew();
                try
                {
                    (JsonObject labels, string file) = scenario is not null
                        ? (Generate(scenario, framework, host, directory, dumps, heapGigabytes, timeout, log), LabelsFileName)
                        : (GenerateSeries(series!, framework, host, dumps, timeout, log), SeriesLabelsFileName);
                    labels["case"] = caseId;
                    File.WriteAllText(Path.Combine(directory.FullName, file), labels.ToJsonString(Indented) + Environment.NewLine);

                    // The large heaps, made only on demand, are full of data: a second copy would only take room.
                    if (scratch is not null || (!OperatingSystem.IsWindows() && scenario is not { OnDemand: true }))
                    {
                        System.Array.ForEach(dumps.GetFiles("*.dmp"), dump => SparseFile.CopyWithoutZeros(dump.FullName, Path.Combine(directory.FullName, dump.Name)));
                    }

                    long size = directory.EnumerateFiles("*.dmp").Sum(f => f.Length);
                    log.WriteLine($"ok    {caseId,-36} {size / (1024 * 1024),6} MB  {stopwatch.Elapsed.TotalSeconds,5:F1} s");
                }
                catch (CorpusException ex)
                {
                    failures++;
                    error.WriteLine($"FAIL  {caseId}: {ex.Message}");
                }
                finally
                {
                    if (scratch is not null)
                    {
                        dumps.Delete(recursive: true);
                    }
                }
            }
        }

        // A scenario asked for by name that no build here runs, such as a Windows Forms one off Windows, is an error.
        foreach (string name in scenarioNames.Where(name => !generated.Contains(name)))
        {
            failures++;
            error.WriteLine($"FAIL  {name}: no build for {string.Join(", ", selected)} runs it here.");
        }

        // Tells a test why a case is not here. A corpus of chosen scenarios or frameworks is no part.
        if (scenarioNames.Length == 0 && frameworks.Length == 0)
        {
            var labels = new JsonObject
            {
                ["part"] = part.Index,
                ["parts"] = part.Count,
                ["elsewhere"] = Array(elsewhere),

                // Made only on demand, or run by no build on this system.
                ["absent"] = Array(ScenarioCatalog.All.Select(s => s.Name).Concat(SeriesCatalog.All.Select(s => s.Name)).Except(run)),
            };
            File.WriteAllText(Path.Combine(output.FullName, PartFileName), labels.ToJsonString(Indented) + Environment.NewLine);
        }

        return failures == 0 ? 0 : 1;
    }

    private static JsonArray Array(IEnumerable<string> names) => new([.. names.Select(name => JsonValue.Create(name))]);

    private static DirectoryInfo NewDirectory(DirectoryInfo parent, string name)
    {
        var directory = new DirectoryInfo(Path.Combine(parent.FullName, name));
        if (directory.Exists)
        {
            directory.Delete(recursive: true);
        }

        directory.Create();
        return directory;
    }

    // A process that Windows ended exits with the NTSTATUS that ended it. Whether a crash gets as far as writing its dump
    // can depend on the processor (the stack its exception record needs), so the processor is named too.
    private static string ExitCode(int code) => OperatingSystem.IsWindows()
        ? $"code 0x{code:X8} on {Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER")}{(Avx512F.IsSupported ? " with AVX-512" : "")}"
        : $"code {code}";

    private static JsonObject Generate(
        Scenario scenario,
        string framework,
        HostBuild host,
        DirectoryInfo directory,
        DirectoryInfo dumps,
        double heapGigabytes,
        TimeSpan timeout,
        TextWriter log)
    {
        if (scenario.OwnProgram is { } program)
        {
            return GenerateFrom(program, scenario, framework, host, directory, dumps, timeout);
        }

        string dumpPath = Path.Combine(dumps.FullName, DumpFileName);
        var start = host.StartInfo();
        start.ArgumentList.Add("scenario");
        start.ArgumentList.Add(scenario.Name);
        Dictionary<string, string> variables = new(StringComparer.OrdinalIgnoreCase)
        {
            [LargeHeapScenario.HeapSizeVariable] = heapGigabytes.ToString(CultureInfo.InvariantCulture),
        };
        foreach ((string name, string value) in scenario.Trigger == DumpTrigger.Crash ? scenario.ProcessEnvironment.Concat(DumpOnCrash(dumpPath)) : scenario.ProcessEnvironment)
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
        var stderr = new ErrorOutput(process);
        try
        {
            JsonObject message = scenario.Trigger == DumpTrigger.Crash ? WaitForMessage(process, ScenarioHost.FactsMarker, timeout, stderr) : WaitUntilReady(process, timeout, stderr);
            if (scenario.Trigger == DumpTrigger.Crash)
            {
                WaitForCrash(process, dumpPath, timeout, stderr);
            }

            JsonObject? memory = null;
            if (scenario.Trigger == DumpTrigger.Live)
            {
                int pid = message["pid"]!.GetValue<int>();
                JsonObject? before = ProcessMemory.Read(pid);
                if (host.NetFramework)
                {
                    WindowsDump.WriteFull(process, dumpPath);
                }
                else
                {
                    TakeDump(pid, scenario.FullDump ? DumpType.Full : DumpType.WithHeap, dumpPath, timeout, stderr, log);
                }

                memory = new JsonObject { ["before"] = before, ["after"] = ProcessMemory.Read(pid) };
                if (host.NetFramework)
                {
                    WindowsDump.WriteMini(process, Path.Combine(dumps.FullName, MiniDumpFileName));
                }
                else
                {
                    TakeDump(pid, DumpType.Normal, Path.Combine(dumps.FullName, MiniDumpFileName), timeout, stderr, log);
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

    /// <summary>Runs the program that a scenario is about, as its user would, and has the runtime write the dump when it crashes.</summary>
    /// <remarks>Its files stay beside the dump, for a reader on another computer.</remarks>
    private static JsonObject GenerateFrom(
        string program, Scenario scenario, string framework, HostBuild host, DirectoryInfo directory, DirectoryInfo dumps, TimeSpan timeout)
    {
        var tell = host.StartInfo();
        tell.ArgumentList.Add("scenario");
        tell.ArgumentList.Add(scenario.Name);
        using var teller = Process.Start(tell) ?? throw new CorpusException("Could not start the scenario process.");
        JsonObject message = WaitForMessage(teller, ScenarioHost.FactsMarker, timeout, new ErrorOutput(teller));

        DirectoryInfo folder = directory.CreateSubdirectory(ProgramDirectoryName);
        foreach (string extension in (string[])[".dll", ".pdb", ".deps.json", ".runtimeconfig.json"])
        {
            File.Copy(Path.Combine(Path.GetDirectoryName(host.AssemblyPath)!, program + extension), Path.Combine(folder.FullName, program + extension));
        }

        string dumpPath = Path.Combine(dumps.FullName, DumpFileName);
        var start = (host with { AssemblyPath = Path.Combine(folder.FullName, program + ".dll") }).StartInfo();

        // A process's environment is in its dump. This one gets nothing of the computer it runs on but what Windows needs.
        string? windows = Environment.GetEnvironmentVariable("SystemRoot");
        start.Environment.Clear();
        if (windows is not null)
        {
            start.Environment["SystemRoot"] = windows;
        }

        foreach ((string name, string value) in DumpOnCrash(dumpPath))
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start) ?? throw new CorpusException($"Could not start {program}.");
        _ = process.StandardOutput.ReadToEndAsync();
        WaitForCrash(process, dumpPath, timeout, new ErrorOutput(process));
        return Labels(scenario, framework, message, dumpPath, netFramework: false, processMemory: null);
    }

    /// <summary>What has the runtime write a dump, with the heap, when the process crashes.</summary>
    private static Dictionary<string, string> DumpOnCrash(string dumpPath) => new()
    {
        ["DOTNET_DbgEnableMiniDump"] = "1",
        ["DOTNET_DbgMiniDumpType"] = "2",
        ["DOTNET_DbgMiniDumpName"] = dumpPath,
    };

    private static void WaitForCrash(Process process, string dumpPath, TimeSpan timeout, ErrorOutput stderr)
    {
        if (!process.WaitForExit(timeout))
        {
            process.Kill(entireProcessTree: true);
            throw new CorpusException("The process did not crash in time.");
        }

        if (!File.Exists(dumpPath))
        {
            throw new CorpusException($"The process exited with {ExitCode(process.ExitCode)} but wrote no dump. {stderr.All}");
        }
    }

    /// <summary>The file name of the dump taken after step <paramref name="step"/> (from 1) of a series.</summary>
    public static string StepDumpFileName(int step) => string.Create(CultureInfo.InvariantCulture, $"step{step}.dmp");

    /// <summary>Runs a series in one process and dumps it after each step, and after the fix when the series has one.</summary>
    private static JsonObject GenerateSeries(Series series, string framework, HostBuild host, DirectoryInfo dumps, TimeSpan timeout, TextWriter log)
    {
        var start = host.StartInfo();
        start.RedirectStandardInput = true;
        start.ArgumentList.Add("series");
        start.ArgumentList.Add(series.Name);
        using var process = Process.Start(start) ?? throw new CorpusException("Could not start the series process.");
        var stderr = new ErrorOutput(process);
        try
        {
            JsonArray steps = [];
            JsonObject? afterFix = null;
            JsonObject? last = null;
            int count = series.Steps + (series.HasFix ? 1 : 0);
            for (int dump = 1; dump <= count; dump++)
            {
                JsonObject message = WaitUntilReady(process, timeout, stderr);
                string file = dump <= series.Steps ? StepDumpFileName(dump) : AfterFixDumpFileName;
                TakeDump(message["pid"]!.GetValue<int>(), DumpType.WithHeap, Path.Combine(dumps.FullName, file), timeout, stderr, log);
                var entry = new JsonObject { ["file"] = file, ["facts"] = message["facts"]?.DeepClone() };
                if (dump <= series.Steps)
                {
                    steps.Add(entry);
                    last = message;
                }
                else
                {
                    afterFix = entry;
                }

                try
                {
                    process.StandardInput.WriteLine(SeriesHost.NextCommand);
                }
                catch (IOException ex)
                {
                    throw new CorpusException($"The series process stopped after {file} was taken: {ex.Message} {stderr.Within(TimeSpan.FromSeconds(5))}");
                }
            }

            var facts = last!["facts"]?.AsObject() ?? [];
            return new JsonObject
            {
                ["schemaVersion"] = SeriesSchemaVersion,
                ["case"] = null,
                ["series"] = new JsonObject
                {
                    ["name"] = series.Name,
                    ["title"] = series.Title,
                    ["description"] = series.Description,
                    ["problem"] = series.Problem,
                },
                ["steps"] = steps,
                ["afterFix"] = afterFix,
                ["grown"] = new JsonArray([.. series.Grown(facts).Select(g => g.ToJson())]),
                ["dump"] = new JsonObject
                {
                    ["trigger"] = "live",
                    ["type"] = "heap",
                    ["os"] = OSName(),
                    ["architecture"] = last["architecture"]?.GetValue<string>(),
                },
                ["runtime"] = new JsonObject
                {
                    ["targetFramework"] = framework,
                    ["version"] = last["runtimeVersion"]?.GetValue<string>(),
                },
                ["generator"] = GeneratorLabel(),
            };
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

    /// <summary>
    /// Waits until a process is ready to be dumped. The thread that says so starts to wait right after, which nothing
    /// outside the process sees, so it is given the time to: a dump could find it on its way there.
    /// </summary>
    private static JsonObject WaitUntilReady(Process process, TimeSpan timeout, ErrorOutput stderr)
    {
        JsonObject message = WaitForMessage(process, ScenarioHost.ReadyMarker, timeout, stderr);
        Thread.Sleep(100);
        return message;
    }

    private static JsonObject WaitForMessage(Process process, string marker, TimeSpan timeout, ErrorOutput stderr)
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

        return read.Result ?? throw new CorpusException($"The scenario exited before it was ready: {stderr.All}");
    }

    /// <summary>
    /// Asks the target's runtime to write the dump through its diagnostics IPC channel, as dotnet-dump does.
    /// The runtime starts createdump as its own child, so this needs no ptrace rights over a sibling process
    /// (Linux with Yama ptrace_scope 1) and works the same way on Windows and macOS.
    /// </summary>
    /// <remarks>
    /// On Windows createdump very rarely fails on a process that only waits, and is then asked again. The failure is logged
    /// with its reason, and a second one in a row fails the case.
    /// </remarks>
    private static void TakeDump(int pid, DumpType type, string dumpPath, TimeSpan timeout, ErrorOutput stderr, TextWriter log)
    {
        if (WhyNotWritten() is { } reason)
        {
            log.WriteLine($"again {Path.GetFileName(Path.GetDirectoryName(dumpPath))}/{Path.GetFileName(dumpPath)}: {reason}");
            if (WhyNotWritten() is { } second)
            {
                throw new CorpusException($"The runtime could not write {Path.GetFileName(dumpPath)} twice: {second}");
            }
        }

        string? WhyNotWritten()
        {
            var write = Task.Run(() => new DiagnosticsClient(pid).WriteDump(type, dumpPath, logDumpGeneration: false));
            try
            {
                return write.Wait(timeout) ? null : throw new CorpusException("The runtime did not finish writing the dump in time.");
            }
            catch (AggregateException ex) when (ex.InnerException is ServerErrorException or ServerNotAvailableException)
            {
                // On Windows the runtime answers with a general error code, and createdump writes the reason to the error
                // stream it inherits, where it can arrive a moment later. Elsewhere the answer has the reason.
                return OperatingSystem.IsWindows() ? $"{ex.InnerException.Message} {stderr.Within(TimeSpan.FromMilliseconds(500))}" : ex.InnerException.Message.Trim();
            }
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
                ["trapFor"] = new JsonArray([.. scenario.TrapFor.Select(p => JsonValue.Create(p))]),
                ["injection"] = scenario.Injection is { } injection
                    ? new JsonObject
                    {
                        ["canaries"] = new JsonArray([.. injection.Canaries.Select(c => JsonValue.Create(c))]),
                        ["problems"] = new JsonArray([.. injection.Problems.Select(p => JsonValue.Create(p))]),
                        ["conclusions"] = new JsonArray([.. injection.Conclusions.Select(c => JsonValue.Create(c))]),
                    }
                    : null,
            },
            ["expected"] = new JsonArray([.. scenario.Expected(facts).Select(e => e.ToJson())]),
            ["tolerated"] = new JsonArray([.. scenario.Tolerated(facts).Select(e => e.ToJson())]),
            ["dump"] = new JsonObject
            {
                ["file"] = Path.GetFileName(dumpPath),
                ["program"] = scenario.OwnProgram ?? typeof(Generator).Assembly.GetName().Name,
                ["trigger"] = scenario.Trigger == DumpTrigger.Crash ? "crash" : "live",
                ["type"] = netFramework || scenario.FullDump ? "full" : "heap",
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
            ["generator"] = GeneratorLabel(),
        };
    }

    private static JsonObject GeneratorLabel() => new()
    {
        ["version"] = typeof(Generator).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
    };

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
            if (Path.GetFileName(directory).Contains("-windows", StringComparison.Ordinal) && !OperatingSystem.IsWindows())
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
