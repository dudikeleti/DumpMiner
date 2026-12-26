// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using DumpMiner.CrashContract;
using DumpMiner.PracticeDump;

namespace DumpMiner.CrashPrograms.Tests;

/// <summary>
/// Checks the label of each crash program against the runtime, without DumpMiner: the program throws what the label says
/// where it says, other null values near the statement do not matter, and with the labelled value alone set the same run
/// finishes.
/// </summary>
[Collection(ProgramRuns.Name)]
public sealed partial class CrashProgramTests
{
    private const string Programs = "DumpMiner.CrashPrograms.";

    private static readonly string[] Builds = ["debug", "release", "practice"];

    public static TheoryData<string, string> All => [.. from build in Builds from program in Create(build) select (build, program.Name)];

    [Fact]
    public void BothBuildsHaveTheSamePrograms()
    {
        IReadOnlyList<CrashProgram> release = Create("release");

        Assert.Equal(release.Select(static p => p.Name), Create("debug").Select(static p => p.Name));
        Assert.Equal(release.Count, release.Select(static p => p.Name).Distinct().Count());
        Assert.All(release, static p => Assert.Matches("^[a-z]+(-[a-z]+)*$", p.Name));
        Assert.All(release, static p => Assert.Equal(p.GetType().Namespace!.StartsWith(Programs, StringComparison.Ordinal), !p.Label.Method.StartsWith("System.", StringComparison.Ordinal)));
    }

    [Fact]
    public void EachLabelNamesOneKey() => Assert.All(Create("release"), static p =>
    {
        Assert.Equal(p.Label.IsTrap ? 0 : 1, p.Label.Sources.Count(static s => s.Key));
        Assert.Equal(p.Label.IsTrap, p.Label.Value == MissingValue.None);
        Assert.Equal(p.Label.IsTrap, p.Name.StartsWith("trap-", StringComparison.Ordinal));
    });

    [Theory]
    [MemberData(nameof(All))]
    public void ItThrowsWhatTheLabelSaysWhereItSays(string build, string name)
    {
        CrashProgram program = Arranged(build, name);

        AssertCrashes(program);
    }

    [Theory]
    [MemberData(nameof(All))]
    public void OtherMissingValuesDoNotMatter(string build, string name)
    {
        CrashProgram program = Arranged(build, name);
        program.RepairDecoys();

        AssertCrashes(program);
    }

    [Theory]
    [MemberData(nameof(All))]
    public void WithTheLabelledValueItFinishes(string build, string name)
    {
        CrashProgram program = Arranged(build, name);
        ObjectSlots before = ObjectSlots.Of(program);
        program.Repair();
        IReadOnlyList<string> written = before.ChangedIn(ObjectSlots.Of(program));

        // Twice: the warmed-up dumps run a repaired program many times.
        program.Run();
        program.Run();

        if (program.RepairWritesTheValue && !program.Label.IsTrap)
        {
            string slot = Assert.Single(written);
            Assert.Contains(slot, program.Label.Sources.SelectMany(static s => s.OrAs.Prepend(s)).Select(static s => WithoutTypeArguments(s.Name)));
        }
    }

    private static void AssertCrashes(CrashProgram program)
    {
        Exception thrown = Assert.ThrowsAny<Exception>(program.Run);

        Assert.Equal(program.Label.Exception, thrown.GetType().FullName);
        string frame = new StackTrace(thrown).GetFrames()
            .Select(static f => DiagnosticMethodInfo.Create(f))
            .Where(m => m is not null && new AssemblyName(m.DeclaringAssemblyName).Name == program.Code.GetName().Name)
            .Select(static m => SourceMethod($"{m!.DeclaringTypeName}.{m.Name}"))
            .First(m => !program.Label.Sources.Any(s => s is { Kind: SourceKind.Argument, Key: false } && s.Method == m) && !m.EndsWith(".Fail", StringComparison.Ordinal));
        Assert.Contains(frame, new[] { program.Label.Method, program.Label.InlinedInto });
    }

    private static CrashProgram Arranged(string build, string name)
    {
        CrashProgram program = Create(build).Single(p => p.Name == name);
        program.Arrange();
        return program;
    }

    private static IReadOnlyList<CrashProgram> Create(string build)
    {
        if (build == "practice")
        {
            return [new TeaShopProgram()];
        }

        CrashCatalog catalog = build == "debug" ? CrashCatalog.Debug : CrashCatalog.Release;
        return [.. catalog.CreatePrograms(), .. catalog.CreateCompared(), .. catalog.CreateUsages()];
    }

    // The state machine of an async method or an iterator runs its code: the label has the method's own name.
    private static string SourceMethod(string method) => StateMachine().Replace(WithoutTypeArguments(method), ".$1");

    internal static string WithoutTypeArguments(string name) => TypeArguments().Replace(name, string.Empty);

    [GeneratedRegex(@"\+<(\w+)>d__\d+\.MoveNext$")]
    private static partial Regex StateMachine();

    [GeneratedRegex(@"`\d+|(?<=\w)<[A-Z]\w*(, [A-Z]\w*)*>(?=\.)")]
    private static partial Regex TypeArguments();
}
