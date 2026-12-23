// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

extern alias DebugBuild;
extern alias ReleaseBuild;

using System.Text.Json.Nodes;
using DumpMiner.CrashContract;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>How the crash programs are compiled, by the C# compiler and by the runtime.</summary>
internal sealed class CrashBuild
{
    private CrashBuild(string name, string title, string description)
    {
        Name = name;
        Title = title;
        Description = description;
    }

    /// <summary>A debug build: neither compiler optimizes.</summary>
    public static CrashBuild Debug { get; } = new("debug", "a debug build", "The programs are a debug build, whose native code is not optimized either.")
    {
        Programs = DebugBuild::DumpMiner.CrashPrograms.CrashProgramCatalog.Create,
    };

    /// <summary>A release build that has only just started: the runtime's quick, first version of each method.</summary>
    public static CrashBuild Release { get; } = new("release", "a release build", "The programs are a release build, whose methods the runtime has only compiled quickly so far.")
    {
        Programs = ReleaseBuild::DumpMiner.CrashPrograms.CrashProgramCatalog.Create,
    };

    /// <summary>A release build whose native code is optimized from the start.</summary>
    public static CrashBuild Optimized { get; } = new("optimized", "a release build, optimized at once", "The programs are a release build that runs without tiered compilation, so that each method is optimized the first time it runs.")
    {
        Programs = ReleaseBuild::DumpMiner.CrashPrograms.CrashProgramCatalog.Create,
        Environment = new Dictionary<string, string> { ["DOTNET_TieredCompilation"] = "0" },
    };

    /// <summary>A release build that has run for a while: optimized again with what the runtime learned from the runs.</summary>
    public static CrashBuild Hot { get; } = new("hot", "a release build that ran for a while", "The programs are a release build whose repaired versions ran many times first, so that the runtime has optimized the methods again with their profile.")
    {
        Programs = ReleaseBuild::DumpMiner.CrashPrograms.CrashProgramCatalog.Create,
        Environment = new Dictionary<string, string> { ["DOTNET_TC_CallCountingDelayMs"] = "0" },
        WarmsUp = true,
    };

    public string Name { get; }

    public string Title { get; }

    public string Description { get; }

    /// <summary>Makes the programs, new each time.</summary>
    public required Func<IReadOnlyList<CrashProgram>> Programs { get; init; }

    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

    /// <summary>Whether repaired programs run first, many times.</summary>
    public bool WarmsUp { get; init; }
}

/// <summary>What the labels say of each crash program, in <c>facts.crashes</c>.</summary>
internal static class CrashFacts
{
    public static JsonObject Of(CrashProgram program, int managedThreadId, string exceptionType)
    {
        CrashLabel label = program.Label;
        return exceptionType != label.Exception
            ? throw new InvalidOperationException($"{program.Name} threw {exceptionType}, not {label.Exception}.")
            : new()
            {
                ["program"] = program.Name,
                ["heldOut"] = program.HeldOut,
                ["thread"] = new JsonObject { ["name"] = program.Name, ["managedThreadId"] = managedThreadId },
                ["exceptionType"] = label.Exception,
                ["method"] = label.Method,
                ["inlinedInto"] = label.InlinedInto,
                ["value"] = Text(label.Value),
                ["sources"] = new JsonArray([.. label.Sources.Select(static s => (JsonNode)Source(s, withKey: true))]),
            };
    }

    /// <summary>One finding of <paramref name="problem"/> for the crashes of each exception type and method, which names their threads and the type.</summary>
    public static IReadOnlyList<ExpectedFinding> Findings(JsonObject facts, string problem) =>
    [
        .. from crash in facts["crashes"]!.AsArray()
           group Subject.Thread(crash!["thread"]!["managedThreadId"]!.GetValue<int>()) by (Type: crash["exceptionType"]!.GetValue<string>(), Method: crash["method"]!.GetValue<string>()) into threads
           select new ExpectedFinding(problem, [.. threads, Subject.Type(threads.Key.Type)]),
    ];

    private static JsonObject Source(ValueSource source, bool withKey)
    {
        JsonObject json = new() { ["kind"] = Text(source.Kind), ["name"] = source.Name };
        if (source.Method is { } method)
        {
            json["method"] = method;
        }

        if (withKey)
        {
            json["key"] = source.Key;
            json["orAs"] = new JsonArray([.. source.OrAs.Select(static s => (JsonNode)Source(s, withKey: false))]);
        }

        return json;
    }

    private static string Text<T>(T value)
        where T : struct, Enum => value.ToString().ToLowerInvariant();
}
