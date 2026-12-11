// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Documents;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// An import batch keeps every upload buffer until it commits, and renders a thumbnail that stays right after each
/// buffer, so the commit leaves the large object heap full of holes between thumbnails.
/// </summary>
internal sealed class LohFragmentationScenario : Scenario
{
    private const int FirstUploadBytes = 384 * 1024;
    private const int UploadGrowthBytes = 32 * 1024;
    private const int Documents = 40;
    private const string Holder = "DumpMiner.Corpus.Scenarios.Documents.ThumbnailStore.Thumbnails";

    // Large enough for the large object heap (85,000 bytes or more).
    private const int ThumbnailBytes = 96 * 1024;
    private const int PreviewBytes = 1280 * 1024;

    // Under this limit the holes (about 39 MiB) and the contact sheet do not fit together, while the live objects
    // and the sheet (about 28 MiB) would, if the GC could close the holes.
    private const string HeapHardLimit = "0x4000000";
    private const int ContactSheetBytes = 24 * 1024 * 1024;

    private readonly Variant _variant;

    private LohFragmentationScenario(string name, string title, string description, Variant variant)
    {
        Name = name;
        Title = title;
        Description = description;
        _variant = variant;
    }

    private enum Variant
    {
        Fragmented,
        Compacted,
        FewHoles,
        MostlyLive,
        OutOfMemory,
    }

    public static LohFragmentationScenario Fragmented { get; } = new(
        "loh-fragmentation",
        "Large object heap full of holes between thumbnails",
        "ImportBatch reads 40 uploads of 384 KiB and more, each 32 KiB larger than the last, into whole buffers and keeps " +
        "them until the batch commits; it renders a 96 KiB thumbnail of each right after reading it and keeps the " +
        "thumbnail in ThumbnailStore.Thumbnails. The commit frees the buffers: about 39 MiB of holes between the 40 " +
        "thumbnails, 91% of the large object heap, which the process keeps.",
        Variant.Fragmented);

    public static LohFragmentationScenario Compacted { get; } = new(
        "loh-compacted",
        "Trap: the same import after a compacting collection of the large object heap",
        "The import of loh-fragmentation, then GCSettings.LargeObjectHeapCompactionMode = CompactOnce and a full " +
        "collection: the thumbnails are moved together and the holes are gone.",
        Variant.Compacted);

    public static LohFragmentationScenario FewHoles { get; } = new(
        "loh-few-holes",
        "Trap: a few freed upload buffers between thumbnails",
        "The import of loh-fragmentation with 3 uploads: 81% of the large object heap is free, but only 1.2 MiB, " +
        "which is ordinary for a process that has used a few large buffers.",
        Variant.FewHoles);

    public static LohFragmentationScenario MostlyLive { get; } = new(
        "loh-mostly-live",
        "Trap: holes between previews that take most of the large object heap",
        "The import of loh-fragmentation with 24 uploads of 512 KiB and more, and a 1.25 MiB preview kept for each " +
        "instead of a thumbnail: about 21 MiB of holes, but the 30 MiB of live previews are most of the large object " +
        "heap, so less than half of it is free and the GC would not compact it even when asked to conserve memory " +
        "(GCConserveMemory=5).",
        Variant.MostlyLive);

    public static LohFragmentationScenario OutOfMemory { get; } = new(
        "loh-fragmentation-oom",
        "Crash on OutOfMemoryException under a heap limit, with pinned objects between the holes",
        "The import of loh-fragmentation under a 64 MiB GC heap limit (DOTNET_GCHeapHardLimit, as a container memory " +
        "limit sets), with every thumbnail pinned for a native renderer. ContactSheet.Render then asks for 24 MiB: the " +
        "live objects and the sheet would fit in the limit, but the GC cannot move pinned thumbnails to close the 39 " +
        "MiB of holes, so the allocation throws OutOfMemoryException and nothing catches it.",
        Variant.OutOfMemory);

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override string Problem => _variant is Variant.Fragmented or Variant.OutOfMemory ? "loh-fragmentation" : "none";

