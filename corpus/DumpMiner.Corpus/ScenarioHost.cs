// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

#if NETFRAMEWORK
using System.Diagnostics;
#endif
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DumpMiner.Corpus;

/// <summary>Runs one scenario inside a child process and talks to the generator over standard output.</summary>
internal static class ScenarioHost
{
    /// <summary>Line prefix for facts sent before a crash.</summary>
    public const string FactsMarker = "DUMPMINER-CORPUS-FACTS ";

    /// <summary>Line prefix sent once the state is ready to be dumped.</summary>
    public const string ReadyMarker = "DUMPMINER-CORPUS-READY ";

    /// <summary>
    /// Runs one scenario. The variables of this method are checked in every dump, so the JIT may not leave them out of the
    /// frame where a scenario turns tiered compilation off.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoOptimization)]
    public static int Run(string name)
    {
        var scenario = ScenarioCatalog.Find(name);
        if (scenario is null)
        {
            Console.Error.WriteLine($"Unknown scenario: {name}");
            return 2;
        }

        var context = new ScenarioContext(facts => Send(FactsMarker, Envelope(facts)));
        JsonObject facts = scenario.Arrange(context);
        if (scenario.OwnProgram is not null)
        {
            context.ReportFacts(facts);
            return 0;
        }

        Send(ReadyMarker, Envelope(facts));

        // Keep the state alive until the generator has taken the dump and kills this process.
        Thread.Sleep(Timeout.Infinite);
        return 0;
    }

    internal static JsonObject Envelope(JsonObject facts) => new()
    {
        ["pid"] = ProcessId(),
        ["runtimeVersion"] = RuntimeVersion(),
        ["architecture"] = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
        ["facts"] = facts.DeepClone(),
    };

#if NETFRAMEWORK
    private static int ProcessId()
    {
        using var self = Process.GetCurrentProcess();
        return self.Id;
    }

    /// <summary>The file version of mscorlib, such as 4.8.9363.0; <see cref="Environment.Version"/> is 4.0.30319.42000 on every 4.x release.</summary>
    private static string RuntimeVersion()
    {
        var file = FileVersionInfo.GetVersionInfo(typeof(object).Assembly.Location);
        return $"{file.FileMajorPart}.{file.FileMinorPart}.{file.FileBuildPart}.{file.FilePrivatePart}";
    }
#else
    private static int ProcessId() => Environment.ProcessId;

    private static string RuntimeVersion() => Environment.Version.ToString();
#endif

    internal static void Send(string marker, JsonObject payload)
    {
        Console.Out.WriteLine(marker + payload.ToJsonString(JsonSerializerOptions.Default));
        Console.Out.Flush();
    }
}
