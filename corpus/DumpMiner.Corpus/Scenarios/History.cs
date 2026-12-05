// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Corpus.Scenarios.History;

internal sealed record OrderEntry(string Id, byte[] Payload)
{
    public const int PayloadSize = 128;
}

internal static class OrderHistory
{
    // The defect: every order the service has seen is kept forever.
    private static readonly List<OrderEntry> Entries = [];

    public static void Reserve(int capacity) => Entries.EnsureCapacity(capacity);

    public static void Add(OrderEntry entry) => Entries.Add(entry);
}
