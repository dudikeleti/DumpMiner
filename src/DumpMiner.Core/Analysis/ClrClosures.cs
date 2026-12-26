// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>Reads the objects the C# compiler makes for lambdas that capture variables.</summary>
internal static class ClrClosures
{
    /// <summary>The field in which a lambda's class keeps the object whose method the lambda is in.</summary>
    public const string This = "<>4__this";

    // The class of such a lambda; its fields hold what the lambda captured.
    private const string ClosureClass = "+<>c__DisplayClass";

    /// <summary>Whether the type is the class of a lambda that captures variables, one object of which is made each time the lambda is.</summary>
    public static bool IsClosure(ClrType type) => type.DisplayName?.Contains(ClosureClass, StringComparison.Ordinal) == true;
}
