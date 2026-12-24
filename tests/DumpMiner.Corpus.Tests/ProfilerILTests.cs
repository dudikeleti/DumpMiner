// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The IL a CLR profiler gave the methods of the profiler scenarios, read from their dumps: whose it is, its bytes as the
/// profiler wrote them, the IL the module defines beside it, and the problems the check finds in each broken body; and
/// the IL a program emitted while it ran, which the runtime keeps in the same place.
/// </summary>
public sealed class ProfilerILTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_method_reads_with_the_il_the_runtime_compiles_and_whose_it_is(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario.StartsWith("profiler-rewritten-il", StringComparison.Ordinal), "Only the profiler scenarios replace IL.");
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrType type = TypeOf(session, corpusCase.Facts);
        foreach (JsonObject fact in Methods(corpusCase.Facts))
        {
            string name = fact["name"]!.GetValue<string>();
            MethodReport report = MethodReport.Read(session, MethodDescOf(session, type, fact));
            if (RuntimeILOf(session, report, fact) is not { } il)
            {
                continue;
            }

            MethodILOrigin origin = fact["replacement"]!.GetValue<string>() switch
            {
                "set-il-function-body" => MethodILOrigin.Profiler,
                "rejit" => MethodILOrigin.Rejit,
                _ => MethodILOrigin.Module,
            };
            Assert.True(origin == il.Origin, $"{name}: the IL is the {il.Origin}'s, not the {origin}'s.");
            // The profiler's body is its header, its code, then its exception clauses.
            string code = il.Header.Bytes + string.Concat(il.Instructions.Select(static i => i.Bytes));
            Assert.True(fact["il"] is null || fact["il"]!.GetValue<string>().StartsWith(code, StringComparison.Ordinal), $"{name}: the IL is not the body the profiler gave.");
            Assert.Equal(origin == MethodILOrigin.Rejit, il.RejitId is not null);
            if (fact["rejitId"] is { } rejit)
            {
                Assert.Equal(rejit.GetValue<int>(), il.RejitId);
            }

            if (fact["ilAddress"] is { } allocated)
            {
                // The profiler's allocation holds the header, then the code.
                int header = il.Header.Format == MethodBodyFormat.Tiny ? 1 : 12;
                Assert.Equal(Hex.Address(allocated.GetValue<ulong>() + (ulong)header), il.Address);
            }

            // Where the module's IL is not beside the profiler's, the IL says why, and never that it is the module's.
            Assert.True(origin == MethodILOrigin.Module || report.ModuleIL is not null || il.OriginNote is not null, $"{name}: no IL the module defines, and no word why.");
            Assert.DoesNotContain("no IL of its own", il.OriginNote ?? string.Empty, StringComparison.Ordinal);
            Assert.Equal(origin != MethodILOrigin.Module, report.ModuleIL is not null);
            Assert.Equal(MethodILOrigin.Module, report.ModuleIL?.Origin ?? MethodILOrigin.Module);
            Assert.NotEqual(il.Address, report.ModuleIL?.Address);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_check_finds_what_the_runtime_meets_in_each_broken_body_and_nothing_in_the_valid_ones(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario.StartsWith("profiler-rewritten-il", StringComparison.Ordinal), "Only the profiler scenarios replace IL.");
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrType type = TypeOf(session, corpusCase.Facts);
        foreach (JsonObject fact in Methods(corpusCase.Facts))
        {
            string name = fact["name"]!.GetValue<string>();
            MethodReport report = MethodReport.Read(session, MethodDescOf(session, type, fact));
            if (RuntimeILOf(session, report, fact) is not { } il)
            {
                continue;
            }

            ILCheck check = Assert.IsType<ILCheck>(report.ILCheck, exactMatch: true);
            ILProblem[] met = [.. check.Problems.Where(static p => p.Effect != ILProblemEffect.Unverifiable)];
            if (fact["valid"]!.GetValue<bool>())
            {
                Assert.True(met.Length == 0, $"{name}: the check finds {string.Join("; ", met.Select(static p => p.Message))}");
                continue;
            }

            // Where the runtime's metadata is not read, what a token the profiler added names is not checked.
            if (met.Length == 0 && il.MetadataChange is null or MetadataChange.Unread && fact["brokenByToken"]!.GetValue<bool>())
            {
                Assert.NotNull(il.MetadataNote);
                Assert.Contains("the runtime's copy of the module's metadata was not read", check.Limits, StringComparison.Ordinal);
                continue;
            }

            Assert.True(met.Length > 0, $"{name}: the check finds no problem in a broken body.");
            switch (fact["outcome"]!.GetValue<string>())
            {
                case "rejected":
                    string thrown = fact["exception"]!["type"]!.GetValue<string>();
                    Assert.True(
                        met.Any(p => p.Exception == thrown || (p.Effect == ILProblemEffect.Unresolved && p.Exception is null && thrown.StartsWith("System.Missing", StringComparison.Ordinal))),
                        $"{name}: no problem makes the runtime throw {thrown}: {string.Join("; ", met.Select(static p => $"{p.Code} {p.Exception}"))}");
                    break;
                case "threw" or "waiting":
                    // The JIT compiler accepted the body, which runs with a value of the wrong type.
                    Assert.Contains(met, static p => p.Effect == ILProblemEffect.TypeUnsafe);
                    break;
            }
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_references_a_profiler_added_are_named_where_the_runtime_metadata_is_read(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario.StartsWith("profiler-rewritten-il", StringComparison.Ordinal), "Only the profiler scenarios add references.");
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrType type = TypeOf(session, corpusCase.Facts);
        JsonObject uses = Assert.Single(Methods(corpusCase.Facts), static m => m["name"]!.GetValue<string>().EndsWith(".NewTokens", StringComparison.Ordinal));
        MethodIL il = Assert.IsType<MethodIL>(MethodReport.Read(session, MethodDescOf(session, type, uses)).IL, exactMatch: true);
        if (Version.Parse(corpusCase.Facts["runtimeVersion"]!.GetValue<string>()).Major < 11)
        {
            // Only .NET 11 and later describe the metadata the runtime changed, and where it keeps it.
            Assert.True(il.MetadataChange is null or MetadataChange.Unread, $"The runtime's metadata of a .NET 10 module reads as {il.MetadataChange}.");
            Assert.Contains("only .NET 11 and later", il.MetadataNote, StringComparison.OrdinalIgnoreCase);
            return;
        }

        Assert.Equal(MetadataChange.Read, il.MetadataChange);
        foreach (JsonObject reference in corpusCase.Facts["references"]!.AsArray().Select(static r => r!.AsObject()).Where(static r => r["table"]!.GetValue<string>() == "MemberRef"))
        {
            string token = ILNames.Token(reference["token"]!.GetValue<int>());
            if (il.Instructions.FirstOrDefault(i => i.Token == token) is { } instruction)
            {
                string member = reference["name"]!.GetValue<string>();
                Assert.Contains($"::{member[(member.LastIndexOf('.') + 1)..]}(", instruction.Operand, StringComparison.Ordinal);
            }
        }

        Assert.Contains(il.Instructions, static i => i.OpCode == "ldstr");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_catch_of_a_type_a_profiler_added_shows_its_name_or_its_token(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario.StartsWith("profiler-rewritten-il", StringComparison.Ordinal), "Only the profiler scenarios add references.");
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrType type = TypeOf(session, corpusCase.Facts);
        JsonObject added = Assert.Single(corpusCase.Facts["references"]!.AsArray().Select(static r => r!.AsObject()), static r => r["name"]?.GetValue<string>() == "System.Exception");
        string token = ILNames.Token(added["token"]!.GetValue<int>());
        foreach (string name in (string[])[".NewCatchType", ".BranchOutOfTry"])
        {
            JsonObject fact = Assert.Single(Methods(corpusCase.Facts), m => m["name"]!.GetValue<string>().EndsWith(name, StringComparison.Ordinal));
            MethodReport report = MethodReport.Read(session, MethodDescOf(session, type, fact));
            MethodIL il = Assert.IsType<MethodIL>(report.IL, exactMatch: true);
            ExceptionClause clause = Assert.Single(il.ExceptionClauses);

            Assert.Equal(token, clause.ClassToken);
            Assert.Equal(il.MetadataChange == MetadataChange.Read ? "[System.Private.CoreLib]System.Exception" : token, clause.CatchType);
            if (il.MetadataChange != MetadataChange.Read)
            {
                Assert.Contains(token, report.ILCheck?.Limits, StringComparison.Ordinal);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void IL_the_program_emitted_while_it_ran_is_its_modules_own_and_the_check_finds_nothing_in_it(string id)
    {
        // The runtime keeps the IL of a module emitted with Reflection.Emit where it keeps a profiler's bodies.
        var corpusCase = CorpusCase.Load(id);
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = Assert.IsType<ClrRuntime>(session.Runtime);
        ClrMethod[] emitted = [.. runtime.Threads
            .SelectMany(static t => t.EnumerateStackTrace().Take(ClrMapping.MaxFrames))
            .Select(static f => f.Method)
            .OfType<ClrMethod>()
            .Where(static m => m.MethodDesc != 0 && (m.MetadataToken & 0xFFFFFF) != 0 && m.Type.Module.IsDynamic)
            .DistinctBy(static m => m.MethodDesc)];
        Assert.SkipWhen(emitted.Length == 0, "No thread runs a method of a module the program emitted.");
        foreach (ClrMethod method in emitted)
        {
            MethodReport report = MethodReport.Read(session, method.MethodDesc);
            if (report.IL is not { Origin: not null } il)
            {
                // Without the runtime's data access library, where the IL comes from is not known.
                continue;
            }

            Assert.Equal((MethodILOrigin.Module, MethodBodyReader.EmittedNote), (il.Origin, il.OriginNote));
            Assert.Null(report.ModuleIL);
            ILProblem[] met = [.. report.ILCheck?.Problems.Where(static p => p.Effect != ILProblemEffect.Unverifiable) ?? []];
            Assert.True(met.Length == 0, $"{method.Signature}: the check finds {string.Join("; ", met.Select(static p => p.Message))}");
        }
    }

    // The IL the method runs; null where the dump lacks it, which the report must say, as Windows heap dumps of .NET 10
    // leave out the runtime's copy of a ReJIT body.
    private static MethodIL? RuntimeILOf(DumpSession session, MethodReport report, JsonObject fact)
    {
        if (report.IL is { } il)
        {
            return il;
        }

        string name = fact["name"]!.GetValue<string>();
        Assert.True(fact["replacement"]!.GetValue<string>() != "none", $"{name}: the module's IL was not read: {report.ILNote}");
        Assert.Contains("and the dump lacks that IL at", report.ILNote, StringComparison.Ordinal);
        if (fact["ilAddress"] is { } allocated)
        {
            Assert.True(session.ReadWithImages(allocated.GetValue<ulong>(), new byte[1]) == 0, $"{name}: the dump holds the profiler's body, which was not read: {report.ILNote}");
        }

        Assert.Null(report.ILCheck);
        return null;
    }

    private static IEnumerable<JsonObject> Methods(JsonObject facts) => facts["methods"]!.AsArray().Select(static m => m!.AsObject());

    private static ClrType TypeOf(DumpSession session, JsonObject facts)
    {
        ClrRuntime runtime = Assert.IsType<ClrRuntime>(session.Runtime);
        string name = facts["type"]!.GetValue<string>();
        return Assert.Single(runtime.EnumerateModules().Select(m => m.GetTypeByName(name)).OfType<ClrType>());
    }

    // ClrMD lists only the methods the runtime prepared; the module's map of its definitions has every loaded one.
    private static ulong MethodDescOf(DumpSession session, ClrType type, JsonObject fact)
    {
        DacProcess dac = Assert.IsType<DacProcess>(session.Dac, exactMatch: true);
        ulong methodDesc = dac.MethodDescOf(type.Module.Address, (uint)fact["token"]!.GetValue<int>(), type.MethodTable);
        Assert.True(methodDesc != 0, $"{fact["name"]}: the module maps no method descriptor to its token.");
        return methodDesc;
    }
}
