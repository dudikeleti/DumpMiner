// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Tests;

/// <summary>Files of the repository the tests run from, such as published schemas and documentation.</summary>
internal static class RepositoryFiles
{
    public static string Root { get; } = FindRoot();

    public static string PathOf(string relativePath) => Path.Combine(Root, relativePath);

    public static string ReadText(string relativePath) => File.ReadAllText(PathOf(relativePath)).ReplaceLineEndings("\n");

    /// <summary>
    /// The file a PDB of this checkout's build names as a source: a continuous integration build is deterministic, and
    /// its PDBs name the sources from "/_/", the repository root; a local build names them where they are.
    /// </summary>
    public static string SourceOf(string pdbPath) => pdbPath.StartsWith("/_/", StringComparison.Ordinal) ? PathOf(pdbPath[3..]) : pdbPath;

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "DumpMiner.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The repository root (DumpMiner.slnx) was not found above the test output directory.");
    }
}
