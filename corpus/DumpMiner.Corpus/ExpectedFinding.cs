// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;

namespace DumpMiner.Corpus;

/// <summary>Something a finding names, identified the way analysis reports identify it.</summary>
internal readonly record struct Subject(string Kind, string Id)
{
    /// <summary>A thread, by <see cref="Environment.CurrentManagedThreadId"/>.</summary>
    public static Subject Thread(int managedThreadId) => new("thread", managedThreadId.ToString(CultureInfo.InvariantCulture));

    /// <summary>A type, by its full name as the runtime reports it.</summary>
    public static Subject Type(string fullName) => new("type", fullName);

    /// <summary>A module, by its file name, or by its assembly's name when it has no file.</summary>
    public static Subject Module(string name) => new("module", name);

    /// <summary>A method, by <c>Namespace.Type.Method</c> without a signature.</summary>
    public static Subject Method(string fullName) => new("method", fullName);

    /// <summary>A field, by <c>Namespace.Type.Field</c>.</summary>
    public static Subject Field(string fullName) => new("field", fullName);

    public JsonObject ToJson() => new() { ["kind"] = Kind, ["id"] = Id };
}

/// <summary>A finding a correct analysis reports: its problem category and every subject it must name.</summary>
internal sealed record ExpectedFinding(string Problem, IReadOnlyList<Subject> Subjects)
{
    public JsonObject ToJson() => new()
    {
        ["problem"] = Problem,
        ["subjects"] = new JsonArray([.. Subjects.Select(s => s.ToJson())]),
    };
}
