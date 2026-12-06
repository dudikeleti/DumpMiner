// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Mail;

internal static class ReceiptMailer
{
    /// <summary>Sends an order's receipt. The mail server refuses every message, as when its credentials have expired.</summary>
    public static async Task SendReceiptAsync(int orderId)
    {
        await Task.Yield();
        Deliver(orderId);
    }

    /// <summary>Sends the receipts of several orders and returns how many were sent.</summary>
    public static async Task<int> SendReceiptsAsync(int firstOrderId, int count)
    {
        await Task.Yield();
        for (int orderId = firstOrderId; orderId < firstOrderId + count; orderId++)
        {
            Deliver(orderId);
        }

        return count;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Deliver(int orderId) =>
        throw new InvalidOperationException($"The mail server refused the receipt for order {orderId}.");
}

/// <summary>Sends receipts without waiting for them, and keeps the sends in flight so that shutdown can wait for them.</summary>
internal static class Outbox
{
    public static readonly List<Task> InFlight = [];

    // The defect: nothing awaits a send or reads its exception until shutdown, so every failure goes unseen.
    public static void Send(int orderId) => InFlight.Add(ReceiptMailer.SendReceiptAsync(orderId));

    /// <summary>
    /// The same defect without even the list. The returned task only counts the send once it has ended; it does not
    /// read the exception either.
    /// </summary>
    public static Task SendAndForget(int orderId, Action ended) =>
        ReceiptMailer.SendReceiptAsync(orderId).ContinueWith(_ => ended(), TaskContinuationOptions.ExecuteSynchronously);
}

/// <summary>Sends receipts the careful way: each send is awaited and its failure logged.</summary>
internal static class AuditedOutbox
{
    private static int s_failures;

    public static int Failures => Volatile.Read(ref s_failures);

    /// <summary>Every attempt, kept for a diagnostics page: faulted ones too, but each with its exception observed.</summary>
    public static readonly List<Task> Attempts = [];

    /// <summary>A batch of receipts that waits for its slowest send: it observes every failure once that send ends.</summary>
    public static Task? PendingBatch;

    /// <summary>Retries of two receipts batched the same way: a batch keeps its failures in a list.</summary>
    public static Task? PendingRetries;

    /// <summary>Counts of sent receipts batched the same way: a batch of results keeps every task it waits for.</summary>
    public static Task<int[]>? PendingCounts;

    public static async Task SendAsync(int orderId)
    {
        Task attempt = ReceiptMailer.SendReceiptAsync(orderId);
        lock (Attempts)
        {
            Attempts.Add(attempt);
        }

        try
        {
            await attempt;
        }
        catch (InvalidOperationException)
        {
            Interlocked.Increment(ref s_failures);
        }
    }

    /// <summary>A poll that the caller cancels: its task ends canceled, not faulted.</summary>
    public static async Task PollAsync(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
    }
}
