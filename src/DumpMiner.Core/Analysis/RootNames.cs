// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Reporting;

namespace DumpMiner.Analysis;

/// <summary>Names a root of a retained or diff report in plain text.</summary>
internal static class RootNames
{
    /// <summary>
    /// <c>static field Namespace.Type.Field</c> for a static field, <c>thread-static field Namespace.Type.Field</c> for a
    /// thread-static one, <c>thread stacks</c> for the stacks of an owner, <c>several roots</c>, or the name the report
    /// gives (a handle, one thread's stack); the kind when there is none.
    /// </summary>
    public static string Text(RootKind kind, string? name) => (kind, name) switch
    {
        (RootKind.Stack, null) => "thread stacks",
        (RootKind.Multiple, _) => "several roots",
        (RootKind.StaticField, { }) => $"static field {name}",
        (RootKind.ThreadStatic, { }) => $"thread-static field {name}",
        (_, { }) => name,
        _ => Markdown.Words(kind),
    };
}
