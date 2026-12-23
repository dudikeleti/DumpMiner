// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

extern alias DebugBuild;
extern alias ReleaseBuild;

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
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
        Comparisons = DebugBuild::DumpMiner.CrashPrograms.CrashProgramCatalog.CreateCompared,
        Shapes = DebugBuild::DumpMiner.CrashPrograms.CrashShapeCatalog.Create,
    };

    /// <summary>A release build that has only just started: the runtime's quick, first version of each method.</summary>
    public static CrashBuild Release { get; } = new("release", "a release build", "The programs are a release build, whose methods the runtime has only compiled quickly so far.")
    {
        Programs = ReleaseBuild::DumpMiner.CrashPrograms.CrashProgramCatalog.Create,
        Comparisons = ReleaseBuild::DumpMiner.CrashPrograms.CrashProgramCatalog.CreateCompared,
        Shapes = ReleaseBuild::DumpMiner.CrashPrograms.CrashShapeCatalog.Create,
    };

    /// <summary>A release build whose native code is optimized from the start.</summary>
    public static CrashBuild Optimized { get; } = new("optimized", "a release build, optimized at once", "The programs are a release build that runs without tiered compilation, so that each method is optimized the first time it runs.")
    {
        Programs = ReleaseBuild::DumpMiner.CrashPrograms.CrashProgramCatalog.Create,
        Comparisons = ReleaseBuild::DumpMiner.CrashPrograms.CrashProgramCatalog.CreateCompared,
        Shapes = ReleaseBuild::DumpMiner.CrashPrograms.CrashShapeCatalog.Create,
        Environment = new Dictionary<string, string> { ["DOTNET_TieredCompilation"] = "0" },
    };

    /// <summary>A release build that has run for a while: optimized again with what the runtime learned from the runs.</summary>
    public static CrashBuild Hot { get; } = new("hot", "a release build that ran for a while", "The programs are a release build whose repaired versions ran many times first, so that the runtime has optimized the methods again with their profile.")
    {
        Programs = ReleaseBuild::DumpMiner.CrashPrograms.CrashProgramCatalog.Create,
        Comparisons = ReleaseBuild::DumpMiner.CrashPrograms.CrashProgramCatalog.CreateCompared,
        Shapes = ReleaseBuild::DumpMiner.CrashPrograms.CrashShapeCatalog.Create,
        Environment = new Dictionary<string, string> { ["DOTNET_TC_CallCountingDelayMs"] = "0" },
        WarmsUp = true,
    };

    public string Name { get; }

    public string Title { get; }

    public string Description { get; }

    /// <summary>Makes the programs, new each time.</summary>
    public required Func<IReadOnlyList<CrashProgram>> Programs { get; init; }

    /// <summary>Makes the programs whose crashing object is one of many, new each time.</summary>
    public required Func<IReadOnlyList<CrashProgram>> Comparisons { get; init; }

    /// <summary>The crash shapes.</summary>
    public required Func<IReadOnlyList<CrashShape>> Shapes { get; init; }

    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

    /// <summary>Whether the code runs first, many times.</summary>
    public bool WarmsUp { get; init; }
}

/// <summary>What the labels say of each crash program or shape, in <c>facts.crashes</c>.</summary>
internal static class CrashFacts
{
    // The library whose frames an analysis does not blame for an exception.
    private const string CoreLibrary = "System.Private.CoreLib";

    private static readonly ConcurrentDictionary<Assembly, FieldGetters> Getters = new();

    public static JsonObject Of(CrashProgram program, int managedThreadId, string exceptionType)
    {
        JsonObject crash = Crash(program.Name, program.HeldOut, managedThreadId, exceptionType, program.Label, program.GetType().Assembly);
        if (program is ComparedProgram compared)
        {
            crash["comparison"] = ComparisonFacts.Of(compared);
        }

        return crash;
    }

    /// <summary>A shape's method is the one that threw, by the runtime's own stack trace.</summary>
    public static JsonObject Of(CrashShape shape, int managedThreadId, Exception exception)
    {
        List<DiagnosticMethodInfo> frames = [.. new StackTrace(exception).GetFrames().Select(static f => DiagnosticMethodInfo.Create(f)).OfType<DiagnosticMethodInfo>()];
        DiagnosticMethodInfo thrower = frames.Find(static f => new AssemblyName(f.DeclaringAssemblyName).Name != CoreLibrary) ?? frames[0];
        CrashLabel label = new(shape.Exception, $"{thrower.DeclaringTypeName}.{thrower.Name}", shape.Value, shape.Sources);
        JsonObject crash = Crash(shape.Name, heldOut: false, managedThreadId, exception.GetType().FullName!, label, shape.Run.Method.Module.Assembly);
        crash["expression"] = shape.Expression;
        return crash;
    }

    /// <summary>One finding of <paramref name="problem"/> for the crashes of each exception type and method, which names their threads and the type.</summary>
    public static IReadOnlyList<ExpectedFinding> Findings(JsonObject facts, string problem) =>
    [
        .. from crash in facts["crashes"]!.AsArray()
           group Subject.Thread(crash!["thread"]!["managedThreadId"]!.GetValue<int>()) by (Type: crash["exceptionType"]!.GetValue<string>(), Method: crash["method"]!.GetValue<string>()) into threads
           select new ExpectedFinding(problem, [.. threads, Subject.Type(threads.Key.Type)]),
    ];

    private static JsonObject Crash(string name, bool heldOut, int managedThreadId, string exceptionType, CrashLabel label, Assembly build) => exceptionType != label.Exception
        ? throw new InvalidOperationException($"{name} threw {exceptionType}, not {label.Exception}.")
        : new()
        {
            ["program"] = name,
            ["heldOut"] = heldOut,
            ["thread"] = new JsonObject { ["name"] = name, ["managedThreadId"] = managedThreadId },
            ["exceptionType"] = label.Exception,
            ["method"] = label.Method,
            ["inlinedInto"] = label.InlinedInto,
            ["value"] = Text(label.Value),
            ["sources"] = new JsonArray([.. label.Sources.Select(s => (JsonNode)Source(s, build))]),
        };

    /// <param name="source">The place.</param>
    /// <param name="build">The programs, for a place of the label; null for another name of one.</param>
    private static JsonObject Source(ValueSource source, Assembly? build)
    {
        JsonObject json = new() { ["kind"] = Text(source.Kind), ["name"] = source.Name };
        if (source.Method is { } method)
        {
            json["method"] = method;
        }

        if (build is not null)
        {
            json["key"] = source.Key;
            json["orAs"] = new JsonArray([.. source.OrAs.Select(static s => (JsonNode)Source(s, build: null))]);
            if (source.Kind is SourceKind.Field or SourceKind.Static)
            {
                json["readBy"] = new JsonArray([.. Getters.GetOrAdd(build, static b => new FieldGetters(b)).Of(source.Name)]);
            }
        }

        return json;
    }

    private static string Text<T>(T value)
        where T : struct, Enum => value.ToString().ToLowerInvariant();
}
