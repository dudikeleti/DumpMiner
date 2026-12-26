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
    // Of the same length, so that nothing in the dump moves.
    private const string ProjectFolder = "DumpMiner.Corpus";
    private const string AbsentFolder = "DumpMiner.Absent";
    private readonly string _folder = Directory.CreateTempSubdirectory("dumpminer-moved-").FullName;

    public MovedDump(string dump)
    {
        Path = System.IO.Path.Combine(_folder, "dump.dmp");
        char separator = System.IO.Path.DirectorySeparatorChar;
        (byte[] Old, byte[] New)[] names = [.. new[] { Encoding.Unicode, Encoding.UTF8 }
            .Select(e => (e.GetBytes($"{separator}{ProjectFolder}{separator}"), e.GetBytes($"{separator}{AbsentFolder}{separator}")))];
        Copy(dump, Path, names);
    }

    /// <summary>Gets the path of the copy.</summary>
    public string Path { get; }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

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
