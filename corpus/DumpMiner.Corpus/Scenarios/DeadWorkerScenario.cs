// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.MailRoom;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Requests of an ASP.NET Core app wait to write to the full queue of a background service that failed.</summary>
internal sealed class DeadWorkerScenario : Scenario
{
    private const string Types = "DumpMiner.Corpus.Scenarios.MailRoom.";

    // What each queue holds, and how many requests wait once it is full.
    private const int QueuedLetters = 10;
    private const int WaitingLetters = 16;
    private const int QueuedLabels = 5;
    private const int WaitingLabels = 9;

    private static readonly HttpClient Client = new() { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly List<Task<HttpResponseMessage>> Requests = [];

    public override string Name => "aspnetcore-dead-worker";

    public override string Title => "ASP.NET Core requests wait for the queue of a background service that failed";

    public override string Description =>
        "The mail room, an ASP.NET Core app on Kestrel, leaves letters to LetterWorker, a BackgroundService that reads a " +
        "bounded channel. One letter had an address that is none, MailAddress threw a FormatException, and the service " +
        "ended; the host logged that and goes on, as BackgroundServiceExceptionBehavior.Ignore says. 10 letters fill the " +
        "channel, and 16 requests to POST /letters wait in LetterQueue.PostAsync for room that nothing makes. LabelWorker " +
        "prints a label for an hour and 9 requests to POST /labels/{id} wait for its full queue: they are slow, not stuck, " +
        "so a finding on LabelQueue is a false positive.";

    public override bool HasAsyncMethods => true;

    public override string Problem => "async-hang";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new(Problem, [Subject.Method(Types + "MailRoomApp.PostLetterAsync"), Subject.Field(Types + "LetterQueue._letters")])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        (Uri address, LetterWorker letters) = MailRoomApp.Start();
        Post(address, Enumerable.Range(1, 3).Select(static i => $"letters?to=guest{i}@example.com"));
        ScenarioContext.WaitUntil(() => letters.Sent == 3, "3 letters are sent");
        Post(address, ["letters?to=reception"]);
        ScenarioContext.WaitUntil(() => letters.ExecuteTask is { IsFaulted: true }, "the letter worker has failed");
        Post(address, Enumerable.Range(4, QueuedLetters + WaitingLetters).Select(static i => $"letters?to=guest{i}@example.com"));
        Post(address, Enumerable.Range(1, 1 + QueuedLabels + WaitingLabels).Select(static i => $"labels/{i}"));

        int waiting = WaitingLetters + WaitingLabels;
        ScenarioContext.WaitUntil(() => MailRoomApp.Asked == Requests.Count && Requests.Count(static r => !r.IsCompleted) == waiting, $"{waiting} requests wait");
        ScenarioContext.WaitUntilPoolIsQuiet();
        return new JsonObject
        {
            ["server"] = address.ToString(),
            ["channels"] = new JsonArray(new JsonObject
            {
                ["method"] = Types + "MailRoomApp.PostLetterAsync",
                ["calls"] = WaitingLetters,
                ["field"] = Types + "LetterQueue._letters",
                ["ended"] = Types + "LetterWorker.ExecuteAsync",
                ["failed"] = typeof(FormatException).FullName,
            }),
            ["canEnd"] = new JsonObject { [Types + "MailRoomApp.PrintLabelAsync"] = WaitingLabels },
        };
    }

    private static void Post(Uri site, IEnumerable<string> paths) =>
        Requests.AddRange(paths.Select(path => Client.PostAsync(new Uri(site, path), content: null)));
}
