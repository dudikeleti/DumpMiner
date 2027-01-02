// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace DumpMiner.Tests;

/// <summary>
/// The generated corpus that the tests read: the folder that <see cref="Variable"/> names. It can hold one part of the
/// corpus, for a job that generates no more of it. A test of a case in another part is skipped, since the job of that part
/// runs it. A case that no part has fails its test, so that a scenario with a new name takes no test away unnoticed.
/// </summary>
internal static class CorpusFolder
{
    public const string Variable = "DUMPMINER_CORPUS";

    /// <summary>What a theory over cases gets for an ID when there are none, so that it is skipped rather than empty.</summary>
    public const string NoCase = "(no corpus)";

    private const string MainDump = "dump.dmp";

    // Written by 'DumpMiner.Corpus generate' for a whole corpus or a part of one, not for chosen scenarios.
    private const string PartFile = "corpus.json";

    private static readonly Lazy<Part?> s_part = new(ReadPart);

    // The first case that each test read, by the test's ID.
    private static readonly ConcurrentDictionary<string, string> s_read = new(StringComparer.Ordinal);

    /// <summary>The folder, or null without a corpus.</summary>
    public static string? Root => Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } root ? Path.GetFullPath(root) : null;

    /// <summary>Whether the corpus is not one of several parts.</summary>
    public static bool IsWhole => s_part.Value is not { Count: > 1 };

    /// <summary>The IDs of the cases here that have <paramref name="file"/>.</summary>
    public static IEnumerable<string> Cases(string file = MainDump) =>
        Root is { } root && Directory.Exists(root)
            ? Directory.EnumerateDirectories(root).Where(directory => System.IO.File.Exists(Path.Combine(directory, file))).Select(directory => Path.GetFileName(directory)).Order(StringComparer.Ordinal)
            : [];

    /// <summary>Cases as rows of a theory: <see cref="NoCase"/> alone when there are none.</summary>
    public static TheoryData<string> Rows(IEnumerable<string> ids) => ids.ToList() is [_, ..] some ? [.. some] : [NoCase];

    /// <summary>
    /// The IDs of the cases of one scenario or series that have <paramref name="file"/>, here and in other parts; the name
    /// alone when there are none. A test that asks for the file of one that is not here ends as <see cref="File"/> says.
    /// </summary>
    public static IReadOnlyList<string> CasesOf(string scenario, string file = MainDump) =>
        [.. Cases(file).Concat(s_part.Value?.Elsewhere ?? []).Where(id => id.StartsWith(scenario + ".", StringComparison.Ordinal)).Order(StringComparer.Ordinal).DefaultIfEmpty(scenario)];

    /// <summary>The main dump of a case; the test ends here when this corpus does not have it.</summary>
    public static string Dump(string id) => File(id, MainDump);

    /// <summary>The path of a file of a case, which may not exist; the test ends here when this corpus does not have the case.</summary>
    public static string File(string id, string file)
    {
        if (Root is not { } root || id == NoCase)
        {
            Assert.Skip($"Set {Variable} to a folder created by 'DumpMiner.Corpus generate'.");
            throw new InvalidOperationException("unreachable");
        }

        string? test = TestContext.Current.Test?.UniqueID; // null while xUnit lists a theory's rows
        if (Directory.Exists(Path.Combine(root, id)))
        {
            if (test is not null)
            {
                s_read.TryAdd(test, id);
            }

            return Path.Combine(root, id, file);
        }

        Assert.SkipWhen(s_part.Value is null, $"The corpus in {root} has no {id}.");
        Assert.SkipWhen(s_part.Value.Absent.Contains(id.Split('.')[0]), $"{id} is not generated on this system, or only on demand.");
        Assert.True(s_part.Value.Elsewhere.Contains(id), $"No part of the corpus has {id}.");
        string? other = null;
        Assert.False(test is not null && s_read.TryGetValue(test, out other), $"No part of the corpus has both {other} and {id}, so no job runs this test.");
        Assert.Skip($"{id} is in another part of the corpus.");
        throw new InvalidOperationException("unreachable");
    }

    /// <summary>A file of some case, for a test that takes any; it runs with the first part of the corpus only.</summary>
    public static string Any(string file = MainDump) => Some(1, file)[0];

    /// <summary>A file of several cases, for a test that takes any; it runs with the first part of the corpus only.</summary>
    public static string[] Some(int count, string file = MainDump)
    {
        Assert.SkipWhen(s_part.Value is { Index: > 1 }, "This test takes any dump, so it runs with the first part of the corpus.");
        string[] ids = [.. Cases(file).Take(count)];
        return ids.Length == count ? [.. ids.Select(id => File(id, file))] : [File(NoCase, file)];
    }

    private static Part? ReadPart()
    {
        if (Root is not { } root || Path.Combine(root, PartFile) is var path && !System.IO.File.Exists(path))
        {
            return null;
        }

        JsonNode part = JsonNode.Parse(System.IO.File.ReadAllText(path))!;
        return new Part(part["part"]!.GetValue<int>(), part["parts"]!.GetValue<int>(), Names("elsewhere"), Names("absent"));

        HashSet<string> Names(string property) => [.. part[property]!.AsArray().Select(static name => name!.GetValue<string>())];
    }

    private sealed record Part(int Index, int Count, HashSet<string> Elsewhere, HashSet<string> Absent);
}
