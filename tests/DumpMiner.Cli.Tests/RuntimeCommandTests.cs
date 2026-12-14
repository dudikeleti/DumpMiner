// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>
/// Runs <c>runtime</c> on real dumps from the generated corpus; skipped when there is none. The heaps, method tables,
/// slots and static values SOS prints for the same dumps are checked in the corpus tests.
/// </summary>
public sealed class RuntimeCommandTests
{
    private const string Case = "deadlock.net11.0";
    private const string Thread = "System.Threading.Thread";

    [Fact]
    public void The_domains_list_their_loader_heaps_and_the_jit_compiler_its_code()
    {
        RuntimeReport report = Read(AnalysisJsonContext.Default.RuntimeReport, "runtime", CorpusDump(Case));

        Assert.Equal((AnalysisStatus.Complete, null, null), (report.Status, report.ReasonCode, report.Type));
        RuntimeDomain application = Assert.Single(report.Domains!, d => d.Kind == RuntimeDomainKind.Application);
        Assert.Equal(1, application.Id);
        Assert.True(application.Modules > 0);
        LoaderHeap[] heaps = [.. report.Domains!.SelectMany(d => d.Heaps), .. report.CodeManagers!.SelectMany(m => m.Heaps)];
        Assert.Contains(heaps, h => h.Kind == LoaderHeapKind.LowFrequency);
        Assert.Contains(heaps, h => h.Kind == LoaderHeapKind.Code);
        // Whole pages from each heap's start, as much as the dump holds.
        Assert.All(heaps, h => Assert.True(h.InDumpBytes <= h.Size && h.InDumpBytes % 0x1000 == 0, $"{h.Kind} {h.Address}: {h.InDumpBytes} of {h.Size}"));
        Assert.Equal(heaps.Length, heaps.Select(h => h.Address).Distinct().Count());
        Assert.All(report.Domains!.Where(d => d.SharesHeaps), d => Assert.Empty(d.Heaps));
    }

    [Fact]
    public void A_type_shows_its_method_table_slots_and_statics_with_each_threads_value()
    {
        string dump = CorpusDump(Case);
        RuntimeReport report = Read(AnalysisJsonContext.Default.RuntimeReport, "runtime", dump, "--type", Thread);

        Assert.Equal((AnalysisStatus.Complete, null), (report.Status, report.ReasonCode));
        RuntimeType type = report.Type!;
        Assert.Equal((Thread, "System.Runtime.ConstrainedExecution.CriticalFinalizerObject", "System.Private.CoreLib.dll"), (type.Name, type.Parent?.Name, type.Module?.File));
        Assert.Equal(type.Methods, type.Slots!.Count);
        Assert.Equal(type.InterfaceCount, type.Interfaces!.Count);
        Assert.Equal(type.StaticFields, type.Statics!.Count + type.ThreadStatics!.Count);
        Assert.Equal(type.ThreadStaticFields, type.ThreadStatics.Count);

        // Each thread's current Thread object is its own.
        StaticField current = Assert.Single(type.ThreadStatics, f => f.Name == "t_currentThread");
        Assert.NotEmpty(current.Values);
        Assert.All(current.Values, v => Assert.Equal((ObjectValueKind.Reference, Thread), (v.Kind, v.ObjectType)));
        Assert.Equal(current.Values.Count, current.Values.Select(v => v.ManagedThreadId).Distinct().Count());
        foreach (StaticValue value in current.Values)
        {
            ObjectReport thread = Read(AnalysisJsonContext.Default.ObjectReport, "object", dump, value.Address!);
            Assert.Equal(value.ManagedThreadId?.ToString(CultureInfo.InvariantCulture), thread.Fields!.Single(f => f.Name == "_managedThreadId").Value);
        }

        // The same type by its method table, in any case.
        RuntimeReport byTable = Read(AnalysisJsonContext.Default.RuntimeReport, "runtime", dump, "--type", type.MethodTable.ToUpperInvariant().Replace("0X", "0x", StringComparison.Ordinal));
        Assert.Equal(JsonSerializer.Serialize(type, AnalysisJsonContext.Default.RuntimeType), JsonSerializer.Serialize(byTable.Type!, AnalysisJsonContext.Default.RuntimeType));
    }

    [Fact]
    public void A_type_instantiated_over_itself_names_the_interface_so()
    {
        RuntimeReport report = Read(AnalysisJsonContext.Default.RuntimeReport, "runtime", CorpusDump(Case), "--type", "System.DateTime");

        Assert.Contains("System.IComparable<System.DateTime>", report.Type!.Interfaces!);
        Assert.Empty(report.Notes);
    }

    [Theory]
    [InlineData("DumpMiner.Corpus.Scenarios.NoSuchType", ErrorCode.UnknownType)]
    [InlineData("0x10", ErrorCode.UnknownType)]
    [InlineData("0xZZ", ErrorCode.InvalidArguments)]
    public void A_target_that_is_no_loaded_type_is_an_error(string target, ErrorCode code)
    {
        var (exitCode, json, _) = Run("runtime", CorpusDump(Case), "--type", target, "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        ErrorDetail error = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error;
        Assert.Equal((code, code == ErrorCode.UnknownType ? RuntimeReport.TypeHint : null), (error.Code, error.Hint));
    }

    private static T Read<T>(JsonTypeInfo<T> type, params string[] args)
    {
        var (exitCode, json, error) = Run([.. args, "--json"]);
        Assert.True(exitCode == CliApp.Success, error);
        return JsonSerializer.Deserialize(json, type)!;
    }
}
