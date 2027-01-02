// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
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
    public static CrashBuild Debug { get; } = new("debug", "a debug build", "The programs are a debug build, whose native code is not optimized either.");

    /// <summary>A release build that has only just started: the runtime's quick, first version of each method.</summary>
    public static CrashBuild Release { get; } = new("release", "a release build", "The programs are a release build, whose methods the runtime has only compiled quickly so far.");

    /// <summary>A release build whose native code is optimized from the start.</summary>
    public static CrashBuild Optimized { get; } = new("optimized", "a release build, optimized at once", "The programs are a release build that runs without tiered compilation, so that each method is optimized the first time it runs.")
    {
        Environment = new Dictionary<string, string> { ["DOTNET_TieredCompilation"] = "0" },
    };

    /// <summary>A release build that has run for a while: optimized again with what the runtime learned from the runs.</summary>
    public static CrashBuild Hot { get; } = new("hot", "a release build that ran for a while", "The programs are a release build whose repaired versions ran many times first, so that the runtime has optimized the methods again with their profile.")
    {
        Environment = new Dictionary<string, string> { ["DOTNET_TC_CallCountingDelayMs"] = "0" },
        WarmsUp = true,
    };

    public string Name { get; }

    public string Title { get; }

    public string Description { get; }

    /// <summary>The programs and the shapes, loaded only when asked for: the dumps of the other scenarios do not hold them.</summary>
    public CrashCatalog Catalog => this == Debug ? CrashCatalog.Debug : CrashCatalog.Release;

    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

    /// <summary>Whether the code runs first, many times.</summary>
    public bool WarmsUp { get; init; }
}

/// <summary>What the labels say of each crash program or shape, in <c>facts.crashes</c>.</summary>
internal static class CrashFacts
{
    // The library whose frames an analysis does not blame for an exception.
    private const string CoreLibrary = "System.Private.CoreLib";

    /// <summary>The problem category of a comparison with other objects.</summary>
    public const string MissingValueProblem = "missing-value";

    /// <summary>
    /// Whether an analysis always tells which value was null at a crash. It reads the registers of x64 only, so elsewhere
    /// it sometimes cannot.
    /// </summary>
    public static bool ValueIsNamed => RuntimeInformation.ProcessArchitecture == Architecture.X64;

    private static readonly ConcurrentDictionary<Assembly, FieldGetters> Getters = new();

    public static JsonObject Of(CrashProgram program, int managedThreadId, string exceptionType)
    {
        JsonObject crash = Crash(program.Name, program.HeldOut, managedThreadId, exceptionType, program.Label, program.Code);
        if (program is ComparedProgram compared)
        {
            crash["comparison"] = ComparisonFacts.Of(compared);
        }

        return crash;
    }

    /// <summary>A shape's method is the one that threw, by the runtime's own stack trace.</summary>
    public static JsonObject Of(CrashShape shape, int managedThreadId, Exception exception)
    {
        List<MethodBase> frames = [.. new StackTrace(exception).GetFrames().Select(static f => f.GetMethod()).OfType<MethodBase>()];
        MethodBase thrower = frames.Find(static f => f.DeclaringType!.Assembly.GetName().Name != CoreLibrary) ?? frames[0];
        CrashLabel label = new(shape.Exception, $"{thrower.DeclaringType!.FullName}.{thrower.Name}", shape.Value, shape.Sources);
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

    /// <summary>
    /// A finding for each field and each collection that held the null or the zero of a crash, and each method of the
    /// program that returned it: it is true that others can be compared with it, and that code sets and uses it. Whether
    /// what is said of them is right is measured against <c>comparison</c> and <c>usages</c>, not by these.
    /// </summary>
    public static IReadOnlyList<ExpectedFinding> MissingValues(JsonObject facts) =>
    [
        .. Comparisons(facts).SelectMany(static c => c.Subjects)
            .Concat(Sources(facts["crashes"]!.AsArray()).SelectMany(ProgramMember))
            .Distinct()
            .Select(static subject => new ExpectedFinding(MissingValueProblem, [subject])),
    ];

    /// <summary>
    /// A finding for each field, and each collection, that held the null or the zero of a crash and that other objects have
    /// too.
    /// </summary>
    public static IReadOnlyList<ExpectedFinding> Comparisons(JsonObject facts) =>
    [
        .. Sources(facts["crashes"]!.AsArray().Where(static crash => crash!["comparison"]?["objects"]?.GetValue<int>() != 0))
            .Select(PlaceOnHeap)
            .OfType<string>()
            .Distinct()
            .Select(static place => new ExpectedFinding(MissingValueProblem, [Subject.Field(place)])),
    ];

    /// <summary>
    /// What an analysis finds of the one crash's missing value when the objects without it are few among many: these
    /// objects, and the method that makes them.
    /// </summary>
    public static IEnumerable<ExpectedFinding> MissingValueOf(JsonObject facts, string maker)
    {
        ExpectedFinding field = Comparisons(facts).Single();
        string type = facts["crashes"]!.AsArray().Single()!["comparison"]!["type"]!.GetValue<string>();
        return [new(field.Problem, [.. field.Subjects, Subject.Type(type)]), new(field.Problem, [.. field.Subjects, Subject.Method(maker)])];
    }

    /// <summary>The places that held the null or the zero, by every name that is right.</summary>
    private static IEnumerable<JsonNode> Sources(IEnumerable<JsonNode?> crashes) => crashes
        .SelectMany(static crash => crash!["sources"]!.AsArray())
        .SelectMany(static source => source!["orAs"]!.AsArray().Prepend(source))
        .OfType<JsonNode>();

    /// <summary>The program's own field or method, and nothing for any other place.</summary>
    private static Subject[] ProgramMember(JsonNode source)
    {
        string name = source["name"]!.GetValue<string>();
        return source["kind"]!.GetValue<string>() switch
        {
            _ when name.StartsWith("System.", StringComparison.Ordinal) => [],
            "field" or "static" => [Subject.Field(name)],
            "return" => [Subject.Method(name)],
            _ => [],
        };
    }

    /// <summary>The field, or the array or list of an element; null for a place that no other object has.</summary>
    private static string? PlaceOnHeap(JsonNode source)
    {
        string name = source["name"]!.GetValue<string>();
        return source["kind"]!.GetValue<string>() switch
        {
            // The runtime keeps the length of an array beside its elements, not in a field.
            "field" when name != "System.Array.Length" => name,
            // No member of the program holds the array of a variable, or one that a method just made or returned: "nodes[1]",
            // "…[0]", "Shelf.Read()[0]".
            "element" when name[..name.LastIndexOf('[')] is var array && array.Contains('.') && !array.EndsWith(')') => array,
            _ => null,
        };
    }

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
