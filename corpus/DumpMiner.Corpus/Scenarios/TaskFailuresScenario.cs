// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Mail;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Receipts are sent in the background and the mail server refuses every one of them.</summary>
internal sealed class TaskFailuresScenario : Scenario
{
    private const int Kept = 150;
    private const int Dropped = 100;
    private const int Observed = 200;
    private const int Canceled = 200;

    // Room for the dropped sends to fault without a garbage collection, which would finalize them.
    private const long NoGcBytes = 16 * 1024 * 1024;

    // The slowest sends of the pending batches, which never end while the dump is taken.
    private static readonly TaskCompletionSource s_slowSend = new();
    private static readonly TaskCompletionSource<int> s_slowCount = new();

    private readonly bool _observed;

    private TaskFailuresScenario(string name, string title, string description, bool observed)
    {
        Name = name;
        Title = title;
        Description = description;
        _observed = observed;
    }

    public static TaskFailuresScenario Unobserved { get; } = new(
        "unobserved-task-exception",
        "Background sends fail and nothing observes their exceptions",
        "Outbox.Send starts ReceiptMailer.SendReceiptAsync for each order without awaiting it and keeps the task in " +
        "Outbox.InFlight for shutdown; Outbox.SendAndForget does not even keep it. The mail server refuses every " +
        "receipt, so 250 tasks fault with InvalidOperationException thrown in ReceiptMailer.Deliver, and no code " +
        "awaits them or reads their exception: 150 are still referenced, and 100 are unreachable but not yet " +
        "collected, because the process runs in a no-GC region.",
        observed: false);

    public static TaskFailuresScenario ObservedFailures { get; } = new(
        "observed-task-failures",
        "Trap: background sends fail, but every failure is observed",
        "AuditedOutbox.SendAsync awaits each of 200 receipts that the mail server refuses and logs the " +
        "InvalidOperationException, and keeps every attempt in AuditedOutbox.Attempts: 200 faulted tasks whose " +
        "exceptions were observed. 200 canceled polls are kept too. No exception went unobserved, so an " +
        "unobserved-task-exception finding is a false positive. Three pending batches are near misses: each is a " +
        "Task.WhenAll of refused receipts and a send that has not ended, which observes the failures when it " +
        "completes. AuditedOutbox.PendingBatch waits for one refused receipt, PendingRetries for two, which it " +
        "keeps in a list, and PendingCounts for one ReceiptMailer.SendReceiptsAsync, kept in its array of tasks.",
        observed: true);

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override bool HasAsyncMethods => true;

    public override string Problem => _observed ? "none" : "unobserved-task-exception";

    public override IReadOnlyList<string> TrapFor => Problem == "none" ? ["unobserved-task-exception"] : [];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => _observed
        ? []
        : [new(Problem, [Subject.Method(facts["faultedMethod"]!.GetValue<string>()), Subject.Type(facts["exceptionType"]!.GetValue<string>())])];

    public override JsonObject Arrange(ScenarioContext context) => _observed ? ArrangeObserved() : ArrangeUnobserved();

    private static JsonObject ArrangeUnobserved()
    {
        for (int order = 0; order < Kept; order++)
        {
            Outbox.Send(order);
        }

        ScenarioContext.WaitUntil(() => Outbox.InFlight.All(t => t.IsFaulted), $"{Kept} sends have failed");

        // Collect everything else first, so the region starts with an empty generation 0.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        bool noGcRegion = GC.TryStartNoGCRegion(NoGcBytes);

        // On a thread that ends, so no stack in the dump keeps the address of a dropped send.
        int ended = 0;
        ScenarioContext.StartThread("Receipts", () =>
        {
            for (int order = Kept; order < Kept + Dropped; order++)
            {
                _ = Outbox.SendAndForget(order, () => Interlocked.Increment(ref ended));
            }
        }).Join();
        ScenarioContext.WaitUntil(() => Volatile.Read(ref ended) == Dropped, $"{Dropped} dropped sends have failed");

        return new JsonObject
        {
            ["faultedMethod"] = "DumpMiner.Corpus.Scenarios.Mail.ReceiptMailer.SendReceiptAsync",
            ["exceptionType"] = typeof(InvalidOperationException).FullName,
            ["throwingMethod"] = "DumpMiner.Corpus.Scenarios.Mail.ReceiptMailer.Deliver",
            ["keptIn"] = "DumpMiner.Corpus.Scenarios.Mail.Outbox.InFlight",
            ["keptFaulted"] = Kept,
            ["droppedFaulted"] = Dropped,
            ["noGcRegion"] = noGcRegion && GCSettings.LatencyMode == GCLatencyMode.NoGCRegion,
        };
    }

    private static JsonObject ArrangeObserved()
    {
        Task[] sends = [.. Enumerable.Range(0, Observed).Select(AuditedOutbox.SendAsync)];
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Task[] polls = [.. Enumerable.Range(0, Canceled).Select(_ => AuditedOutbox.PollAsync(stop.Token))];

        // Near misses: sends that faulted and that nothing has observed yet, but that a pending batch will. Each batch
        // starts once its sends have faulted, so it takes in their failures before the dump.
        Task[] refused = [ReceiptMailer.SendReceiptAsync(Observed), ReceiptMailer.SendReceiptAsync(Observed + 1), ReceiptMailer.SendReceiptAsync(Observed + 2)];
        Task<int> refusedCount = ReceiptMailer.SendReceiptsAsync(Observed + 3, 2);
        ScenarioContext.WaitUntil(
            () => sends.All(t => t.IsCompleted) && polls.All(t => t.IsCompleted) && refused.All(t => t.IsFaulted) && refusedCount.IsFaulted,
            "every send and poll has ended");
        AuditedOutbox.PendingBatch = Task.WhenAll(refused[0], s_slowSend.Task);
        AuditedOutbox.PendingRetries = Task.WhenAll(refused[1], refused[2], s_slowSend.Task);
        AuditedOutbox.PendingCounts = Task.WhenAll(refusedCount, s_slowCount.Task);

        if (AuditedOutbox.Failures != Observed || !polls.All(t => t.IsCanceled))
        {
            throw new InvalidOperationException("A send did not fail or a poll was not canceled.");
        }

        lock (AuditedOutbox.Attempts)
        {
            AuditedOutbox.Attempts.AddRange(polls);
        }

        return new JsonObject
        {
            ["attemptsIn"] = "DumpMiner.Corpus.Scenarios.Mail.AuditedOutbox.Attempts",
            ["observedFaulted"] = Observed,
            ["canceled"] = Canceled,
            ["pendingBatch"] = "DumpMiner.Corpus.Scenarios.Mail.AuditedOutbox.PendingBatch",
            ["pendingRetries"] = "DumpMiner.Corpus.Scenarios.Mail.AuditedOutbox.PendingRetries",
            ["pendingCounts"] = "DumpMiner.Corpus.Scenarios.Mail.AuditedOutbox.PendingCounts",
            ["heldByPendingBatches"] = 4,
        };
    }
}
