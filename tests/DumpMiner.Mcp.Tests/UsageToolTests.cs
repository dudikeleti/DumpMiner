// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Dumps;

namespace DumpMiner.Tests.Mcp;

/// <summary>
/// <c>find_usages</c> on a crash program of the corpus: what the CLI's <c>usages</c> command reports, a page at a time, with
/// folders and the text of string literals withheld unless the server is started to include them.
/// </summary>
public sealed class UsageToolTests
{
    private const string Case = "imported-order-crash.net11.0";
    private const string Programs = "DumpMiner.CrashPrograms.dll!DumpMiner.CrashPrograms.";
    private const string Contact = Programs + "OrderContacts.Order.Contact";

    [Fact]
    public async Task The_places_come_a_page_at_a_time_and_lead_to_their_code()
    {
        string dump = Dump();
        MemberUsage expected;
        using (DumpSession session = DumpSession.Open(dump, cancellationToken: TestContext.Current.CancellationToken))
        {
            expected = Assert.Single(MemberUsageReport.Read(session, Contact, new MemberUsageOptions(), TestContext.Current.CancellationToken).Members!);
        }

        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();
        string handle = (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;
        List<string> setters = [];
        List<string> users = [];
        string? cursor = null;
        int pages = 0;
        do
        {
            JsonElement view = await server.CallOkAsync("find_usages", cursor is null ? new { handle, target = Contact, maxItems = 2 } : new { handle, target = Contact, maxItems = 2, cursor });
            JsonElement member = Assert.Single(view.GetProperty("members").EnumerateArray());
            Assert.Equal(5, view.GetProperty("page").GetProperty("total").GetInt32());
            setters.AddRange(Methods(member.GetProperty("sets")));
            users.AddRange(Methods(member.GetProperty("uses")));
            Assert.All(member.GetProperty("uses").GetProperty("items").EnumerateArray(), static u => Assert.Equal("OrderContacts.cs", u.GetProperty("source").GetProperty("file").GetString()));
            JsonElement[] next = [.. view.GetProperty("next").EnumerateArray()];
            string first = member.GetProperty("sets").GetProperty("items")[0].GetProperty("metadataToken").GetString()!;
            Assert.Contains(next, n => n.GetProperty("tool").GetString() == "decompile" && n.GetProperty("arguments").GetProperty("target").GetString() == $"DumpMiner.CrashPrograms.dll!{first}");
            cursor = view.GetProperty("page").TryGetProperty("nextCursor", out JsonElement at) && at.ValueKind == JsonValueKind.String ? at.GetString() : null;
            Assert.Equal(cursor is not null, next.Any(static n => n.GetProperty("tool").GetString() == "find_usages"));
            pages++;
        }
        while (cursor is not null);

        Assert.Equal(3, pages);
        Assert.Equal(expected.Sets!.Items.Select(static s => s.Method), setters);
        Assert.Equal(expected.Uses!.Items.Select(static u => u.Method), users);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_text_that_the_code_quotes_is_withheld_unless_object_contents_are_included(bool include)
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(include ? ["--include-object-contents"] : []);
        string handle = (await server.CallOkAsync("open_dump", new { path = Dump() })).GetProperty("handle").GetString()!;

        JsonElement view = await server.CallOkAsync("find_usages", new { handle, target = Programs + "OrderContacts.Order.Note" });

        string[] stored = [.. view.GetProperty("members")[0].GetProperty("sets").GetProperty("items").EnumerateArray().Select(static s => s.GetProperty("expression").GetString()!)];
        Assert.Contains(include ? "\"By phone\"" : $"\"{DecompileReport.WithheldString}\"", stored);
        Assert.Equal(include, stored.Contains("\"Ring twice\""));
        Assert.Equal(include, view.GetProperty("redactions").GetProperty("objectContents").GetInt32() == 0);
    }

    [Theory]
    [InlineData("DumpMiner.CrashPrograms.OrderContacts.Ordr.Contact", "unknown-type")]
    [InlineData("DumpMiner.CrashPrograms.OrderContacts.Order.Contact", "invalid-arguments")]
    [InlineData("0x10", "unknown-method")]
    [InlineData(" ", "invalid-arguments")]
    public async Task A_target_that_is_no_member_fails(string target, string code)
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();
        string handle = (await server.CallOkAsync("open_dump", new { path = Dump() })).GetProperty("handle").GetString()!;

        Assert.Equal(code, await server.CallFailingAsync("find_usages", new { handle, target }));
    }

    private static IEnumerable<string> Methods(JsonElement places) => places.GetProperty("items").EnumerateArray().Select(static p => p.GetProperty("method").GetString()!);

    private static string Dump() =>
        CorpusToolTests.CorpusDumps().SingleOrDefault(static d => Path.GetFileName(Path.GetDirectoryName(d)) == Case) ?? throw CorpusToolTests.SkipNoCorpus();
}
