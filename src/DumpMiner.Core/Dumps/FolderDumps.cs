// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using DumpMiner.Analysis;

namespace DumpMiner.Dumps;

/// <summary>A dump file: its full path, its size and when the file was last written.</summary>
public sealed record DumpFile
{
    /// <summary>Full path of the file.</summary>
    public required string Path { get; init; }

    /// <summary>Size of the file in bytes.</summary>
    public required long Bytes { get; init; }

    /// <summary>When the file was last written, as the file system records it. Copying a file can change it.</summary>
    public required DateTimeOffset ModifiedAt { get; init; }
}

/// <summary>The dumps in the folder of a dump.</summary>
public sealed record DumpFolder
{
    /// <summary>Full path of the folder.</summary>
    public required string Folder { get; init; }

    /// <summary>The dump itself, whose folder this is.</summary>
    public required DumpFile Dump { get; init; }

    /// <summary>The other dumps in the folder, the one written longest ago first.</summary>
    public required IReadOnlyList<DumpFile> Dumps { get; init; }

    /// <summary>Whether the folder may hold more dumps than <see cref="Dumps"/> lists.</summary>
    public required bool Truncated { get; init; }
}

/// <summary>The dumps in a folder.</summary>
public sealed record DumpList
{
    /// <summary>Full path of the folder.</summary>
    public required string Folder { get; init; }

    /// <summary>The dumps in the folder, the one written last first.</summary>
    public required IReadOnlyList<DumpFile> Dumps { get; init; }

    /// <summary>Whether the folder may hold more dumps than <see cref="Dumps"/> lists.</summary>
    public required bool Truncated { get; init; }
}

/// <summary>Finds dumps by their first bytes, whatever their names: minidumps, 64-bit ELF cores and Mach-O cores.</summary>
public static class FolderDumps
{
    /// <summary>How many dumps <see cref="Beside"/> and <see cref="In"/> list.</summary>
    public const int MaxDumps = 50;

    /// <summary>How many files of a folder <see cref="Beside"/> and <see cref="In"/> read the start of, so that a folder of many files answers quickly.</summary>
    public const int MaxFilesRead = 2000;

    // Long enough for the ELF type at 16 and the Mach-O file type at 12.
    private const int HeaderBytes = 18;

    // Smaller than any dump: a dump holds at least its headers and a page of memory.
    private const long MinBytes = 4096;

    /// <summary>
    /// The other dumps in the folder of the dump at <paramref name="path"/>, the one written longest ago first: when there
    /// are more than <see cref="MaxDumps"/>, those written nearest in time to it.
    /// </summary>
    public static DumpFolder Beside(string path)
    {
        string full = Path.GetFullPath(path);
        string folder = Path.GetDirectoryName(full) ?? full;
        var ownInfo = new FileInfo(full);
        var own = new DumpFile { Path = full, Bytes = ownInfo.Length, ModifiedAt = ownInfo.LastWriteTimeUtc };
        List<DumpFile> found = Scan(folder, full, out bool truncated);
        if (found.Count > MaxDumps)
        {
            truncated = true;
            found = [.. found.OrderBy(d => (d.ModifiedAt - own.ModifiedAt).Duration()).Take(MaxDumps)];
        }

        found.Sort(static (a, b) => a.ModifiedAt != b.ModifiedAt ? a.ModifiedAt.CompareTo(b.ModifiedAt) : string.CompareOrdinal(a.Path, b.Path));
        return new DumpFolder { Folder = folder, Dump = own, Dumps = found, Truncated = truncated };
    }

    /// <summary>
    /// The dumps in <paramref name="folder"/>, the one written last first: when there are more than <see cref="MaxDumps"/>,
    /// those written last.
    /// </summary>
    /// <exception cref="DirectoryNotFoundException"><paramref name="folder"/> is not a folder.</exception>
    public static DumpList In(string folder)
    {
        string full = Path.GetFullPath(folder);
        List<DumpFile> found = Scan(full, except: null, out bool truncated);
        found.Sort(static (a, b) => a.ModifiedAt != b.ModifiedAt ? b.ModifiedAt.CompareTo(a.ModifiedAt) : string.CompareOrdinal(a.Path, b.Path));
        if (found.Count > MaxDumps)
        {
            truncated = true;
            found.RemoveRange(MaxDumps, found.Count - MaxDumps);
        }

        return new DumpList { Folder = full, Dumps = found, Truncated = truncated };
    }

    /// <summary>
    /// Why <paramref name="path"/> names no dump that can be opened: a folder is not a dump, so it says so rather than
    /// that nothing is there.
    /// </summary>
    public static ErrorDetail NotFound(string path) => Directory.Exists(path)
        ? new ErrorDetail { Code = ErrorCode.DumpNotFound, Message = $"This is a folder, not a dump: {path}", Hint = "Name a dump file in it." }
        : new ErrorDetail { Code = ErrorCode.DumpNotFound, Message = $"Dump not found: {path}" };

    // The dumps among the first MaxFilesRead files of the folder other than except, in no order.
    private static List<DumpFile> Scan(string folder, string? except, out bool truncated)
    {
        var options = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = false };
        var found = new List<DumpFile>();
        int read = 0;
        truncated = false;
        foreach (string file in Directory.EnumerateFiles(folder, "*", options))
        {
            if (except is not null && string.Equals(file, except, OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                continue;
            }

            if (++read > MaxFilesRead)
            {
                truncated = true;
                break;
            }

            var info = new FileInfo(file);
            if (IsDump(info))
            {
                found.Add(new DumpFile { Path = file, Bytes = info.Length, ModifiedAt = info.LastWriteTimeUtc });
            }
        }

        return found;
    }

    /// <summary>Whether the file starts as a dump DumpMiner reads does; false when it cannot be read.</summary>
    public static bool IsDump(string path) => IsDump(new FileInfo(path));

    private static bool IsDump(FileInfo info)
    {
        try
        {
            // Pipes, sockets and devices have no length: opening a pipe would wait for a writer.
            if (!info.Exists || info.Length < MinBytes)
            {
                return false;
            }

            using var file = File.OpenHandle(info.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> header = stackalloc byte[HeaderBytes];
            if (!DumpFormat.TryRead(file, 0, header))
            {
                return false;
            }

            return BinaryPrimitives.ReadUInt32LittleEndian(header) switch
            {
                DumpFormat.MinidumpSignature => true,
                DumpFormat.ElfMagic => header[4] == 2 && header[5] == 1 && BinaryPrimitives.ReadUInt16LittleEndian(header[16..]) == DumpFormat.ElfCore,
                DumpFormat.MachOMagic64 => BinaryPrimitives.ReadUInt32LittleEndian(header[12..]) == DumpFormat.MachOCore,
                _ => false,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
