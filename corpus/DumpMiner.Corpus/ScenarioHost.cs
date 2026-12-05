// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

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
        Send(ReadyMarker, Envelope(facts));

        // Keep the state alive until the generator has taken the dump and kills this process.
        Thread.Sleep(Timeout.Infinite);
        return 0;
    }

    private static JsonObject Envelope(JsonObject facts) => new()
    {
        ["pid"] = Environment.ProcessId,
        ["runtimeVersion"] = Environment.Version.ToString(),
        ["facts"] = facts.DeepClone(),
    };

    private static void Send(string marker, JsonObject payload)
    {
        Console.Out.WriteLine(marker + payload.ToJsonString(JsonSerializerOptions.Default));
        Console.Out.Flush();
    }
}
