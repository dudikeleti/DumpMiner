// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Mcp;

namespace DumpMiner.Tests.Mcp;

/// <summary>
/// <c>get_method</c> on a frame of the corpus's deadlock: the method the CLI's <c>method</c> command reads, its IL or native
/// instructions paged,
/// string literals withheld unless the server is started with <c>--include-object-contents</c>, and addresses that are
/// no method.
/// </summary>
public sealed class MethodToolTests
{
    private const string Case = "deadlock.net11.0";

    [Fact]
    public async Task A_frame_leads_to_its_method_with_the_il_paged()
    {
        string dump = Dump();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();
        string handle = (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;
        JsonElement threads = await server.CallOkAsync("list_threads", new { handle, maxItems = 200, maxFrames = 200 });
        string address = threads.GetProperty("groups").EnumerateArray()
            .SelectMany(static g => g.GetProperty("frames").EnumerateArray())
            .First(static f => f.GetProperty("name").GetString()!.EndsWith("Ledger.Transfer", StringComparison.Ordinal))
            .GetProperty("instructionPointer").GetString()!;
        MethodReport expected;
        using (DumpSession session = DumpSession.Open(dump, cancellationToken: TestContext.Current.CancellationToken))
        {
            expected = MethodReport.Read(session, ulong.Parse(address.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
        }

        List<ILInstruction> instructions = [];
        string? cursor = null;
        do
        {
            JsonElement view = await server.CallOkAsync("get_method", cursor is null ? new { handle, address, maxItems = 16 } : new { handle, address, maxItems = 16, cursor });
            Assert.Equal("instruction-pointer", view.GetProperty("foundBy").GetString());
            Assert.Equal(expected.Method!.MethodDesc, view.GetProperty("method").GetProperty("methodDesc").GetString());
            Assert.Equal(expected.IL!.Instructions.Count, view.GetProperty("page").GetProperty("total").GetInt32());
            instructions.AddRange(view.GetProperty("il").GetProperty("instructions").EnumerateArray().Select(static i => i.Deserialize(AnalysisJsonContext.Default.ILInstruction)!));
            cursor = view.GetProperty("page").TryGetProperty("nextCursor", out JsonElement next) && next.ValueKind == JsonValueKind.String ? next.GetString() : null;
            Assert.Equal(cursor is null ? 0 : 1, view.GetProperty("next").GetArrayLength());
        }
        while (cursor is not null);

        Assert.Equal(expected.IL.Instructions, instructions);
    }

    [Fact]
    public async Task The_native_list_pages_the_instructions_with_what_each_call_reaches()
    {
        string dump = Dump();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();
        string handle = (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;
        JsonElement threads = await server.CallOkAsync("list_threads", new { handle, maxItems = 200, maxFrames = 200 });
        string address = threads.GetProperty("groups").EnumerateArray()
            .SelectMany(static g => g.GetProperty("frames").EnumerateArray())
            .First(static f => f.GetProperty("name").GetString()!.EndsWith("Ledger.Transfer", StringComparison.Ordinal))
            .GetProperty("instructionPointer").GetString()!;
        MethodReport expected;
        using (DumpSession session = DumpSession.Open(dump, cancellationToken: TestContext.Current.CancellationToken))
        {
            expected = MethodReport.Read(session, ulong.Parse(address.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
        }

        // Code of an Arm64 dump is not disassembled yet.
        Assert.SkipWhen(expected.Disassembly is null, expected.DisassemblyNote ?? "The method has no disassembly.");
        List<NativeInstruction> instructions = [];
        string? cursor = null;
        do
        {
            JsonElement view = await server.CallOkAsync("get_method", cursor is null ? new { handle, address, list = "native", maxItems = 40 } : new { handle, address, list = "native", maxItems = 40, cursor });
            Assert.Equal(JsonValueKind.Null, view.GetProperty("il").ValueKind);
            Assert.Equal("Ask with list il for the IL.", view.GetProperty("ilNote").GetString());
            Assert.Equal(expected.Disassembly!.Instructions.Count, view.GetProperty("page").GetProperty("total").GetInt32());
            instructions.AddRange(view.GetProperty("disassembly").GetProperty("instructions").EnumerateArray().Select(static i => i.Deserialize(AnalysisJsonContext.Default.NativeInstruction)!));
            cursor = view.GetProperty("page").TryGetProperty("nextCursor", out JsonElement next) && next.ValueKind == JsonValueKind.String ? next.GetString() : null;
            if (cursor is not null)
            {
                Assert.Equal("native", view.GetProperty("next")[0].GetProperty("arguments").GetProperty("list").GetString());
            }
        }
        while (cursor is not null);

        Assert.Equal(expected.Disassembly.Instructions, instructions);
        Assert.Contains(instructions, static i => i.Target?.Method?.Name == "System.Threading.Monitor.Enter");
    }

    [Fact]
    public async Task An_address_that_is_no_method_is_an_unknown_method()
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();
        string handle = (await server.CallOkAsync("open_dump", new { path = Dump() })).GetProperty("handle").GetString()!;

        Assert.Equal("unknown-method", await server.CallFailingAsync("get_method", new { handle, address = "0x10" }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void String_literals_are_withheld_and_counted_unless_object_contents_are_included(bool includeObjectContents)
    {
        var redactor = new McpRedactor(includePaths: false, includeExceptionMessages: false, includeObjectContents);
        ILInstruction literal = new(1, "ldstr", "\"Server=db;Password=hunter2\"", "0x70000001", "7201000070");
        ILInstruction call = new(6, "call", "void [System.Console]System.Console::WriteLine(string)", "0x0a000002", "280200000a");

        IReadOnlyList<ILInstruction> sent = redactor.Instructions([literal, call]);

        Assert.Equal(includeObjectContents ? [literal, call] : [literal with { Operand = null }, call], sent);
        Assert.Equal(includeObjectContents ? 0 : 1, redactor.Redactions.ObjectContents);
    }

    private static string Dump() =>
        CorpusToolTests.CorpusDumps().SingleOrDefault(d => Path.GetFileName(Path.GetDirectoryName(d)) == Case) ?? throw CorpusToolTests.SkipNoCorpus();
}
