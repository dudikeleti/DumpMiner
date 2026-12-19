// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The metadata report of a corpus dump's modules must list what System.Reflection.Metadata reads from the module's file,
/// token for token, and name the method tables and method descriptors the runtime has for them.
/// </summary>
public sealed class MetadataReportTests
{
    private const string Ledger = "DumpMiner.Corpus.Scenarios.Banking.Ledger";

    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_program_lists_every_type_its_file_defines_with_the_runtime_s_method_tables(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = Assert.IsType<ClrRuntime>(session.Runtime);
        ClrModule module = ProgramModule(runtime);
        using PEReader pe = OpenFile(module);
        MetadataReader metadata = pe.GetMetadataReader();

        MetadataReport report = MetadataReport.Read(session, FileName(module), new MetadataOptions { Top = 0 }, TestContext.Current.CancellationToken);

        Assert.Null(report.ReasonCode);
        MetadataTypeList types = Assert.IsType<MetadataTypeList>(report.Types);
        Assert.Equal(metadata.TypeDefinitions.Count, types.Total);
        Assert.Equal(metadata.TypeDefinitions.Select(static h => Token(MetadataTokens.GetToken(h))), types.Items.Select(static t => t.Token));
        Assert.Equal(metadata.GetGuid(metadata.GetModuleDefinition().Mvid).ToString(), report.Module!.Mvid);
        Assert.Equal(
            metadata.AssemblyReferences.Select(h => metadata.GetString(metadata.GetAssemblyReference(h).Name)),
            report.References!.Select(static r => r.Name));
        Assert.All(types.Items.Where(static t => t.MethodTable is not null), entry =>
        {
            ClrType? type = runtime.GetTypeByMethodTable(Address(entry.MethodTable!));
            Assert.NotNull(type);
            Assert.Equal(entry.Token, Token(type.MetadataToken));
            Assert.Equal(module.Address, type.Module.Address);
        });
        Assert.Contains(types.Items, static t => t.MethodTable is not null);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_type_lists_every_member_its_file_defines(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario == "deadlock", "Only the deadlock scenario runs Ledger.Transfer.");
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = Assert.IsType<ClrRuntime>(session.Runtime);
        ClrModule module = ProgramModule(runtime);
        using PEReader pe = OpenFile(module);
        MetadataReader metadata = pe.GetMetadataReader();
        MetadataTypeList all = MetadataReport.Read(session, FileName(module), new MetadataOptions { Top = 0 }, TestContext.Current.CancellationToken).Types!;

        // Every tenth type, and the one on the deadlocked stacks.
        foreach (MetadataTypeEntry entry in all.Items.Where((t, i) => i % 10 == 0 || t.Name == Ledger))
        {
            MetadataType type = MetadataReport.Read(session, $"{FileName(module)}!{entry.Token}", cancellationToken: TestContext.Current.CancellationToken).Type!;
            TypeDefinition definition = metadata.GetTypeDefinition(MetadataTokens.TypeDefinitionHandle(MetadataTokens.GetRowNumber(MetadataTokens.EntityHandle(Value(entry.Token)))));
            Assert.Equal(entry.Name, type.Name);
            Assert.Equal(entry.MethodTable, type.MethodTable);
            Assert.Equal(definition.GetFields().Select(static h => Token(MetadataTokens.GetToken(h))), type.Members.Fields.Select(static f => f.Token));
            Assert.Equal(definition.GetMethods().Select(static h => Token(MetadataTokens.GetToken(h))), type.Members.Methods.Select(static m => m.Token));
            Assert.Equal(definition.GetProperties().Select(static h => Token(MetadataTokens.GetToken(h))), type.Members.Properties.Select(static p => p.Token));
            Assert.Equal(definition.GetEvents().Select(static h => Token(MetadataTokens.GetToken(h))), type.Members.Events.Select(static e => e.Token));
            Assert.Equal(definition.GetNestedTypes().Select(static h => Token(MetadataTokens.GetToken(h))), type.Members.NestedTypes.Select(static n => n.Token));
            Assert.Equal((entry.Fields, entry.Methods, entry.Properties, entry.Events, entry.NestedTypes), (type.Members.Fields.Count, type.Members.Methods.Count, type.Members.Properties.Count, type.Members.Events.Count, type.Members.NestedTypes.Count));

            // A page of the members takes them as one list, fields first, and says where it is in that list.
            string[] tokens = [.. Tokens(type)];
            MetadataType page = MetadataReport.Read(session, $"{FileName(module)}!{entry.Token}", new MetadataOptions { MemberSkip = 1, MemberTop = 2 }, TestContext.Current.CancellationToken).Type!;
            int skipped = Math.Min(1, tokens.Length);
            Assert.Equal((tokens.Length, 0, false), (type.Members.Total, type.Members.Skip, type.Members.Truncated));
            Assert.Equal((tokens.Length, skipped, skipped + 2 < tokens.Length), (page.Members.Total, page.Members.Skip, page.Members.Truncated));
            Assert.Equal(tokens.Skip(1).Take(2), Tokens(page));
            Assert.All(type.Members.Methods, method =>
            {
                MethodDefinition defined = metadata.GetMethodDefinition(MetadataTokens.MethodDefinitionHandle(MetadataTokens.GetRowNumber(MetadataTokens.EntityHandle(Value(method.Token)))));
                Assert.Equal(metadata.GetString(defined.Name), method.Name);
                Assert.Equal(defined.RelativeVirtualAddress == 0 ? null : Token(defined.RelativeVirtualAddress, digits: 0), method.Rva);
                if (method.MethodDesc is { } handle)
                {
                    ClrMethod? runtimeMethod = runtime.GetMethodByHandle(Address(handle));
                    Assert.NotNull(runtimeMethod);
                    Assert.Equal(method.Token, Token(runtimeMethod.MetadataToken));
                    Assert.Equal((type.Token, FileName(module)), (Token(runtimeMethod.Type.MetadataToken), FileName(runtimeMethod.Type.Module)));
                }
            });
        }

        // The stack's method is compiled, and its descriptor is the one frames name.
        MetadataType ledger = MetadataReport.Read(session, $"{FileName(module)}!{Ledger}", cancellationToken: TestContext.Current.CancellationToken).Type!;
        ClrMethod transfer = runtime.Threads.SelectMany(static t => t.EnumerateStackTrace()).Select(static f => f.Method)
            .First(static m => m?.Name == "Transfer" && m.Type.DisplayName == Ledger)!;
        MetadataMethod reported = Assert.Single(ledger.Members.Methods, static m => m.Name == "Transfer");
        Assert.Equal(Hex.Address(transfer.MethodDesc), reported.MethodDesc);
        Assert.True(reported.Compiled);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_token_names_a_method_the_type_defines_and_never_one_it_inherits(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario == "deadlock", "One scenario is enough.");
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = Assert.IsType<ClrRuntime>(session.Runtime);
        ClrType ledger = ProgramModule(runtime).EnumerateTypeDefToMethodTableMap()
            .Select(entry => runtime.GetTypeByMethodTable(entry.MethodTable)).First(static t => t?.DisplayName == Ledger)!;

        // ClrMD lists Object's virtual methods among the ledger's, under the ledger, with the tokens of the runtime's
        // library. On Windows .NET 10 the library's Object.Finalize has the token the corpus gives Ledger.Transfer.
        ClrMethod[] inherited = [.. ledger.Methods.Where(m => runtime.GetMethodByHandle(m.MethodDesc)?.Type.DisplayName != Ledger)];
        Assert.Contains(inherited, static m => m.Name == "Finalize");
        Assert.All(inherited, method =>
        {
            if (ledger.DefinedMethod(method.MetadataToken) is { } named)
            {
                Assert.Equal(Ledger, runtime.GetMethodByHandle(named.MethodDesc)!.Type.DisplayName);
            }
        });
        Assert.All(ledger.Methods.Where(m => runtime.GetMethodByHandle(m.MethodDesc)?.Type.DisplayName == Ledger), method =>
            Assert.Equal(method.MethodDesc, ledger.DefinedMethod(method.MetadataToken)?.MethodDesc));
    }

