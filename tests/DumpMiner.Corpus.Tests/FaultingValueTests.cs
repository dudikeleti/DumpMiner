// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Code;
using DumpMiner.Dumps;
using DumpMiner.Evaluation;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>What was null or zero, in whole dumps and in minidumps.</summary>
public sealed class FaultingValueTests : FaultingValueChecks
{
    [Theory]
    [MemberData(nameof(Cases))]
    public void An_error_in_the_search_costs_only_the_value_and_is_told(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Architecture == "x64", "Registers and arguments are read on x64 only.");
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;

        // Without source lines the search fails once it has found something.
        var values = new FaultingValues(session, runtime, null!);
        Assert.Contains(
            runtime.Threads.Select(static t => (Thread: t, Exception: t.CurrentException)).Where(static t => t.Exception is not null),
            t => values.Of(t.Exception!, t.Thread) is null && values.ErrorOf(Hex.Address(t.Exception!.Address)) == nameof(NullReferenceException));
    }

    // The search goes from a value to where the code stored it, and on from there. Where that leads back, as in a method that goes on
    // with the next node in the variable that had the first, it once ended with the stack, and the process with it.
    [Theory]
    [MemberData(nameof(Cases))]
    public void What_was_null_is_found_with_little_of_the_stack(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        List<string?> found = Expressions();
        List<string?> foundWithLess = [];
        Exception? error = null;
        var thread = new Thread(() => error = Record.Exception(() => foundWithLess = Expressions()), maxStackSize: 512 * 1024);
        thread.Start();
        thread.Join();

        Assert.Null(error);
        Assert.True(found.SequenceEqual(foundWithLess), "Another value is named with a small stack.");

        List<string?> Expressions()
        {
            using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, cancellationToken);
            ClrRuntime runtime = session.Runtime!;
            using var sources = new SourceLines(session);
            var values = new FaultingValues(session, runtime, sources);
            return [.. runtime.Threads.Where(static t => t.CurrentException is not null).Select(t => values.Of(t.CurrentException!, t)?.Expression)];
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void What_was_null_is_never_named_wrong_and_mostly_named_right(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);

        List<CrashResult> crashes = [.. Score(corpusCase, corpusCase.DumpPath).Where(static c => !c.Trap)];

        // Registers and arguments are read on x64 only, so elsewhere much of the code says too little to name a value.
        if (crashes.Count > 0 && corpusCase.Architecture == "x64")
        {
            bool hasPartOfTheCode = OperatingSystem.IsWindows() && corpusCase.RuntimeMajorVersion is 8 or 10;
            AssertNamed(corpusCase, crashes, hasPartOfTheCode ? WithPartOfTheCode(corpusCase) : [Floors]);

            // Since .NET 10 the compiler leaves out an object that only hands another one on, and the check of that one with it.
            string left = string.Join("; ", crashes.Where(static c => c.Program.StartsWith("VariableShapes.OutOfNewObject", StringComparison.Ordinal) && c.Verdict != CrashVerdict.Right).Select(static c => $"{c.Program} {c.Verdict}"));
            Assert.True(left.Length == 0 || hasPartOfTheCode || corpusCase.RuntimeMajorVersion < 10, left);
        }
    }

    // Without the heap the dump shows fewer of the values, but what it does show is no other value. The code and what the runtime
    // keeps of the types are mostly there, so most crashes are named; Windows leaves more of both out.
    [Theory]
    [MemberData(nameof(Variants))]
    public void What_was_null_is_never_named_wrong_on_a_dump_without_the_heap(string id)
    {
        (CorpusCase corpusCase, DumpVariant variant) = CorpusCase.LoadVariant(id);

        IReadOnlyList<CrashResult> crashes = Score(corpusCase, variant.Path);

        AssertSame(corpusCase, crashes);
        if (OperatingSystem.IsLinux() && corpusCase.Architecture == "x64")
        {
            AssertNamed(corpusCase, [.. crashes.Where(static c => !c.Trap)], [FloorsWithoutTheHeap]);
        }
    }
}
