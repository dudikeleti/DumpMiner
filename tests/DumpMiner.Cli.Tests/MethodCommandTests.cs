// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>Runs <c>method</c> on real dumps from the generated corpus; skipped when there is none.</summary>
public sealed class MethodCommandTests
{
    [Theory]
    [InlineData("deadlock.net11.0")]
    [InlineData("deadlock.net10.0")]
    public void A_frame_of_the_deadlock_leads_to_its_method_with_the_lock_calls_in_il_and_native_code(string corpusCase)
    {
        string dump = CorpusDump(corpusCase);
        Frame frame = Frames(dump).First(f => f.Name.EndsWith("Ledger.Transfer", StringComparison.Ordinal));

        MethodReport byCode = Read(dump, frame.InstructionPointer);
        MethodReport byHandle = Read(dump, byCode.Method!.MethodDesc!);

        Assert.Equal((MethodFoundBy.InstructionPointer, MethodFoundBy.MethodDesc), (byCode.FoundBy, byHandle.FoundBy));
        Assert.Equal(frame.Name, byCode.Method.Name);
        // Only a report found by an address in native code says which version of the code holds the address.
        Assert.Equal(
            Json(byCode with { Address = byHandle.Address, FoundBy = byHandle.FoundBy, CodeVersions = byCode.CodeVersions?.Select(static v => v with { HoldsAddress = false }).ToList() }),
            Json(byHandle));
        MethodIL il = byCode.IL!;
        Assert.Equal(2, il.Instructions.Count(i => i.OpCode == "call" && i.Operand!.Contains("System.Threading.Monitor::Enter(object, bool&)", StringComparison.Ordinal)));
        Assert.Equal([ExceptionClauseKind.Finally, ExceptionClauseKind.Finally], il.ExceptionClauses.Select(c => c.Kind));
        if (byCode.Code.Count == 0 || byCode.ILToNativeNote is not null)
        {
            // A heap dump can lack the method's code, and the runtime can keep the map of another version of it.
            Assert.True(byCode.CodeNote is not null || byCode.ILToNativeNote is not null, "The report gives no code and no reason.");
            Assert.Empty(byCode.ILToNative);
        }
        else
        {
            string entries = string.Join(", ", byCode.ILToNative.Select(static e => $"{e.Kind} {e.Start}"));
            Assert.True(byCode.ILToNative.Any(static e => e.Kind == ILToNativeKind.Prolog), $"No prolog in [{entries}]; code {string.Join(", ", byCode.Code.Select(static r => $"{r.Start}+{r.SizeBytes}"))}; {byCode.CodeNote}");
            Assert.Contains(byCode.ILToNative, e => e.Kind == ILToNativeKind.Epilog);
        }

        if (byCode.NativeExceptionClauses is { } clauses)
        {
            // The JIT compiler lays out both finally clauses, each protecting native code of the method and handled by its own.
            Assert.Equal([ExceptionClauseKind.Finally, ExceptionClauseKind.Finally], clauses.Where(static c => !c.Duplicate).Select(static c => c.Kind));
            Assert.Single(byCode.CodeVersions!, static v => v.Current);
            Assert.Equal(byCode.Code[0].Start, byCode.CodeHeader!.Start);
        }
        else
        {
            Assert.NotNull(byCode.NativeExceptionClausesNote);
        }

        var (exitCode, markdown, error) = Run("method", dump, frame.InstructionPointer);
        Assert.True(exitCode == CliApp.Success, error);
        markdown = markdown.ReplaceLineEndings("\n");
        Assert.Contains("IL_0000: ldarg.0", markdown, StringComparison.Ordinal);
        Assert.Contains("| finally |", markdown, StringComparison.Ordinal);
        Assert.Equal(byCode.NativeExceptionClauses is { Count: > 0 }, markdown.Contains("## Native exception clauses", StringComparison.Ordinal));
        if (byCode.Disassembly is null)
        {
            // Code of an ARM64 dump is not disassembled yet, and a heap dump can lack the code.
            Assert.NotNull(byCode.DisassemblyNote);
            return;
        }

        Assert.Contains("## Native code (x64)", markdown, StringComparison.Ordinal);
        Assert.Contains("; prolog\n", markdown, StringComparison.Ordinal);
        Assert.Contains("; System.Threading.Monitor.Enter(System.Object, Boolean ByRef) (through a stub)", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void An_address_that_is_no_method_is_the_error_unknown_method()
    {
        var (exitCode, json, _) = Run("method", CorpusDump("deadlock.net11.0"), "0x10", "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        ErrorDetail error = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error;
        Assert.Equal(ErrorCode.UnknownMethod, error.Code);
        Assert.Equal(MethodReport.AddressHint, error.Hint);
    }

    [Fact]
    public void An_address_that_is_not_hexadecimal_is_refused()
    {
        var (exitCode, json, _) = Run("method", "any.dmp", "Ledger.Transfer", "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.InvalidArguments, JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    private static IEnumerable<Frame> Frames(string dump)
    {
        var (exitCode, json, error) = Run("threads", dump, "--json");
        Assert.True(exitCode == CliApp.Success, error);
        return JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ThreadReport)!.Groups.SelectMany(g => g.Frames).Where(f => f.Kind == FrameKind.Managed);
    }

    private static MethodReport Read(string dump, string address)
    {
        var (exitCode, json, error) = Run("method", dump, address, "--json");
        Assert.True(exitCode == CliApp.Success, error);
        return JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.MethodReport)!;
    }

    // Records compare lists by reference; their JSON compares them by content.
    private static string Json(MethodReport report) => JsonSerializer.Serialize(report, AnalysisJsonContext.Default.MethodReport);
}
