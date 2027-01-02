// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Analysis;
using DumpMiner.Code;
using DumpMiner.Dumps;
using DumpMiner.Evaluation;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>What the analysis finds of the code that sets and uses a member, against what the code did when the living process ran it.</summary>
public sealed class MemberUsageTests
{
    /// <summary>
    /// The least share of a dump's crashes, by how their code was compiled, whose missing value must lead to an answer: what
    /// nothing is known of cannot be searched for.
    /// </summary>
    private static readonly Dictionary<string, double> Floors = new(StringComparer.Ordinal)
    {
        ["crash-usages-debug"] = 0.80,
        ["crash-usages-release"] = 0.80,
        ["crash-usages-optimized"] = 0.60,
        ["crash-usages-hot"] = 0.60,
    };

    // Searching the code for every field takes an hour. One in so many, of the program's and of .NET's own, finds the same mistakes.
    private const int ProgramFields = 11;
    private const int FrameworkFields = 499;

    public static TheoryData<string> Cases => CorpusCase.CrashIds("crash-usages-");

    // And a program of .NET Framework, whose own library is another one.
    public static TheoryData<string> OneBuild => [.. CorpusCase.CrashIds("crash-usages-release"), .. CorpusCase.IdsOf("wpf-sync-over-async").Where(static id => id.EndsWith(".net48", StringComparison.Ordinal))];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_code_that_fails_without_the_value_is_found_and_no_other(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        EvaluationReport evaluation = Evaluator.Evaluate(
            [new Evaluation.CorpusCase(corpusCase.Directory, corpusCase.Parsed)],
            (_, cancellationToken) => AnalysisRunner.CreateDefault().Analyze(corpusCase.DumpPath, new AnalysisOptions { Dump = corpusCase.OpenOptions, RuleIds = new HashSet<string> { "DM0016" } }, cancellationToken),
            ToolInfo.Current,
            Cancellation);

        CaseResult result = Assert.Single(evaluation.Cases);
        Assert.Null(result.Error);
        CrashResult[] crashes = [.. result.Crashes.Where(static c => c.Usage is not null)];
        CrashResult[] answered = [.. crashes.Where(static c => !c.Usage!.Silent)];

        // A program that is held out measures the analysis only as long as nobody has read what the analysis says of it.
        Assert.Empty(answered.SelectMany(static c => c.Usage!.Wrong.Concat(c.Usage.MakersWrong).Select(m => c.HeldOut ? "a program held out" : $"{c.Program}: {m}")));
        Assert.Empty(answered.SelectMany(static c => c.Usage!.SettersMissed.Concat(c.Usage.WritersMissed).Select(m => c.HeldOut ? "a program held out" : $"{c.Program}: {m} not found")));

        // Registers and arguments are read on x64 only, so elsewhere much of the code says too little to name a value.
        if (corpusCase.Architecture == "x64")
        {
            Assert.True(answered.Length >= Floors[corpusCase.Scenario] * crashes.Length, $"Only {answered.Length} of {crashes.Length} have an answer.");
            Check(heldOut: false, 0.90);
            Check(heldOut: true, 0.80);
        }

        void Check(bool heldOut, double floor)
        {
            UsageResult[] usages = [.. answered.Where(c => c.HeldOut == heldOut).Select(static c => c.Usage!)];
            int uses = usages.Sum(static u => u.Unchecked.Count);
            int found = usages.Sum(static u => u.Unchecked.Intersect(u.Reported).Count());
            Assert.True(found >= floor * uses, $"Only {found} of {uses} uses are found{(heldOut ? " of the programs held out" : "")}.");
        }
    }

    /// <summary>Another disassembler reads the same IL: both must see every place that stores to a field, and no other.</summary>
    [Theory]
    [MemberData(nameof(OneBuild))]
    public void Every_place_that_sets_a_field_is_found_and_no_other(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation);
        ClrRuntime runtime = session.Runtime!;
        var code = new CodeReader(session, runtime);
        List<string> wrong = [];
        int fields = 0;
        foreach (ClrModule module in runtime.EnumerateModules().Where(m => !m.IsDynamic && code.Reader(m) is not null).DistinctBy(static m => m.Address))
        {
            if (code.Sources(module).Image() is not (var image, _) || code.Reader(module) is not { } reader)
            {
                continue;
            }

            Dictionary<string, FieldStores> stores = FieldStores.Of(CodeTarget.FileName(module), image, Cancellation);
            int step = MemberScan.IsProgram(module) ? ProgramFields : FrameworkFields;
            foreach (FieldDefinitionHandle handle in reader.FieldDefinitions.Where((_, i) => i % step == 0))
            {
                if ((reader.GetFieldDefinition(handle).Attributes & System.Reflection.FieldAttributes.Literal) != 0 || code.Defined(module, reader, handle) is not { } field)
                {
                    continue;
                }

                fields++;
                string name = Name(reader, reader.GetFieldDefinition(handle));
                MemberTarget target = MemberTarget.Of(code, field);
                FieldStores expected = stores.GetValueOrDefault(name) ?? new FieldStores();

                // Of a property that only writes the field, the calls of its setter are the places.
                HashSet<(int Method, int Offset)> found =
                [
                    .. MemberUsages.Find(session, runtime, code, target, Cancellation).Stores.Where(s => s.Flow.Method.Module.Address == module.Address && (s.Flow.CallAt(s.At) is not { } call || !target.IsReached(call.Method)))
                        .Select(static s => (s.Flow.Method.Token, s.Flow.Method.Operations[s.At].Offset)),
                ];
                wrong.AddRange(expected.Certain.Except(found).Where(p => !target.IsAccessor(module, MetadataTokens.MethodDefinitionHandle(p.Method & 0xFFFFFF))).Select(p => $"{name} not found in {p.Method:x8} at {p.Offset:x}"));
                wrong.AddRange(found.Except(expected.Certain).Except(expected.Possible).Select(p => $"{name} found in {p.Method:x8} at {p.Offset:x}"));
            }
        }

        Assert.Empty(wrong);
        Assert.True(fields > (corpusCase.IsNetFramework ? 20 : 50), $"Only {fields} fields.");
    }

    private static string Name(MetadataReader reader, FieldDefinition field) => $"{Name(reader, field.GetDeclaringType())}.{reader.GetString(field.Name)}";

    private static string Name(MetadataReader reader, TypeDefinitionHandle handle)
    {
        TypeDefinition type = reader.GetTypeDefinition(handle);
        return type.GetDeclaringType() is { IsNil: false } outer ? $"{Name(reader, outer)}/{reader.GetString(type.Name)}"
            : type.Namespace.IsNil ? reader.GetString(type.Name)
            : $"{reader.GetString(type.Namespace)}.{reader.GetString(type.Name)}";
    }
}
