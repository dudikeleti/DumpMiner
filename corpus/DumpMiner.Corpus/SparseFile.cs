// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Win32.SafeHandles;

namespace DumpMiner.Corpus;

/// <summary>
/// Keeps the pages of a dump that hold only zeros off the disk: most of a dump of Linux or macOS. The whole corpus has more
/// bytes than a CI runner has free, but only about a third of them take room then.
/// </summary>
internal static class SparseFile
{
    private const int Block = 4096;

    /// <summary>
    /// Writes the file at <paramref name="source"/> to <paramref name="target"/>, which can be the same, without its zero
    /// blocks. A file system of Linux or macOS gives no space to what was never written, and reads it as zeros.
    /// </summary>
    public static void CopyWithoutZeros(string source, string target)
    {
        string sparse = target + ".sparse";
        using (SafeFileHandle from = File.OpenHandle(source, options: FileOptions.SequentialScan))
        using (SafeFileHandle to = File.OpenHandle(sparse, FileMode.Create, FileAccess.Write))
        {
            long length = RandomAccess.GetLength(from);
            RandomAccess.SetLength(to, length);
            byte[] buffer = new byte[256 * Block];
            for (long at = 0; at < length; at += buffer.Length)
            {
                Span<byte> chunk = buffer.AsSpan(0, (int)Math.Min(buffer.Length, length - at));
                for (int read = 0; read < chunk.Length;)
                {
                    int count = RandomAccess.Read(from, chunk[read..], at + read);
                    read += count > 0 ? count : throw new EndOfStreamException($"{source} ends before its length.");
                }

                for (int start = 0; start < chunk.Length;)
                {
                    int end = start;
                    while (end < chunk.Length && chunk[end..Math.Min(end + Block, chunk.Length)].ContainsAnyExcept((byte)0))
                    {
                        end = Math.Min(end + Block, chunk.Length);
                    }

                    if (end > start)
                    {
                        RandomAccess.Write(to, chunk[start..end], at + start);
                    }

                    start = end + Block;
                }
            }
        }

        File.Move(sparse, target, overwrite: true);
    }
}
