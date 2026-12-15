// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>An unbounded static list whose address the idle finalizer thread's stack still holds.</summary>
internal sealed class FinalizerTouchedCacheScenario : Scenario
{
    private const int Shipments = 120_000;

    public override string Name => "finalizer-touched-cache";

    public override string Title => "Unbounded list whose address an idle finalizer thread's stack holds";

    public override string Description =>
        "ShipmentLog keeps every shipment it has handled, a ShipmentRecord with an ID and a 128-byte label, in a static " +
        "list that nothing ever trims: 120,000 records, about 27 MB. A ShipmentCursor dropped without being closed hands " +
        "the address of the list's array to native code from its finalizer, and that code keeps it in the finalizer " +
        "thread's native thread-local storage (pthread_setspecific), which the GNU C library keeps at the top of the " +
        "thread's stack. The finalizer thread then waits for more work in the runtime's native code, with no managed " +
        "frame, and its stack holds the address, as the stack of any thread that once touched a collection can. The " +
        "garbage collector finds no references on such a stack, so the list's growth is still reported on its static " +
        "field. Linux only: it calls the GNU C library.";

    public override bool NeedsGlibc => true;

    public override string Problem => "memory-growth";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new(Problem, [Subject.Field(facts["retainedBy"]!.GetValue<string>()), Subject.Type(facts["entryType"]!.GetValue<string>())])];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
        [new("large-retention", [Subject.Field(facts["retainedBy"]!.GetValue<string>())])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        // Filled by a thread that then ends, so that no running thread's stack holds the list from filling it.
        Thread loader = ScenarioContext.StartThread("ShipmentLoader", Load);
        loader.Join();

        Freight.LabelPrinter.Start();
        DropCursor();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        if (Freight.ShipmentCursor.FinalizerThreadId == 0)
        {
            throw new InvalidOperationException("The cursor's finalizer did not run.");
        }

        return new JsonObject
        {
            ["entryType"] = typeof(Freight.ShipmentRecord).FullName,
            ["minimumCount"] = Shipments,
            ["arrayBytes"] = Freight.ShipmentRecord.LabelSize,
            ["retainedBy"] = "DumpMiner.Corpus.Scenarios.Freight.ShipmentLog.Records",
            ["staleWord"] = new JsonObject
            {
                ["address"] = (ulong)Freight.ShipmentLog.ItemsAddress(),
                ["type"] = typeof(Freight.ShipmentRecord[]).FullName,
                ["managedThreadId"] = Freight.ShipmentCursor.FinalizerThreadId,
            },
        };
    }

    private static void Load()
    {
        // The list's array has its final size from the start, on the large object heap, which collections do not
        // compact: the address the finalizer hands on stays the array's.
        Freight.ShipmentLog.Reserve(Shipments);
        for (int i = 0; i < Shipments; i++)
        {
            Freight.ShipmentLog.Add(new(i.ToString("x8", CultureInfo.InvariantCulture), new byte[Freight.ShipmentRecord.LabelSize]));
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void DropCursor() => _ = new Freight.ShipmentCursor();
}
