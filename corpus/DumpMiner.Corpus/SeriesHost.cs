// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;

namespace DumpMiner.Corpus;

/// <summary>
/// Runs one series inside a child process. After each step it sends the ready line and waits for
/// <see cref="NextCommand"/> on standard input, which the generator writes once it has dumped the process.
/// </summary>
internal static class SeriesHost
{
    /// <summary>The line the generator writes to let the series run its next step.</summary>
    public const string NextCommand = "next";

    public static int Run(string name)
    {
        var series = SeriesCatalog.Find(name);
        if (series is null)
        {
            Console.Error.WriteLine($"Unknown series: {name}");
            return 2;
        }

        for (int step = 1; step <= series.Steps; step++)
        {
            if (!Ready(series.Step(step)))
            {
                return 1;
            }
        }

        return series.HasFix && !Ready(series.Fix()) ? 1 : 0;
    }

    private static bool Ready(JsonObject facts)
    {
        ScenarioHost.Send(ScenarioHost.ReadyMarker, ScenarioHost.Envelope(facts));
        string? command = Console.In.ReadLine();
        if (command == NextCommand)
        {
            return true;
        }

        Console.Error.WriteLine($"Expected '{NextCommand}' from the generator, got {(command is null ? "the end of input" : $"'{command}'")}.");
        return false;
    }
}
