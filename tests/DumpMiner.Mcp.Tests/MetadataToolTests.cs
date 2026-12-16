// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Dumps;

namespace DumpMiner.Tests.Mcp;

/// <summary>
/// <c>get_metadata</c> on the corpus's deadlock: what the CLI's <c>metadata</c> command reports, a module's types and a
/// type's members paged, string constants and attribute arguments withheld unless the server is started with
/// <c>--include-object-contents</c>, and targets that are no module or type.
/// </summary>
public sealed class MetadataToolTests
{
    private const string Case = "deadlock.net11.0";
    private const string Module = "DumpMiner.Corpus.dll";
    private const string Ledger = "DumpMiner.Corpus.Scenarios.Banking.Ledger";

    [Fact]
    public async Task A_module_s_types_are_paged_and_its_string_attribute_arguments_withheld()
    {
        string dump = Dump();
        MetadataReport expected;
        using (DumpSession session = DumpSession.Open(dump, cancellationToken: TestContext.Current.CancellationToken))
        {
            expected = MetadataReport.Read(session, Module, new MetadataOptions { Top = 0, WithholdStrings = true }, TestContext.Current.CancellationToken);
        }

        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();
        string handle = (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;
        List<string> names = [];
        string? cursor = null;
        do
        {
            JsonElement view = await server.CallOkAsync("get_metadata", cursor is null ? new { handle, target = Module, maxItems = 150 } : new { handle, target = Module, maxItems = 150, cursor });
            Assert.Equal(expected.Module!.Mvid, view.GetProperty("module").GetProperty("mvid").GetString());
            Assert.Equal(expected.References!.Count, view.GetProperty("references").GetArrayLength());
            Assert.Equal(expected.WithheldStrings, view.GetProperty("redactions").GetProperty("objectContents").GetInt32());
            names.AddRange(view.GetProperty("types").EnumerateArray().Select(static t => t.GetProperty("name").GetString()!));
            cursor = view.GetProperty("page").TryGetProperty("nextCursor", out JsonElement next) && next.ValueKind == JsonValueKind.String ? next.GetString() : null;
        }
        while (cursor is not null);

        Assert.Equal(expected.Types!.Items.Select(static t => t.Name), names);
        Assert.True(expected.WithheldStrings > 0);
        Assert.Contains(expected.Module!.Attributes, static a => a.Type == "System.Reflection.AssemblyConfigurationAttribute" && a.Arguments == $"\"{DecompileReport.WithheldString}\"");
    }

    [Fact]
    public async Task A_type_s_members_are_paged_and_lead_to_its_csharp()
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();
        string handle = (await server.CallOkAsync("open_dump", new { path = Dump() })).GetProperty("handle").GetString()!;

        JsonElement first = await server.CallOkAsync("get_metadata", new { handle, target = $"{Module}!{Ledger}", maxItems = 1 });
        string cursor = first.GetProperty("page").GetProperty("nextCursor").GetString()!;
        JsonElement second = await server.CallOkAsync("get_metadata", new { handle, target = $"{Module}!{Ledger}", maxItems = 1, cursor });

        Assert.Equal("type", first.GetProperty("item").GetProperty("kind").GetString());
        Assert.Equal(2, first.GetProperty("page").GetProperty("total").GetInt32());
        Assert.Equal(["Transfer"], first.GetProperty("type").GetProperty("members").GetProperty("methods").EnumerateArray().Select(static m => m.GetProperty("name").GetString()));
        Assert.Equal(["TransferGuarded"], second.GetProperty("type").GetProperty("members").GetProperty("methods").EnumerateArray().Select(static m => m.GetProperty("name").GetString()));
        Assert.Contains(first.GetProperty("next").EnumerateArray(), static n => n.GetProperty("tool").GetString() == "decompile"
            && n.GetProperty("arguments").GetProperty("target").GetString() == $"{Module}!{Ledger}");
    }

    [Fact]
    public async Task String_attribute_arguments_are_shown_when_object_contents_are_included()
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--include-object-contents"]);
        string handle = (await server.CallOkAsync("open_dump", new { path = Dump() })).GetProperty("handle").GetString()!;

        JsonElement view = await server.CallOkAsync("get_metadata", new { handle, target = Module, maxItems = 1 });

        Assert.Contains(view.GetProperty("module").GetProperty("attributes").EnumerateArray(), static a =>
            a.GetProperty("type").GetString() == "System.Reflection.AssemblyConfigurationAttribute" && a.GetProperty("arguments").GetString() is "\"Release\"" or "\"Debug\"");
        Assert.Equal(0, view.GetProperty("redactions").GetProperty("objectContents").GetInt32());
    }

    [Theory]
    [InlineData("0x10", "invalid-arguments")]
    [InlineData("DumpMiner.Corpus.dll!0x060004cc", "invalid-arguments")]
    [InlineData("DumpMiner.Corpus.Scenarios.NoSuchType", "unknown-type")]
    [InlineData("NoSuchModule.dll", "unknown-type")]
    public async Task A_target_that_is_no_module_or_type_fails(string target, string code)
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();
        string handle = (await server.CallOkAsync("open_dump", new { path = Dump() })).GetProperty("handle").GetString()!;

        Assert.Equal(code, await server.CallFailingAsync("get_metadata", new { handle, target }));
    }

    private static string Dump() =>
        CorpusToolTests.CorpusDumps().SingleOrDefault(d => Path.GetFileName(Path.GetDirectoryName(d)) == Case) ?? throw CorpusToolTests.SkipNoCorpus();
}
