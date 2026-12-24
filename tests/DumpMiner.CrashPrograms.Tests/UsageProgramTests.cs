// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Tests;

/// <summary>
/// Checks that the lists of the usage programs name all the code there is, which a reader of their IL finds, and that the
/// two builds do the same.
/// </summary>
[Collection(ProgramRuns.Name)]
public sealed class UsageProgramTests
{
    private static readonly string[] Builds = ["debug", "release"];

    public static TheoryData<string, string> All => [.. from build in Builds from program in Create(build) select (build, program.Name)];

    [Theory]
    [MemberData(nameof(All))]
    public void The_lists_name_every_method_that_reads_sets_or_makes(string build, string name)
    {
        UsageProgram program = Create(build).Single(p => p.Name == name);
        MemberCode code = MemberCode.Of(program);

        Assert.Equal(code.Uses.Where(u => u != Name(program.Label.Method)), Names(program.Uses.Select(static u => u.Method)));
        Assert.Equal(code.Sets, Names(program.Sets.Select(static s => s.Method)));
        Assert.Equal(code.Makes, Names(program.Makes.Select(static m => m.Method)));
    }

    /// <summary>The label of a piece of code is what it does when it runs, and that is the same however it was compiled.</summary>
    [Theory]
    [MemberData(nameof(All))]
    public void Running_the_code_gives_the_same_labels_in_each_build(string build, string name)
    {
        string[] labels = Labels(build);

        Assert.Equal(Labels("release"), labels);
        Assert.Equal(labels, Labels(build));

        string[] Labels(string of)
        {
            UsageProgram program = Create(of).Single(p => p.Name == name);
            return
            [
                .. program.Uses.Select(u => $"{u.Method} throws: {u.Throws()}"),
                .. program.Sets.Select(static s => $"{s.Method} leaves nothing: {s.LeavesNothing()}"),
                .. program.Makes.Select(static m => $"{m.Method} makes without: {m.LeavesNothing()}"),
            ];
        }
    }

    private static string[] Names(IEnumerable<string> methods) => [.. methods.Select(Name).Order(StringComparer.Ordinal)];

    private static string Name(string method) => SourceMethod.WithoutTypeArguments(method);

    private static IReadOnlyList<UsageProgram> Create(string build) => (build == "debug" ? CrashCatalog.Debug : CrashCatalog.Release).CreateUsages();
}
