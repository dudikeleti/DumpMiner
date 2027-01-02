// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// A copy of a corpus dump as a computer that did not write it sees it: the folder the program ran from has another name
/// in every path the dump records, so none of the program's files is where the dump says. The runtime's files stay.
/// </summary>
internal sealed class MovedDump : IDisposable
{
    // The folders of the programs, that of a scenario with a program of its own last, and names of the same length, so that
    // nothing in the dump moves.
    private static readonly (string Project, string Absent)[] s_folders = [("DumpMiner.Corpus", "DumpMiner.Absent"), ("program", "missing")];
    private readonly string _folder = Directory.CreateTempSubdirectory("dumpminer-moved-").FullName;

    public MovedDump(string dump)
    {
        Path = System.IO.Path.Combine(_folder, "dump.dmp");
        (byte[] Old, byte[] New)[] names = [.. new[] { Encoding.Unicode, Encoding.UTF8 }
            .SelectMany(static e => s_folders.Select(f => (e.GetBytes(InPath(f.Project)), e.GetBytes(InPath(f.Absent)))))];
        Copy(dump, Path, names);
    }

    /// <summary>Whether the file at <paramref name="path"/> is in a folder that the copy names otherwise.</summary>
    public static bool IsMoved(string? path) => path is not null && s_folders.Any(f => path.Contains(InPath(f.Project), StringComparison.Ordinal));

    /// <summary>Gets the path of the copy.</summary>
    public string Path { get; }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static string InPath(string folder) => $"{System.IO.Path.DirectorySeparatorChar}{folder}{System.IO.Path.DirectorySeparatorChar}";

    private static void Copy(string source, string target, (byte[] Old, byte[] New)[] names)
    {
        using FileStream input = File.OpenRead(source);
        using FileStream output = File.Create(target);
        int overlap = names.Max(static n => n.Old.Length) - 1;
        byte[] buffer = new byte[16 * 1024 * 1024];
        int held = 0;
        while (true)
        {
            Span<byte> data = buffer.AsSpan(0, held + input.ReadAtLeast(buffer.AsSpan(held), buffer.Length - held, throwOnEndOfStream: false));
            foreach ((byte[] oldName, byte[] newName) in names)
            {
                for (int start = 0; data[start..].IndexOf(oldName) is >= 0 and int at; start += at + oldName.Length)
                {
                    newName.CopyTo(data[(start + at)..]);
                }
            }

            // A name can lie across two reads: the end of this one is looked through again with the next.
            bool isLast = data.Length < buffer.Length;
            int done = isLast ? data.Length : data.Length - overlap;
            Write(output, data[..done]);
            if (isLast)
            {
                output.SetLength(output.Position);
                return;
            }

            data[done..].CopyTo(buffer);
            held = data.Length - done;
        }
    }

    // Most of a dump is zeros, and those take no room on Linux and macOS where nothing is written.
    private static void Write(FileStream output, ReadOnlySpan<byte> data)
    {
        const int Block = 64 * 1024;
        while (data.Length > 0)
        {
            ReadOnlySpan<byte> block = data[..Math.Min(data.Length, Block - (int)(output.Position % Block))];
            if (block.ContainsAnyExcept((byte)0))
            {
                output.Write(block);
            }
            else
            {
                output.Position += block.Length;
            }

            data = data[block.Length..];
        }
    }
}
