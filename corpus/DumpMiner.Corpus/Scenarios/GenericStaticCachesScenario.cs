// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.PhotoLab;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Large retention by static fields of generic classes, which not every runtime lets a dump name.</summary>
internal sealed class GenericStaticCachesScenario : Scenario
{
    public override string Name => "generic-static-caches";

    public override string Title => "Memory kept by static fields of generic classes";

    public override string Description =>
        "A photo lab keeps 72 thumbnails of 256 KiB in each of two arrays, Thumbnails<ColorPixel>.Kept and Thumbnails<GrayPixel>.Kept, " +
        "and adds a profile of 8 KiB for each of 2,304 pictures to the dictionary Details<byte[]>.Known, from which nothing is " +
        "ever taken: 18 MiB each, held only by the static field of a generic class that no object is of.";

    public override string Problem => "large-retention";

    public override JsonObject Arrange(ScenarioContext context)
    {
        // On a thread that ends, so the stack that filled them, with their addresses, is not in the dump.
        ScenarioContext.StartThread("Lab", Lab.Develop).Join();
        return new JsonObject
        {
            ["named"] = ScenarioContext.NamesStaticsOfGenericClasses,
            ["thumbnails"] = new JsonArray(Kept<ColorPixel>(), Kept<GrayPixel>()),
            ["profiles"] = new JsonObject
            {
                ["field"] = $"{typeof(Lab).Namespace}.Details<System.Byte[]>.Known",
                ["count"] = Lab.Profiles,
                ["bytesOfEach"] = Lab.ProfileBytes,

                // The dictionary of .NET Framework names its fields differently, so that it only grows is not known there.
                ["problem"] = Environment.Version.Major > 4 ? "memory-growth" : Problem,
            },
        };
    }

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts)
    {
        bool named = facts["named"]!.GetValue<bool>();
        return
        [
            .. facts["thumbnails"]!.AsArray().Select(kept => new ExpectedFinding(
                Problem,
                [named ? Subject.Field(kept!["field"]!.GetValue<string>()) : Subject.Type(kept!["type"]!.GetValue<string>())])),
            new ExpectedFinding(facts["profiles"]!["problem"]!.GetValue<string>(), [named ? Subject.Field(facts["profiles"]!["field"]!.GetValue<string>()) : Subject.Type("System.Byte[]")]),
        ];
    }

    private static JsonObject Kept<TPixel>() => new()
    {
        ["field"] = $"{typeof(Lab).Namespace}.Thumbnails<{typeof(TPixel).FullName}>.Kept",
        ["type"] = typeof(TPixel[]).FullName,
        ["count"] = Lab.Pictures,
        ["bytesOfEach"] = Lab.ThumbnailBytes,
    };
}
