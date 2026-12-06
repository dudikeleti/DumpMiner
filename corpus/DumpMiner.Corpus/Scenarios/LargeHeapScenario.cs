// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>A deadlock and an unbounded cache in a heap of many gigabytes, to measure how analysis time grows with the dump.</summary>
internal sealed class LargeHeapScenario : Scenario
{
    /// <summary>Environment variable with the heap size in GB; <c>generate --heap-gb</c> sets it.</summary>
    public const string HeapSizeVariable = "DUMPMINER_CORPUS_HEAP_GB";

    // On x64 an entry takes 32 bytes, its 8-character ID 40 and its payload 152, plus 8 for its slot in the list.
    private const int BytesPerEntry = 232;

    public override string Name => "large-heap";

    public override string Title => "Deadlock and unbounded cache in a heap of 10 GB or more (on demand)";

    public override string Description =>
        "OrderHistory keeps every order it has seen, an OrderEntry with an ID and a 128-byte payload, in a static list " +
        "until the heap reaches the requested size (10 GB unless generate --heap-gb says otherwise). Two threads " +
        "also deadlock as in the deadlock case. The deadlock is visible from thread stacks alone, the growing cache " +
        "only from the heap, so the case measures both the time to a first verdict and the time to a full analysis. " +
        "Generated only on request: the dump is as large as the heap.";

    public override string Problem => "memory-growth";

    public override bool OnDemand => true;

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
    [
        new(Problem, [Subject.Field(facts["retainedBy"]!.GetValue<string>()), Subject.Type(facts["entryType"]!.GetValue<string>())]),
        .. DeadlockScenario.TwoThreads.Expected(facts["deadlock"]!.AsObject()),
    ];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
    [
        new("large-retention", [Subject.Field(facts["retainedBy"]!.GetValue<string>())]),
        .. DeadlockScenario.TwoThreads.Tolerated(facts["deadlock"]!.AsObject()),
    ];

    public override JsonObject Arrange(ScenarioContext context)
    {
        long heapBytes = (long)(double.Parse(Environment.GetEnvironmentVariable(HeapSizeVariable) ?? "10", CultureInfo.InvariantCulture) * (1L << 30));
        int entries = checked((int)(heapBytes / BytesPerEntry));
        History.OrderHistory.Reserve(entries);
        for (int i = 0; i < entries; i++)
        {
            History.OrderHistory.Add(new(i.ToString("x8", CultureInfo.InvariantCulture), new byte[History.OrderEntry.PayloadSize]));
        }

        return new JsonObject
        {
            ["heapBytesRequested"] = heapBytes,
            ["entryType"] = typeof(History.OrderEntry).FullName,
            ["entryCount"] = entries,
            ["retainedBy"] = "DumpMiner.Corpus.Scenarios.History.OrderHistory.Entries",
            ["deadlock"] = DeadlockScenario.TwoThreads.Arrange(context),
        };
    }
}
