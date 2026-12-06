// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Corpus.Scenarios.Auditing;

internal sealed class AuditEntry(long requestId)
{
    public const int DetailSize = 1024;

    public long RequestId { get; } = requestId;

    public byte[] Detail { get; } = new byte[DetailSize];
}

internal static class AuditTrail
{
    // The defect: every request is recorded and nothing is ever written out and removed.
    private static readonly Dictionary<long, AuditEntry> Entries = [];

    public static int Count => Entries.Count;

    public static void Record(long requestId) => Entries[requestId] = new AuditEntry(requestId);
}
