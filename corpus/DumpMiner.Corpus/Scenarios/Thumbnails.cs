// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DumpMiner.Corpus.Scenarios.Thumbnails;

/// <summary>Decodes images into native pixel buffers for a codec that takes raw pointers.</summary>
internal static unsafe class ThumbnailDecoder
{
    /// <summary>The value decoding writes to every byte of a pixel buffer.</summary>
    public const byte Fill = 0x7F;

    /// <summary>
    /// Decodes one image into a buffer whose address goes to the diagnostics log. The buffer is freed only when the
    /// codec returns, and the codec of this build never returns for images it cannot scale, so their buffers are lost.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool TryDecode(int width, int height, out nint buffer)
    {
        nuint bytes = (nuint)width * (nuint)height * 4;
        void* pixels = NativeMemory.Alloc(bytes);
        buffer = (nint)pixels;

        // Decoding writes every pixel, so the operating system backs every page.
        NativeMemory.Fill(pixels, bytes, Fill);
        return false;
    }
}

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
