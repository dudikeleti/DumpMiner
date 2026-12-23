// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;

namespace DumpMiner.CrashContract;

/// <summary>Every crash program and crash shape of one build.</summary>
/// <remarks>
/// The two builds define the same types, so that code which names one of them is ambiguous. Each is found by the name of
/// its assembly instead, which also leaves the code that a decompiler makes of the corpus able to build.
/// </remarks>
public abstract class CrashCatalog
{
    /// <summary>The programs as a debug build compiles them.</summary>
    public static CrashCatalog Debug => field ??= Of("DumpMiner.CrashPrograms.Debug");

    /// <summary>The programs as a release build compiles them.</summary>
    public static CrashCatalog Release => field ??= Of("DumpMiner.CrashPrograms");

    /// <summary>The assembly of the programs.</summary>
    public Assembly Build => GetType().Assembly;

    /// <summary>A new instance of each program that is of neither of the kinds below, in the order of their names.</summary>
    public abstract IReadOnlyList<CrashProgram> CreatePrograms();

    /// <summary>A new instance of each program whose object is compared with others, in the order of their names.</summary>
    public abstract IReadOnlyList<ComparedProgram> CreateCompared();

    /// <summary>A new instance of each program with more code that uses the missing value, in the order of their names.</summary>
    public abstract IReadOnlyList<UsageProgram> CreateUsages();

    /// <summary>The shapes, in the order of their names.</summary>
    public abstract IReadOnlyList<CrashShape> CreateShapes();

    private static CrashCatalog Of(string assembly) =>
        (CrashCatalog)Activator.CreateInstance(Assembly.Load(assembly).GetTypes().Single(static t => t.IsSubclassOf(typeof(CrashCatalog))))!;
}
