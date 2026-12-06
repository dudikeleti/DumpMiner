// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DumpMiner.Corpus.Scenarios.Documents;

internal static class ThumbnailStore
{
    /// <summary>One thumbnail per imported document, kept for the document list.</summary>
    public static readonly List<byte[]> Thumbnails = [];

    /// <summary>Pins of the thumbnails that a native renderer reads in place, held for as long as the thumbnails.</summary>
    public static readonly List<GCHandle> RendererPins = [];
}

internal static class ContactSheet
{
    /// <summary>Renders every thumbnail into one image, a single buffer far larger than any thumbnail.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static byte[] Render(int bytes)
    {
        byte[] sheet = new byte[bytes];
        int offset = 0;
        foreach (byte[] thumbnail in ThumbnailStore.Thumbnails)
        {
            Buffer.BlockCopy(thumbnail, 0, sheet, offset, Math.Min(thumbnail.Length, sheet.Length - offset));
            offset = (offset + thumbnail.Length) % sheet.Length;
        }

        return sheet;
    }
}

/// <summary>
/// Imports a batch of uploads in one transaction: each upload is read whole into one buffer, as
/// <c>File.ReadAllBytes</c> does, and its thumbnail is rendered right away, but the buffers are kept until the batch
/// commits. Buffers and thumbnails therefore alternate on the large object heap, and the commit frees the buffers.
/// </summary>
internal sealed class ImportBatch(int thumbnailBytes, bool pinThumbnails)
{
    private readonly List<byte[]> _uploads = [];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Add(int uploadBytes)
    {
        byte[] upload = new byte[uploadBytes];
        for (int i = 0; i < upload.Length; i++)
        {
            upload[i] = (byte)i;
        }

        _uploads.Add(upload);
        byte[] thumbnail = new byte[thumbnailBytes];
        int step = upload.Length / thumbnail.Length;
        for (int i = 0; i < thumbnail.Length; i++)
        {
            thumbnail[i] = upload[i * step];
        }

        ThumbnailStore.Thumbnails.Add(thumbnail);
        if (pinThumbnails)
        {
            ThumbnailStore.RendererPins.Add(GCHandle.Alloc(thumbnail, GCHandleType.Pinned));
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Commit() => _uploads.Clear();
}
