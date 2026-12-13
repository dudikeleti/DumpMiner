// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;

namespace DumpMiner;

/// <summary>New folders for the files DumpMiner writes from a dump, inside a folder the user chose.</summary>
public static class OutputFolder
{
    // Serializes the choice of a new folder's name among this process's calls.
    private static readonly Lock Gate = new();

    /// <summary>
    /// Creates a new, empty folder inside <paramref name="parent"/> for the <paramref name="kind"/> of the dump at
    /// <paramref name="dumpPath"/>: <c>&lt;dump name&gt;-&lt;kind&gt;</c>, or with <c>-2</c>, <c>-3</c> and so on when
    /// that name is taken.
    /// </summary>
    /// <returns>The folder's full path.</returns>
    /// <exception cref="IOException">The folder cannot be created.</exception>
    /// <exception cref="UnauthorizedAccessException"><paramref name="parent"/> cannot be written to.</exception>
    public static string Create(string parent, string dumpPath, string kind)
    {
        ArgumentException.ThrowIfNullOrEmpty(parent);
        ArgumentException.ThrowIfNullOrEmpty(dumpPath);
        ArgumentException.ThrowIfNullOrEmpty(kind);
        string full = Path.GetFullPath(parent);
        string stem = Path.GetFileNameWithoutExtension(dumpPath);
        string name = PortableFileName.MakeValid($"{(stem.Length > 0 ? stem : "dump")}-{kind}", $"dump-{kind}");
        lock (Gate)
        {
            string folder = Path.Combine(full, name);
            for (int n = 2; Directory.Exists(folder) || File.Exists(folder); n++)
            {
                folder = Path.Combine(full, $"{name}-{n.ToString(CultureInfo.InvariantCulture)}");
            }

            Directory.CreateDirectory(folder);
            return folder;
        }
    }
}
