// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Rules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>What frames hold in a dump that lacks the GC information of code compiled at run time, as those that .NET 10 writes on Windows do.</summary>
public sealed class FrameReferencesTests
{
    private static readonly string[] Scenarios = ["journal-in-main", "colliding-hash-methods", "colliding-struct-keys"];

    public static TheoryData<string, bool> ReportedCases => [.. from id in Scenarios.SelectMany(CorpusCase.IdsOf) from choice in (bool[])[true, false] select (id, choice)];

    public static TheoryData<string> LookUpCases => [.. CorpusCase.IdsOf("colliding-struct-keys")];

    public static TheoryData<string> SharedCases => [.. CorpusCase.IdsOf("live-calls")];

    public static TheoryData<string> RetentionCases => [.. CorpusCase.IdsOf("retention-in-use")];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <param name="id">The case.</param>
    /// <param name="start">Whether the dump still has the first bytes of the information, which say how large the code is.</param>
    [Theory]
    [MemberData(nameof(ReportedCases))]
    public void The_rules_find_the_same_where_the_runtime_cannot_tell_what_a_frame_holds(string id, bool start)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux core only.");
        CorpusCase corpusCase = CorpusCase.Load(id);
        string copy = Path.Combine(Path.GetTempPath(), $"dumpminer-{Guid.NewGuid():N}.dmp");
        try
        {
            File.Copy(corpusCase.DumpPath, copy);
            DumpMemory.Hide(copy, GCInformation(corpusCase, start));
            using (var session = DumpSession.Open(copy, corpusCase.OpenOptions, Cancellation))
            {
                Assert.Contains(
                    session.Runtime!.Threads.SelectMany(static t => ThreadWalk.Frames(t)).Where(static f => f.Method is not null),
                    f => start
                        ? GcInfoHeader.Of(session, session.Runtime!, f.InstructionPointer) is { Reading.Missing: true }
                        : session.Dac!.CodeHeaderAt(f.InstructionPointer) is null);
            }

            string[] expected = Findings(corpusCase, corpusCase.DumpPath, "DM0101", "DM0109");
            Assert.NotEmpty(expected);
            Assert.Equal(expected, Findings(corpusCase, copy, "DM0101", "DM0109"));
        }
        finally
        {
            File.Delete(copy);
        }
    }

    // What a loop went through stays in the frame after the loop, as do the registers it used. Only GC information tells
    // that the method is done with it.
    [Theory]
    [MemberData(nameof(SharedCases))]
    public void What_a_method_is_done_with_hides_nothing_that_holds_it(string id)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "Only a Linux core and a Windows minidump can be written to.");
        var corpusCase = CorpusCase.Load(id);
        (string type, string member) = OpenDump.SplitMember(corpusCase.Facts["heldIn"]!.GetValue<string>());
        string copy = Path.Combine(Path.GetTempPath(), $"dumpminer-{Guid.NewGuid():N}.dmp");
        try
        {
            ulong switchboard;
            ulong calls;
            using (var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation))
            {
                ClrRuntime runtime = session.Runtime!;
                ClrObject holder = runtime.Heap.EnumerateObjects().Single(o => o.Type?.Name == type);
                (switchboard, calls) = (holder.Address, holder.ReadObjectField(member).Address);
                int transcriber = corpusCase.Facts["threads"]![0]!.GetValue<int>();
                ClrStackFrame frame = ThreadWalk.Frames(runtime.Threads.Single(t => t.ManagedThreadId == transcriber)).First(f => f.Method?.Type.Name == type);
                File.Copy(corpusCase.DumpPath, copy);
                DumpMemory.Write(copy, frame.StackPointer + (ulong)FrameReferences.HomeOfArguments(runtime.DataTarget.DataReader), calls);
            }

            if (OperatingSystem.IsLinux())
            {
                DumpMemory.Hide(copy, GCInformation(corpusCase, start: true));
            }

            using var changed = DumpSession.Open(copy, corpusCase.OpenOptions, Cancellation);
            var heap = new HeapGraph(changed.Runtime!, Cancellation, session: changed);

            Assert.True(heap.HasSingleReferrer(calls));
            Assert.Equal(
                corpusCase.Facts["threads"]!.AsArray().Select(static t => HeapGraph.StackRootName(t!.GetValue<int>())),
                heap.RootReferences.Where(r => r.Kind == RootKind.Stack && r.Object == switchboard).Select(static r => r.Name).Order());
        }
        finally
        {
            File.Delete(copy);
        }
    }

    // A frame can hold the address of an object that has moved since, where another one now is: here a part of the document
    // that Sheet.Current has, which leads to all of it.
    [Theory]
    [MemberData(nameof(RetentionCases))]
    public void A_word_that_a_frame_may_be_done_with_takes_nothing_from_the_field_that_leads_to_the_object(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux core only.");
        var corpusCase = CorpusCase.Load(id);
        string copy = Path.Combine(Path.GetTempPath(), $"dumpminer-{Guid.NewGuid():N}.dmp");
        try
        {
            ulong attribute;
            using (var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation))
            {
                ClrRuntime runtime = session.Runtime!;
                attribute = runtime.Heap.EnumerateObjects().Last(static o => o.Type?.Name == "System.Xml.Linq.XAttribute" && !o.ReadObjectField("parent").IsNull).Address;
                ClrStackFrame frame = runtime.Threads.SelectMany(static t => ThreadWalk.Frames(t)).First(static f => f.Method is { Name: "Arrange" or "Run" } method && method.Type.Name!.StartsWith("DumpMiner.Corpus.", StringComparison.Ordinal));
                File.Copy(corpusCase.DumpPath, copy);
                DumpMemory.Write(copy, frame.StackPointer, attribute);
            }

            DumpMemory.Hide(copy, GCInformation(corpusCase, start: true));

            using (var changed = DumpSession.Open(copy, corpusCase.OpenOptions, Cancellation))
            {
                HeapRoot left = Assert.Single(new HeapGraph(changed.Runtime!, Cancellation, session: changed).RootReferences, r => r.Object == attribute);
                Assert.Equal((RootKind.Stack, true), (left.Kind, left.MayBeLeft));

                // Who may hold the object is listed all the same.
                using RootIndex index = RootIndex.Build(changed, Cancellation);
                Assert.Equal(left.Name, Assert.Single(index.Referrers(attribute, new ReferrerOptions(), Cancellation).Roots!).Name);
            }

            string[] expected = Findings(corpusCase, corpusCase.DumpPath, "DM0102");
            Assert.Equal(3, expected.Length);
            Assert.Equal(expected, Findings(corpusCase, copy, "DM0102"));
        }
        finally
        {
            File.Delete(copy);
        }
    }

    // The runtime itself never stops code at such an instruction, so what it says of the frame there is not all that it holds.
    // A dump rarely finds a thread at one: the thread of a copy is moved there, a few instructions on in the same method.
    [Theory]
    [MemberData(nameof(LookUpCases))]
    public void A_look_up_is_found_where_the_runtime_would_not_stop_it(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && RuntimeInformation.OSArchitecture == Architecture.X64, "A thread is moved in an x64 Linux core only.");
        var corpusCase = CorpusCase.Load(id);
        JsonNode table = corpusCase.Facts["tables"]!.AsArray().Single(static t => t!["lookUp"] is not null)!;
        string copy = Path.Combine(Path.GetTempPath(), $"dumpminer-{Guid.NewGuid():N}.dmp");
        try
        {
            File.Copy(corpusCase.DumpPath, copy);
            Assert.SkipUnless(MovedTo(corpusCase, copy, table["thread"]!.GetValue<int>(), table["lookUp"]!.GetValue<string>()), "The runtime can stop the look-up anywhere.");
            Assert.Equal(Findings(corpusCase, corpusCase.DumpPath), Findings(corpusCase, copy));
        }
        finally
        {
            File.Delete(copy);
        }
    }

    // Moves a thread to an instruction after its own where the runtime does not say what the code holds. Not to the end of a
    // method, which is no such place but looks like one: the caller cannot be found from there with the registers given.
    private static bool MovedTo(CorpusCase corpusCase, string copy, int threadId, string lookUp)
    {
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation);
        ClrThread thread = Thread(session);

        // The table's own method, unless that became a part of the program's.
        ClrStackFrame? frame = ThreadWalk.Frames(thread, includeContext: true)
            .FirstOrDefault(f => f.Method is { } method && (method.Name == nameof(Dictionary<,>.TryGetValue) || ClrMapping.MethodName(method) == lookUp));
        if (frame is null || GcInfoHeader.Of(session, session.Runtime!, frame.InstructionPointer) is not ({ Header: { } gc }, var at))
        {
            return false;
        }

        AMD64Context context = MemoryMarshal.Read<AMD64Context>(frame.Context);
        for (uint offset = at; offset < gc.CodeLength; offset++)
        {
            if (!gc.ReportsRunningCodeAt(offset) && gc.ReportsRunningCodeAt(offset - 1))
            {
                DumpMemory.MoveThread(copy, thread.OSThreadId, frame.InstructionPointer + offset - at, frame.StackPointer, (context.Rbx, context.Rbp, context.R12, context.R13, context.R14, context.R15));
                using var moved = DumpSession.Open(copy, corpusCase.OpenOptions, Cancellation);
                if (Callers(Thread(moved)).SequenceEqual(Callers(thread)))
                {
                    return true;
                }
            }
        }

        return false;

        ClrThread Thread(DumpSession session) => session.Runtime!.Threads.Single(t => t.ManagedThreadId == threadId);

        IEnumerable<ulong> Callers(ClrThread thread) => ThreadWalk.Frames(thread).Where(f => f.StackPointer > frame.StackPointer).Select(static f => f.InstructionPointer);
    }

    private static string[] Findings(CorpusCase corpusCase, string dump, params IEnumerable<string> rules) =>
    [
        .. AnalysisRunner.CreateDefault().Analyze(dump, new AnalysisOptions { Dump = corpusCase.OpenOptions, RuleIds = rules.ToHashSet() }, Cancellation)
            .Findings.Select(static f => $"{f.RuleId} {f.Severity} {f.Confidence} {f.Message.Text}"),
    ];

    // A byte of the GC information of each method compiled at run time that a stack shows. Without the first one the
    // runtime's library reads none of it, and does not tell where the method's code starts either. It reads words of eight
    // bytes, and with the first of them alone it knows the size of the code, but not where the code keeps references.
    internal static List<(ulong Start, ulong End)> GCInformation(CorpusCase corpusCase, bool start)
    {
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation);
        return
        [
            .. session.Runtime!.Threads.SelectMany(static t => ThreadWalk.Frames(t)).Where(static f => f.Method is not null)
                .Select(f => session.Dac!.CodeHeaderAt(f.InstructionPointer)).OfType<DacCodeHeader>()
                .Where(static h => h.Kind == DacJitKind.Jit).Select(h => start ? (h.GCInfo & ~7UL) + 8 : h.GCInfo).Distinct().Select(static at => (at, at + 1)),
        ];
    }
}