    public override IReadOnlyList<string> TrapFor => Problem == "none" ? ["loh-fragmentation"] : [];

    public override DumpTrigger Trigger => _variant == Variant.OutOfMemory ? DumpTrigger.Crash : DumpTrigger.Live;

    public override IReadOnlyDictionary<string, string> ProcessEnvironment => _variant == Variant.OutOfMemory
        ? new Dictionary<string, string> { ["DOTNET_GCHeapHardLimit"] = HeapHardLimit }
        : NoVariables;

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => _variant switch
    {
        Variant.Fragmented => [Fragmentation(facts)],
        Variant.OutOfMemory => [Fragmentation(facts), new("unhandled-exception", [.. ThreadAndType(facts), Subject.Method(facts["throwingMethod"]!.GetValue<string>())])],
        _ => [],
    };

    // The previews are 30 MiB in a list that nothing was ever removed from, which is what memory-growth and
    // large-retention rules look for.
    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) => _variant switch
    {
        Variant.OutOfMemory => [new("exception-in-flight", ThreadAndType(facts))],
        Variant.MostlyLive => [new("memory-growth", [HolderField(facts)]), new("large-retention", [HolderField(facts)])],
        _ => [],
    };

    public override JsonObject Arrange(ScenarioContext context)
    {
        (int documents, int firstUploadBytes, int thumbnailBytes) = _variant switch
        {
            Variant.FewHoles => (3, FirstUploadBytes, ThumbnailBytes),
            Variant.MostlyLive => (24, 512 * 1024, PreviewBytes),
            _ => (Documents, FirstUploadBytes, ThumbnailBytes),
        };
        var batch = new ImportBatch(thumbnailBytes, pinThumbnails: _variant == Variant.OutOfMemory);
        long uploadBytes = 0;
        for (int i = 0; i < documents; i++)
        {
            int size = firstUploadBytes + (i * UploadGrowthBytes);
            batch.Add(size);
            uploadBytes += size;
        }

        batch.Commit();
        if (_variant == Variant.Compacted)
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        }

        GC.Collect();
        var facts = new JsonObject
        {
            ["documents"] = documents,
            ["uploadBytes"] = uploadBytes,
            ["thumbnailBytes"] = thumbnailBytes,
            ["thumbnailsHeldBy"] = Holder,
        };

        if (_variant == Variant.OutOfMemory)
        {
            // On a thread of its own, so that nothing catches the exception and the runtime writes a crash dump.
            using var started = new ManualResetEventSlim();
            var proceed = new ManualResetEventSlim();
            int threadId = 0;
            ScenarioContext.StartThread("ContactSheetRenderer", () =>
            {
                threadId = Environment.CurrentManagedThreadId;
                started.Set();
                proceed.Wait();
                GC.KeepAlive(ContactSheet.Render(ContactSheetBytes));
            });

            started.Wait();
            facts["heapHardLimit"] = HeapHardLimit;
            facts["exceptionType"] = "System.OutOfMemoryException";
            facts["throwingMethod"] = "DumpMiner.Corpus.Scenarios.Documents.ContactSheet.Render";
            facts["thread"] = new JsonObject { ["name"] = "ContactSheetRenderer", ["managedThreadId"] = threadId };
            context.ReportFacts(facts);
            proceed.Set();
            Thread.Sleep(Timeout.Infinite);
        }

        return facts;
    }

    private static ExpectedFinding Fragmentation(JsonObject facts) => new("loh-fragmentation", [Subject.Type("System.Byte[]"), HolderField(facts)]);

    private static Subject HolderField(JsonObject facts) => Subject.Field(facts["thumbnailsHeldBy"]!.GetValue<string>());

    private static Subject[] ThreadAndType(JsonObject facts) =>
        [Subject.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>()), Subject.Type(facts["exceptionType"]!.GetValue<string>())];
}
