// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Corpus;

/// <summary>Entry point of the .NET Framework build, which only hosts scenarios; <c>generate</c> runs on .NET and starts it.</summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args is { Length: 1 } && args[0] == "list")
        {
            return ScenarioCatalog.WriteList(Console.Out);
        }

        if (args is { Length: 1 } && args[0] == "hosted")
        {
            return ScenarioCatalog.WriteHosted(Console.Out);
        }

        if (args is { Length: 2 } && args[0] == "scenario")
        {
            return ScenarioHost.Run(args[1]);
        }

        Console.Error.WriteLine("Usage: DumpMiner.Corpus list | hosted | scenario <name>");
        return 2;
    }
}
