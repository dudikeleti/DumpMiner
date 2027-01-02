// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.DepartureBoards;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Browsers and tablets that left, whose channels stay in the tables that fill them, and a trap whose channels are all still read.</summary>
internal sealed class DepartureBoardsScenario : Scenario
{
    private const int Watching = 6;
    private const int Gone = 130;
    private const int Stations = 150;
    private const string Namespace = "DumpMiner.Corpus.Scenarios.DepartureBoards.";
    private const string Listeners = $"{Namespace}{nameof(BoardHub)}._listeners";
    private const string Outboxes = $"{Namespace}{nameof(Tablets)}.{nameof(Tablets.Outboxes)}";

    public static readonly DepartureBoardsScenario Left = new(
        "event-streams-left",
        "Channels of browsers that have left stay in the tables that fill them",
        "BoardHub.ServeAsync gives each browser that shows a departure board a BoardListener with a channel, and takes it out of BoardHub._listeners only after the last " +
        "change. A browser that leaves cancels the read instead: 130 have left, and 6 still wait for the next change. Tablets.ServeAsync does the same with the channels of " +
        "drivers' tablets, whose writers are in Tablets.Outboxes. The hub and Tablets.Publish go on to fill the channels of those that left.",
        trap: false);

    public static readonly DepartureBoardsScenario Read = new(
        "event-streams-read",
        "Channels with items that a reader still has, or that one loop empties (trap)",
        "The same hub and tablets, but the 130 browsers and tablets that do not wait for a change are still there: each is getting one over a slow connection, and has more in its channel. " +
        "PassengerCounts.ByStation has a channel for each of 150 stations, with counts that one loop saves once an hour. A memory-leak finding is a false positive.",
        trap: true);

    private readonly bool _trap;

    private DepartureBoardsScenario(string name, string title, string description, bool trap)
    {
        Name = name;
        Title = title;
        Description = description;
        _trap = trap;
    }

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override string Problem => _trap ? "none" : "memory-leak";

    public override IReadOnlyList<string> TrapFor => _trap ? ["memory-leak"] : [];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        _trap ? [] :
        [
            new(Problem, [Subject.Field(Listeners), Subject.Field(facts["channelIn"]!.GetValue<string>()), Subject.Type(facts["listener"]!.GetValue<string>())]),
            new(Problem, [Subject.Field(Outboxes)]),
        ];

    public override JsonObject Arrange(ScenarioContext context)
    {
        using var left = new CancellationTokenSource();
        Task[] others = [.. Serve(Gone, "gone", _trap ? static () => Task.Delay(TimeSpan.FromHours(1)) : static () => Task.CompletedTask, left.Token)];
        Publish("first");
        if (!_trap)
        {
            // Each has read the first change and waits for the next one when it leaves.
            ScenarioContext.WaitUntilPoolIsQuiet();
            left.Cancel();
            ScenarioContext.WaitUntil(() => others.All(static t => t.IsCanceled), "every browser and tablet has left");
        }

        ScenarioContext.WaitUntilPoolIsQuiet();
        Task[] watching = [.. Serve(Watching, "watching", static () => Task.CompletedTask, CancellationToken.None)];
        for (int station = 0; _trap && station < Stations; station++)
        {
            PassengerCounts.Count(string.Create(CultureInfo.InvariantCulture, $"station {station}"), station);
        }

        Task saves = _trap ? PassengerCounts.SaveAsync(TimeSpan.FromHours(1)) : Task.CompletedTask;
        Publish("second");
        Publish("third");
        ScenarioContext.WaitUntilPoolIsQuiet();
        if (watching.Any(static t => t.IsCompleted) || (_trap && (saves.IsCompleted || others.Any(static t => t.IsCompleted))))
        {
            throw new InvalidOperationException("A browser, a tablet or the loop that saves the counts has stopped.");
        }

        others = [];
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return new JsonObject
        {
            ["listenersIn"] = Listeners,
            ["listener"] = $"{Namespace}{nameof(BoardListener)}",
            ["channelIn"] = $"{Namespace}{nameof(BoardListener)}.{nameof(BoardListener.Updates)}",
            ["outboxesIn"] = Outboxes,
            ["watching"] = Watching,
            ["others"] = Gone,
        };
    }

    // One browser and one tablet for each number.
    private static IEnumerable<Task> Serve(int count, string name, Func<Task> send, CancellationToken left) =>
        Enumerable.Range(0, count).SelectMany(i => new[]
        {
            BoardHub.Instance.ServeAsync(_ => send(), left),
            Tablets.ServeAsync(string.Create(CultureInfo.InvariantCulture, $"{name} {i}"), _ => send(), left),
        });

    private static void Publish(string change)
    {
        BoardHub.Instance.Publish(new Departure(change, 4));
        Tablets.Publish(change);
    }
}
