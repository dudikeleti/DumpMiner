// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.CrashContract;
using DumpMiner.CrashPrograms.Shapes;

namespace DumpMiner.CrashPrograms;

/// <summary>The crash programs and shapes of this build.</summary>
public sealed class CrashProgramCatalog : CrashCatalog
{
    public override IReadOnlyList<CrashProgram> CreatePrograms() => [.. Create<CrashProgram>().OrderBy(static p => p.Name, StringComparer.Ordinal)];

    public override IReadOnlyList<CrashShape> CreateShapes() => [.. Create<ShapeSet>().SelectMany(static s => s.All).OrderBy(static s => s.Name, StringComparer.Ordinal)];

    private IEnumerable<T> Create<T>() => Build.GetTypes()
        .Where(static t => t.IsSubclassOf(typeof(T)) && !t.IsAbstract)
        .Select(static t => (T)Activator.CreateInstance(t));
}