    private static IEnumerable<string> Tokens(MetadataType type) =>
        [.. type.Members.Fields.Select(static f => f.Token), .. type.Members.Methods.Select(static m => m.Token), .. type.Members.Properties.Select(static p => p.Token), .. type.Members.Events.Select(static e => e.Token), .. type.Members.NestedTypes.Select(static n => n.Token)];

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_type_token_decompiles_as_its_name_does(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario == "deadlock", "One scenario is enough.");
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        string module = FileName(ProgramModule(Assert.IsType<ClrRuntime>(session.Runtime)));
        MetadataType ledger = MetadataReport.Read(session, $"{module}!{Ledger}", cancellationToken: TestContext.Current.CancellationToken).Type!;

        DecompileReport byName = DecompileReport.Read(session, $"{module}!{Ledger}", cancellationToken: TestContext.Current.CancellationToken);
        DecompileReport byToken = DecompileReport.Read(session, $"{module}!{ledger.Token}", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(byName.Item, byToken.Item);
        Assert.Equal(byName.Code, byToken.Code);
        MetadataMethod transfer = Assert.Single(ledger.Members.Methods, static m => m.Name == "Transfer");
        Assert.Equal(
            DecompileReport.Read(session, transfer.MethodDesc!, cancellationToken: TestContext.Current.CancellationToken).Code,
            DecompileReport.Read(session, $"{module}!{transfer.Token}", cancellationToken: TestContext.Current.CancellationToken).Code);
    }

    // The corpus program is DumpMiner.Corpus.dll on .NET and DumpMiner.Corpus.exe on .NET Framework.
    private static ClrModule ProgramModule(ClrRuntime runtime) =>
        runtime.EnumerateModules().First(static m => Path.GetFileNameWithoutExtension(FileName(m)) == "DumpMiner.Corpus");

    private static string FileName(ClrModule module) => ModuleExtractor.FileNameOf(module.Name ?? string.Empty);

    private static PEReader OpenFile(ClrModule module)
    {
        Assert.SkipUnless(File.Exists(module.Name), $"{module.Name} is not on this machine.");
        return new PEReader(File.OpenRead(module.Name!));
    }

    private static string Token(int value, int digits = 8) =>
        "0x" + value.ToString(digits == 0 ? "x" : "x8", CultureInfo.InvariantCulture);

    private static int Value(string token) => int.Parse(token.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    private static ulong Address(string hex) => ulong.Parse(hex.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
}
