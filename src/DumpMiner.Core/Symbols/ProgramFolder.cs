// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.IO.Enumeration;
using DumpMiner.Dumps;

namespace DumpMiner.Symbols;

/// <summary>
/// The folder the user gave with the dumped program's files, such as its publish folder, searched with its subfolders:
/// a dump read on another machine than the one that wrote it lacks the code its writer left to the files. A file is
/// found by its name, in any letter case, and used only when it is the build the dump records, so a folder that holds
/// other builds beside it is no danger. The files are read, never loaded.
/// </summary>
/// <param name="path">Full path of the folder.</param>
internal sealed class ProgramFolder(string path)
{
    /// <summary>At most this many files are looked through, so that a whole drive given by mistake does not stall a dump's opening.</summary>
    internal const int MaxFiles = 200_000;

    private readonly Lazy<FileIndex> _index = new(() => FileIndex.Of(path, MaxFiles));

    /// <summary>Gets the full path of the folder.</summary>
    public string Path => path;

    /// <summary>Gets whether the folder holds more files than were looked through.</summary>
    public bool IsCutShort => _index.Value.IsCutShort;

    /// <summary>The files in the folder whose name is that of <paramref name="recordedPath"/>, a path the dump records with either separator, or a file name.</summary>
    public IReadOnlyList<string> Named(string recordedPath) =>
        _index.Value.Files.TryGetValue(DacLocator.FileName(recordedPath), out List<string>? files) ? files : [];

    /// <summary>The file of that name that <paramref name="check"/> accepts; null when there is none.</summary>
    public string? Find(string recordedPath, SymbolFileCheck check) => Named(recordedPath).FirstOrDefault(file => check(file) is null);

    /// <summary>The files of a folder and its subfolders by name, each name's files in the order of their paths, so that every run chooses the same one.</summary>
    internal sealed record FileIndex(Dictionary<string, List<string>> Files, bool IsCutShort)
    {
        public static FileIndex Of(string folder, int maxFiles)
        {
            Dictionary<string, List<string>> files = new(StringComparer.OrdinalIgnoreCase);

            // A linked folder is not entered: it can lead back to a folder above it. Hidden files count, as debug files
            // can be in folders such as .debug.
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.None };
            int count = 0;
            bool isCutShort = false;
            try
            {
                var found = new FileSystemEnumerable<string>(folder, static (ref FileSystemEntry entry) => entry.ToFullPath(), options)
                {
                    ShouldIncludePredicate = static (ref FileSystemEntry entry) => !entry.IsDirectory,
                    ShouldRecursePredicate = static (ref FileSystemEntry entry) => (entry.Attributes & FileAttributes.ReparsePoint) == 0,
                };
                foreach (string file in found)
                {
                    if (count++ == maxFiles)
                    {
                        isCutShort = true;
                        break;
                    }

                    string name = System.IO.Path.GetFileName(file);
                    if (!files.TryGetValue(name, out List<string>? named))
                    {
                        files[name] = named = [];
                    }

                    named.Add(file);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The folder went away or cannot be listed: what was found so far still serves.
            }

            foreach (List<string> named in files.Values)
            {
                named.Sort(StringComparer.Ordinal);
            }

            return new FileIndex(files, isCutShort);
        }
    }
}
