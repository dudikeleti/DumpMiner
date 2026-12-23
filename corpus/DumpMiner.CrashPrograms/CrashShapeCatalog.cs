// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.CrashContract;
using DumpMiner.CrashPrograms.Shapes;

namespace DumpMiner.CrashPrograms;

/// <summary>Every crash shape of this build.</summary>
public static class CrashShapeCatalog
{
    /// <summary>The shapes, in the order of their names.</summary>
    public static IReadOnlyList<CrashShape> Create() =>
    [
        .. typeof(CrashShapeCatalog).Assembly.GetTypes()
            .Where(static t => t.IsSubclassOf(typeof(ShapeSet)))
            .SelectMany(static t => ((ShapeSet)Activator.CreateInstance(t)).All)
            .OrderBy(static s => s.Name, StringComparer.Ordinal),
    ];
}
