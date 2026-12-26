// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Reads the channels that <c>Channel</c> makes. Each keeps the reads and writes that wait for it: since .NET
/// 10 as circular lists, from fields such as <c>_blockedWritersHead</c>, and before in a <c>Deque&lt;T&gt;</c> for those that
/// wait to write an item and in a list for those of <c>WaitToWriteAsync</c>.
/// </summary>
internal static class ClrChannels
{
    /// <summary>What the names of the types of .NET's channels start with.</summary>
    public const string Namespace = "System.Threading.Channels.";

    // A list longer than this is damage.
    private const int MaxOperations = 10_000_000;

    private static readonly string[] Writers = ["_blockedWritersHead", "_waitingWritersHead", "_blockedWriters", "_waitingWritersTail"];
    private static readonly string[] Readers = ["_blockedReadersHead", "_waitingReadersHead", "_blockedReaders", "_waitingReadersTail"];

    // A channel for a single consumer has room for one read.
    private static readonly string[] SingleReader = ["_blockedReader", "_waitingReader"];

    // The fields of a channel with what a program can hold in its place.
    private static readonly string[] Parts = ["<Reader>k__BackingField", "<Writer>k__BackingField"];

    /// <summary>Whether a type is a channel that <c>Channel.CreateBounded</c> makes, whose name ends with its item type.</summary>
    public static bool IsBounded(string type) =>
        type.StartsWith($"{Namespace}BoundedChannel<", StringComparison.Ordinal) || type.StartsWith($"{Namespace}RendezvousChannel<", StringComparison.Ordinal);

    /// <summary>Whether a type is a channel, bounded or not.</summary>
    public static bool IsChannel(string type) =>
        IsBounded(type) ||
        ((type.StartsWith($"{Namespace}UnboundedChannel<", StringComparison.Ordinal) || type.StartsWith($"{Namespace}SingleConsumerUnboundedChannel<", StringComparison.Ordinal) ||
            type.StartsWith($"{Namespace}UnboundedPrioritizedChannel<", StringComparison.Ordinal)) && !type.Contains(">+", StringComparison.Ordinal));

    /// <summary>The reader and the writer of a channel, which a program can hold instead of the channel.</summary>
    public static IEnumerable<ClrObject> Ends(ClrObject channel)
    {
        foreach (string part in Parts)
        {
            if (channel.TryReadObjectField(part, out ClrObject end) && end.IsValid)
            {
                yield return end;
            }
        }
    }

    /// <summary>Whether the writer has said that no more items come.</summary>
    public static bool IsCompleted(ClrObject channel) => channel.TryReadObjectField("_doneWriting", out ClrObject done) && !done.IsNull;

    /// <summary>Whether a read waits for the channel's next item.</summary>
    public static bool HasWaitingReader(ClrObject channel) =>
        Operations(channel, Readers).Any() || Array.Exists(SingleReader, field => channel.TryReadObjectField(field, out ClrObject read) && read.IsValid);

    /// <summary>Whether a type is the writer of a channel, through which nothing reads.</summary>
    public static bool IsWriter(string type) => type.StartsWith(Namespace, StringComparison.Ordinal) && type.Contains("ChannelWriter<", StringComparison.Ordinal);

    /// <summary>Whether a type is a read or a write that waits for a channel.</summary>
    public static bool IsOperation(string type) => type.StartsWith(Namespace, StringComparison.Ordinal) && type.Contains("AsyncOperation", StringComparison.Ordinal);

    /// <summary>
    /// The writes that wait until something reads from the channel: those of <c>WriteAsync</c> on a full channel, and the
    /// calls of <c>WaitToWriteAsync</c>. None when a read waits too, or the channel is completed: then they are about to end.
    /// </summary>
    public static IReadOnlyList<ulong> BlockedWrites(ClrObject channel) =>
        IsCompleted(channel) || Operations(channel, Readers).Any()
            ? []
            : [.. Operations(channel, Writers).Take(MaxOperations)];

    private static IEnumerable<ulong> Operations(ClrObject channel, string[] fields)
    {
        foreach (string field in fields)
        {
            if (!channel.TryReadObjectField(field, out ClrObject list) || !list.IsValid)
            {
                continue;
            }

            if (list.TryReadObjectField("_array", out ClrObject array))
            {
                foreach (ulong operation in array.IsValid ? array.EnumerateReferenceAddresses(carefully: true, considerDependantHandles: false).Distinct() : [])
                {
                    yield return operation;
                }

                continue;
            }

            HashSet<ulong> seen = [];
            for (ClrObject operation = list; operation.IsValid && seen.Add(operation.Address); operation = Next(operation))
            {
                yield return operation.Address;
            }
        }

        static ClrObject Next(ClrObject operation) => operation.TryReadObjectField("<Next>k__BackingField", out ClrObject next) ? next : default;
    }
}
