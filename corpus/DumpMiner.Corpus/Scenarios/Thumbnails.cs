// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Corpus.Scenarios.Thumbnails;

/// <summary>Keeps the most recent thumbnails and drops the oldest once it holds <see cref="Capacity"/> of them.</summary>
internal static class ThumbnailCache
{
    public const int Capacity = 40;

    private static readonly Queue<byte[]> Recent = new(Capacity);

    public static int Count => Recent.Count;

    public static int Evicted { get; private set; }

    public static void Add(byte[] thumbnail)
    {
        if (Recent.Count == Capacity)
        {
            Recent.Dequeue();
            Evicted++;
        }

        Recent.Enqueue(thumbnail);
    }
}
