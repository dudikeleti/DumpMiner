// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.CrashContract;

/// <summary>Methods that the crash programs call in another assembly, whose file a machine can lack where it has theirs.</summary>
public static class Lent
{
    /// <summary>Gives back what it gets, or null for a high mark.</summary>
    public static T? Kept<T>(T value, int mark) where T : class => mark > 90 ? null : value;
}
