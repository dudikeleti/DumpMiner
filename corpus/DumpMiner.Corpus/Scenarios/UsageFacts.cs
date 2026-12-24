// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.CrashContract;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// What each piece of the <see cref="IMemberCode"/> of a program does with the member that has no value, in
/// <c>facts.crashes[].usages</c>: the living process runs it and writes down what happened.
/// </summary>
internal static class UsageFacts
{
    /// <summary>The key of the facts of one crash.</summary>
    public const string Name = "usages";

    /// <remarks>Runs before the program itself does, whose crash is held for good.</remarks>
    public static JsonObject Of<T>(T program)
        where T : CrashProgram, IMemberCode => new()
        {
            ["uses"] = Each(program.Uses, u => new JsonObject { ["method"] = u.Method, ["throws"] = u.Throws(program.Code) }),
            ["sets"] = Each(program.Sets, static s => new JsonObject { ["method"] = s.Method, ["leavesNothing"] = s.LeavesNothing() }),
            ["makes"] = Each(program.Makes, static m => new JsonObject { ["method"] = m.Method, ["leavesNothing"] = m.LeavesNothing() }),
        };

    private static JsonArray Each<T>(IReadOnlyList<T> all, Func<T, JsonObject> facts) => new([.. all.Select(a => (JsonNode)facts(a))]);
}
