// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>What a worker did, with the message it did it for.</summary>
internal sealed class JournalEntry(int number)
{
    public const int MessageSize = 8 * 1024;

    private readonly byte[] _message = new byte[MessageSize];

    public int Number { get; } = number;

    public int Read() => _message[0];
}

/// <summary>
/// A queue that only grows, held by nothing but a variable of <c>Main</c>, where small programs keep what lives as long as
/// they do. The program's entry point makes and fills it before it runs this scenario.
/// </summary>
internal sealed class JournalInMainScenario : Scenario
{
    public const string ScenarioName = "journal-in-main";

    private const int Entries = 4_000;

    public override string Name => ScenarioName;

    public override string Title => "A queue without a limit in a variable of Main";

    public override string Description =>
        "A worker's Main keeps the journal of its work in a local variable, a Queue to which each message adds an entry of " +
        "8 KiB and from which nothing is ever taken: 4,000 entries, 32 MiB, almost all of the heap. No field leads to them.";

    public override string Problem => "memory-growth";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [new(Problem, [Subject.Type(typeof(JournalEntry).FullName!)])];

    /// <summary>Works through the messages.</summary>
    public static void Work(Queue<JournalEntry> journal)
    {
        for (int i = 0; i < Entries; i++)
        {
            journal.Enqueue(new JournalEntry(i));
        }
    }

    public override JsonObject Arrange(ScenarioContext context)
    {
        GC.Collect();
        return new JsonObject { ["entryType"] = typeof(JournalEntry).FullName, ["entries"] = Entries, ["bytesOfEach"] = JournalEntry.MessageSize };
    }
}
