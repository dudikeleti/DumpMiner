// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>Runs <c>metadata</c> on real dumps from the generated corpus; skipped when there is none.</summary>
public sealed class MetadataCommandTests
{
    private const string Case = "deadlock.net11.0";
    private const string Module = "DumpMiner.Corpus.dll";
    private const string Ledger = "DumpMiner.Corpus.Scenarios.Banking.Ledger";

    [Fact]
    public void A_module_lists_its_references_and_its_types()
    {
        var (exitCode, json, error) = Run("metadata", CorpusDump(Case), Module, "--name", "scenarios.", "--top", "3", "--json");

        Assert.True(exitCode == CliApp.Success, error);
        MetadataReport report = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.MetadataReport)!;
        Assert.Equal(CodeItemKind.Module, report.Item!.Kind);
        Assert.Equal(Module, report.Module!.Name);
        Assert.StartsWith("DumpMiner.Corpus, Version=", report.Module.AssemblyName, StringComparison.Ordinal);
        Assert.Contains(report.References!, r => r.Name == "System.Runtime" && r.Loaded);
        MetadataTypeList types = report.Types!;
        Assert.Equal(3, types.Items.Count);
        Assert.True(types.Total > 3, $"{types.Total} types match.");
        Assert.All(types.Items, t => Assert.Contains("Scenarios.", t.Name, StringComparison.Ordinal));
        Assert.Null(report.Type);

        (exitCode, string markdown, error) = Run("metadata", CorpusDump(Case), Module, "--name", "scenarios.", "--top", "3");
        Assert.True(exitCode == CliApp.Success, error);
        Assert.Contains($"- Module: {Module} at {report.Module.ImageBase}, MVID {report.Module.Mvid}", markdown, StringComparison.Ordinal);
        Assert.Contains("## References", markdown, StringComparison.Ordinal);
        Assert.Contains("## Types", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void The_types_of_a_module_come_a_page_at_a_time()
    {
        string dump = CorpusDump(Case);
        MetadataTypeList all = Types(dump, "--name", "scenarios.", "--top", "0");

        MetadataTypeList first = Types(dump, "--name", "scenarios.", "--top", "3");
        MetadataTypeList second = Types(dump, "--name", "scenarios.", "--skip", "3", "--top", "3");
        MetadataTypeList past = Types(dump, "--name", "scenarios.", "--skip", all.Total.ToString(CultureInfo.InvariantCulture));

        Assert.True(all.Total > 6, $"{all.Total} types match.");
        Assert.Equal((all.Total, all.Total, all.Total), (first.Total, second.Total, past.Total));
        Assert.Equal(all.Items.Take(6), [.. first.Items, .. second.Items]);
        Assert.Empty(past.Items);
    }

    [Theory]
    [InlineData("--top", "-1")]
    [InlineData("--skip", "-1")]
    public void A_negative_limit_is_a_usage_error(string option, string value)
    {
        var (exitCode, json, _) = Run("metadata", "missing.dmp", Module, option, value, "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.InvalidArguments, JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    [Fact]
    public void A_type_lists_its_members_with_their_runtime_state()
    {
        var (exitCode, json, error) = Run("metadata", CorpusDump(Case), $"{Module}!{Ledger}", "--json");

        Assert.True(exitCode == CliApp.Success, error);
        MetadataReport report = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.MetadataReport)!;
        MetadataType type = report.Type!;
        Assert.Equal(Ledger, type.Name);
        Assert.Equal(MetadataTypeKind.Class, type.Kind);
        Assert.Equal("System.Object", type.BaseType);
        Assert.NotNull(type.MethodTable);
        MetadataMethod transfer = Assert.Single(type.Methods, m => m.Name == "Transfer");
        Assert.Equal("public static void Transfer(Account from, Account to, Barrier allHoldFirstLock)", transfer.Declaration);
        Assert.Contains(transfer.Attributes, a => a.Type == "System.Runtime.CompilerServices.MethodImplAttribute" && a.Arguments == "MethodImplOptions.NoInlining");
        Assert.True(transfer.Compiled);
        Assert.NotNull(transfer.MethodDesc);
        Assert.Null(report.Types);

        // The type's token names it as well as its name does.
        (exitCode, string byToken, error) = Run("metadata", CorpusDump(Case), $"{Module}!{type.Token}", "--json");
        Assert.True(exitCode == CliApp.Success, error);
        Assert.Equal(type, JsonSerializer.Deserialize(byToken, AnalysisJsonContext.Default.MetadataReport)!.Type, MetadataTypeComparer.Instance);
    }

    [Theory]
    [InlineData("DumpMiner.Corpus.Scenarios.NoSuchType", ErrorCode.UnknownType)]
    [InlineData("0x10", ErrorCode.InvalidArguments)]
    [InlineData("DumpMiner.Corpus.dll!0x060004cc", ErrorCode.InvalidArguments)]
    [InlineData("NoSuchModule.dll", ErrorCode.UnknownType)]
    [InlineData("NoSuchModule.dll!DumpMiner.Corpus.Scenarios.Banking.Ledger", ErrorCode.UnknownType)]
    public void A_target_that_is_no_module_or_type_is_an_error(string target, ErrorCode code)
    {
        var (exitCode, json, _) = Run("metadata", CorpusDump(Case), target, "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        ErrorDetail error = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error;
        Assert.Equal(code, error.Code);
        Assert.Equal(code == ErrorCode.UnknownType ? DecompileReport.TargetHint : null, error.Hint);
    }

    private static MetadataTypeList Types(string dump, params string[] options)
    {
        var (exitCode, json, error) = Run(["metadata", dump, Module, .. options, "--json"]);
        Assert.True(exitCode == CliApp.Success, error);
        return JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.MetadataReport)!.Types!;
    }

    // Records compare their lists by reference; the members are compared by their JSON.
    private sealed class MetadataTypeComparer : IEqualityComparer<MetadataType?>
    {
        public static readonly MetadataTypeComparer Instance = new();

        public bool Equals(MetadataType? x, MetadataType? y) => Json(x) == Json(y);

        public int GetHashCode(MetadataType? obj) => Json(obj).GetHashCode(StringComparison.Ordinal);

        private static string Json(MetadataType? type) => JsonSerializer.Serialize(type, AnalysisJsonContext.Default.MetadataType);
    }
}
