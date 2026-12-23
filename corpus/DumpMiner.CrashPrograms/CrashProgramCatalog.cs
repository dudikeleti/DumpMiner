// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms;

/// <summary>Every crash program of this build.</summary>
public static class CrashProgramCatalog
{
    /// <summary>A new instance of each program but the compared ones, in the order of their names.</summary>
    public static IReadOnlyList<CrashProgram> Create() => [.. All().Where(static p => p is not ComparedProgram)];

    /// <summary>A new instance of each program whose object is compared with others, in the order of their names.</summary>
    public static IReadOnlyList<ComparedProgram> CreateCompared() => [.. All().OfType<ComparedProgram>()];

    private static IEnumerable<CrashProgram> All() => typeof(CrashProgramCatalog).Assembly.GetTypes()
        .Where(static t => t.IsSubclassOf(typeof(CrashProgram)) && !t.IsAbstract)
        .Select(static t => (CrashProgram)Activator.CreateInstance(t))
        .OrderBy(static p => p.Name, StringComparer.Ordinal);
}
