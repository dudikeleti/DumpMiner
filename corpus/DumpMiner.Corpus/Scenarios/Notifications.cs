// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Corpus.Scenarios.Notifications;

internal static class ShipmentNotifier
{
    // The defect: an async void handler. Its exception has no task to go to, so the runtime rethrows it on the
    // thread pool, where nothing catches it.
    public static async void OnShipped(string orderId)
    {
        await Task.Yield();
        throw new InvalidOperationException($"No e-mail template for order {orderId}.");
    }
}
