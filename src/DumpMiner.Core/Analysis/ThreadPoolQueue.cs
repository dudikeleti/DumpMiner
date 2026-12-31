// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Counts the work items waiting in the thread pool: its global queues and the local queue of each worker, in the fields
/// of .NET 10 and later, the versions it is tested on. Read from the queues' own fields, so it needs the statics of the core library but no heap walk.
/// </summary>
internal static class ThreadPoolQueue
{
    /// <summary>
    /// The number of queued work items: 0 when the pool was never used, and null when the dump does not show the
    /// queues, as for .NET Framework, or lacks a part of them, or when their fields are not the ones this reader knows.
    /// </summary>
    public static long? CountQueuedWorkItems(ClrRuntime runtime) => WorkQueues.Read(runtime, CancellationToken.None) is { LacksItems: false } queues ? queues.Count : null;
}
