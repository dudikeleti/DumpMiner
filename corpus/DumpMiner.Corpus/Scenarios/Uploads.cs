// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.Corpus.Scenarios.Interop;

namespace DumpMiner.Corpus.Scenarios.Uploads;

/// <summary>Stores photos, and handles a full disk in its catch blocks.</summary>
internal static class PhotoStore
{
    public const string Lost = "The index of the photos was written in part. Going on would lose uploads.";

    /// <summary>Ends the process on purpose, from the catch block of the exception it cannot go on after.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void WriteIndex()
    {
        try
        {
            Write();
        }
        catch (IOException full)
        {
            Environment.FailFast(Lost, full);
        }
    }

    /// <summary>Goes on after the full disk, but clears a preview that was never allocated, which crashes in native code.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void WritePhoto()
    {
        try
        {
            Write();
        }
        catch (IOException)
        {
            PixelBuffer.Clear(nint.Zero, 4096);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Write() => throw new IOException("There is not enough space on the disk.");
}
