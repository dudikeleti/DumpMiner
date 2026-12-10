// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using DumpMiner.Analysis;

namespace DumpMiner.AI;

/// <summary>
/// What to capture when a dump cannot decide a question. A model picks recipes by ID; the commands are DumpMiner's own,
/// so a model never writes a command for a person to run.
/// </summary>
internal static class CaptureCatalog
{
    private static readonly Recipe[] All =
    [
        new("full-dump", "A dump that includes the managed heap and the module images", "the dump lacks the heap or memory that the question needs",
            [("any", "dotnet-dump collect -p <pid> --type Full")]),
        new("second-dump", "A second dump of the same process later, to compare with the first", "one dump cannot tell growth from a large but steady amount",
            [("any", "dotnet-dump collect -p <pid> --type Full"), ("any", "dumpminer diff <first dump> <second dump>")]),
        new("thread-time-trace", "A trace of what the threads do over time, running and waiting", "a dump shows one moment, not where time goes",
            [("any", "dotnet-trace collect -p <pid> --profile dotnet-common,dotnet-sampled-thread-time --duration 00:00:00:30")]),
        new("runtime-counters", "The runtime's counters over time: GC, thread pool, exceptions, memory", "a trend matters more than one moment",
            [("any", "dotnet-counters monitor -p <pid> --counters System.Runtime")]),
        new("dump-on-crash", "A full dump written by the runtime when the process crashes", "the process ends before a dump can be taken by hand",
            [("linux", "export DOTNET_DbgEnableMiniDump=1 DOTNET_DbgMiniDumpType=4 DOTNET_DbgMiniDumpName=<directory>/app.%p.dmp"),
             ("macos", "export DOTNET_DbgEnableMiniDump=1 DOTNET_DbgMiniDumpType=4 DOTNET_DbgMiniDumpName=<directory>/app.%p.dmp"),
             ("windows", "set DOTNET_DbgEnableMiniDump=1 & set DOTNET_DbgMiniDumpType=4 & set DOTNET_DbgMiniDumpName=<directory>\\app.%p.dmp")]),
    ];

    private static readonly FrozenDictionary<string, Recipe> ById = All.ToFrozenDictionary(r => r.Id, StringComparer.Ordinal);

    /// <summary>The recipe IDs, in catalog order.</summary>
    public static IReadOnlyList<string> Ids { get; } = [.. All.Select(r => r.Id)];

    /// <summary>One line per recipe, for the model: ID, what it captures and when it helps.</summary>
    public static string Describe() => string.Join('\n', All.Select(r => $"- {r.Id}: {r.Title}; when {r.When}."));

    /// <summary>The recipe <paramref name="id"/> with the model's reason; null for an ID not in the catalog.</summary>
    public static CaptureRecipe? Create(string id, string reason) => ById.TryGetValue(id, out Recipe? recipe)
        ? new CaptureRecipe
        {
            Id = recipe.Id,
            Title = recipe.Title,
            Reason = reason,
            Commands = [.. recipe.Commands.Select(c => new CaptureCommand { Platform = c.Platform, Command = c.Command })],
        }
        : null;

    private sealed record Recipe(string Id, string Title, string When, (string Platform, string Command)[] Commands);
}
