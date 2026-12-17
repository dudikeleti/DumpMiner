// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;

namespace DumpMiner.Tests.Mcp;

/// <summary>
/// <c>get_object</c> on a dictionary of sessions from the corpus: paging an array, withholding string text unless the
/// server is started with <c>--include-object-contents</c>, and addresses that are not objects.
/// </summary>
public sealed class ObjectToolTests
{
    private const string Case = "dictionary-cache.net11.0";

    [Fact]
    public async Task Strings_are_withheld_and_counted_and_arrays_paged()
    {
        string dump = Dump();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();
        string handle = (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;
        string dictionary = Dictionary(dump);

        JsonElement entries = Field(await server.CallOkAsync("get_object", new { handle, address = dictionary }), "_entries");
        string entriesAddress = entries.GetProperty("address").GetString()!;

        JsonElement first = await server.CallOkAsync("get_object", new { handle, address = entriesAddress, maxItems = 2 });
        JsonElement page = first.GetProperty("page");
        Assert.True(page.GetProperty("truncated").GetBoolean());
        JsonElement next = Assert.Single(first.GetProperty("next").EnumerateArray());
        Assert.Equal(("get_object", entriesAddress), (next.GetProperty("tool").GetString(), next.GetProperty("arguments").GetProperty("address").GetString()));
        JsonElement second = await server.CallOkAsync("get_object", new { handle, address = entriesAddress, maxItems = 2, cursor = page.GetProperty("nextCursor").GetString() });
        Assert.Equal([2, 3], second.GetProperty("elements").GetProperty("items").EnumerateArray().Select(e => e.GetProperty("index").GetInt32()));

        // Asking for less text than the string has still gets none, and nothing says that more could be read.
        string key = Key(first.GetProperty("elements").GetProperty("items")[0]);
        JsonElement text = await server.CallOkAsync("get_object", new { handle, address = key, maxTextLength = 3 });
        Assert.Equal(8, text.GetProperty("text").GetProperty("length").GetInt32());
        Assert.Equal(JsonValueKind.Null, text.GetProperty("text").GetProperty("value").ValueKind);
        Assert.False(text.GetProperty("text").GetProperty("truncated").GetBoolean());
        // The string's text and its bytes in its layout; an array of structs sends its elements, and withholds only its bytes.
        Assert.Equal(2, text.GetProperty("redactions").GetProperty("objectContents").GetInt32());
        Assert.Equal(1, first.GetProperty("redactions").GetProperty("objectContents").GetInt32());
        JsonElement layout = text.GetProperty("layout");
        Assert.Equal(JsonValueKind.Null, layout.GetProperty("bytes").ValueKind);
        Assert.Equal(
            ["header-padding", "header-word", "method-table", "string-length", "characters", "terminator"],
            layout.GetProperty("parts").EnumerateArray().Select(p => p.GetProperty("kind").GetString()));

        // A byte array's elements are withheld too, with no pages to follow.
        string session = first.GetProperty("elements").GetProperty("items")[0].GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("name").GetString() == "value").GetProperty("address").GetString()!;
        string payload = Field(await server.CallOkAsync("get_object", new { handle, address = session }), "Payload").GetProperty("address").GetString()!;
        JsonElement bytes = await server.CallOkAsync("get_object", new { handle, address = payload });
        Assert.Equal(0, bytes.GetProperty("elements").GetProperty("items").GetArrayLength());
        Assert.False(bytes.GetProperty("elements").GetProperty("truncated").GetBoolean());
        Assert.Equal((2048, false), (bytes.GetProperty("page").GetProperty("total").GetInt32(), bytes.GetProperty("page").GetProperty("truncated").GetBoolean()));
        Assert.Empty(bytes.GetProperty("next").EnumerateArray());
        Assert.Equal(2, bytes.GetProperty("redactions").GetProperty("objectContents").GetInt32());

        // So are an int array's, the dictionary's buckets.
        string buckets = Field(await server.CallOkAsync("get_object", new { handle, address = dictionary }), "_buckets").GetProperty("address").GetString()!;
        JsonElement numbers = await server.CallOkAsync("get_object", new { handle, address = buckets });
        Assert.Equal("System.Int32", numbers.GetProperty("elements").GetProperty("elementType").GetString());
        Assert.Equal(0, numbers.GetProperty("elements").GetProperty("items").GetArrayLength());
        Assert.Equal(2, numbers.GetProperty("redactions").GetProperty("objectContents").GetInt32());
    }

    [Fact]
    public async Task The_user_can_start_the_server_to_include_object_contents()
    {
        string dump = Dump();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--include-object-contents"]);
        string handle = (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;
        string entries = Field(await server.CallOkAsync("get_object", new { handle, address = Dictionary(dump) }), "_entries").GetProperty("address").GetString()!;
        string key = Key((await server.CallOkAsync("get_object", new { handle, address = entries, maxItems = 1 })).GetProperty("elements").GetProperty("items")[0]);

        JsonElement text = await server.CallOkAsync("get_object", new { handle, address = key });

        Assert.Equal("00000000", text.GetProperty("text").GetProperty("value").GetString());
        Assert.Equal(0, text.GetProperty("redactions").GetProperty("objectContents").GetInt32());
        // The layout's bytes come too: the string's length, 8, then "00000000" in UTF-16 and its null character.
        Assert.EndsWith("08000000" + string.Concat(Enumerable.Repeat("3000", 8)) + "0000", text.GetProperty("layout").GetProperty("bytes").GetString());
    }

    [Fact]
    public async Task An_address_inside_an_object_is_an_unknown_object()
    {
        string dump = Dump();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();
        string handle = (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;
        ulong dictionary = ulong.Parse(Dictionary(dump).AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

        Assert.Equal("unknown-object", await server.CallFailingAsync("get_object", new { handle, address = $"0x{dictionary + 8:x}" }));

        await server.CallOkAsync("get_object", new { handle, address = $"0x{dictionary:X}" });
    }

    [Fact]
    public async Task A_type_no_object_has_points_to_list_types_which_points_to_the_objects_of_its_largest_type()
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();
        string handle = (await server.CallOkAsync("open_dump", new { path = Dump() })).GetProperty("handle").GetString()!;

        // The name as C# writes it, which is not the name the runtime gives the type.
        JsonElement none = await server.CallOkAsync("list_objects", new { handle, type = "System.Collections.Generic.Dictionary<string, Session>" });
        Assert.Equal((0, 0L), (none.GetProperty("page").GetProperty("total").GetInt32(), none.GetProperty("bytes").GetInt64()));
        Assert.Empty(none.GetProperty("objects").EnumerateArray());
        JsonElement toTypes = Assert.Single(none.GetProperty("next").EnumerateArray());
        Assert.Equal(("list_types", "Dictionary"), (toTypes.GetProperty("tool").GetString(), toTypes.GetProperty("arguments").GetProperty("nameContains").GetString()));

        JsonElement types = await server.CallOkAsync("list_types", new { handle, nameContains = "Dictionary" });
        JsonElement largest = types.GetProperty("types")[0];
        Assert.Equal(largest.GetProperty("type").GetString(), Hint(types, "list_objects").GetProperty("type").GetString());

        JsonElement objects = await server.CallOkAsync("list_objects", new { handle, type = largest.GetProperty("type").GetString() });
        Assert.Equal(largest.GetProperty("count").GetInt64(), objects.GetProperty("page").GetProperty("total").GetInt64());
        Assert.Equal(objects.GetProperty("objects")[0].GetProperty("address").GetString(), Hint(objects, "find_roots").GetProperty("address").GetString());
    }

    [Fact]
    public async Task An_event_lists_its_subscribers_methods_a_page_at_a_time_as_the_command_line_does()
    {
        string dump = CorpusToolTests.CorpusDumps().SingleOrDefault(d => Path.GetFileName(Path.GetDirectoryName(d)) == "event-handler-leak.net11.0")
            ?? throw CorpusToolTests.SkipNoCorpus();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();
        string handle = (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;
        // The event's delegate: the first step of the path the leak finding cites.
        string @event = Analyze(dump, "DM0100").Evidence.Values.OfType<ObjectPathEvidence>().First().Steps[0].Address;

        JsonElement first = await server.CallOkAsync("get_object", new { handle, address = @event, maxItems = 3 });
        DelegateInvocations calls = first.GetProperty("delegate").Deserialize(AnalysisJsonContext.Default.DelegateCalls)!.Invocations;
        Assert.Equal((20_000L, 0, true), (calls.Total, calls.Skip, calls.Truncated));
        Assert.Equal([0, 1, 2], calls.Items.Select(i => i.Index));
        Assert.Equal((20_000, true), (first.GetProperty("page").GetProperty("total").GetInt32(), first.GetProperty("page").GetProperty("truncated").GetBoolean()));
        Assert.Equal(calls.Items[0].Target!.Address, Hint(first, "get_object", "See the object the delegate calls its first method on.").GetProperty("address").GetString());

        JsonElement more = Hint(first, "get_object", "More methods follow.");
        JsonElement second = await server.CallOkAsync("get_object", new { handle, address = @event, maxItems = 3, cursor = more.GetProperty("cursor").GetString() });
        DelegateInvocations page = second.GetProperty("delegate").Deserialize(AnalysisJsonContext.Default.DelegateCalls)!.Invocations;
        DelegateInvocations cli = CliObject(dump, @event, "--max-elements", "3", "--element-offset", "3").Delegate!.Invocations;
        Assert.Equal((cli.Total, 3, cli.Truncated), (page.Total, page.Skip, page.Truncated));
        Assert.Equal(cli.Items, page.Items);
        Assert.Equal([3, 4, 5], page.Items.Select(i => i.Index));
        Assert.All(page.Items, i => Assert.Equal("DumpMiner.Corpus.Scenarios.Pricing.PriceWidget.OnPriceChanged", i.Method!.Name));
    }

    // The arguments of the one call of this tool that a result suggests next.
    private static JsonElement Hint(JsonElement view, string tool) =>
        view.GetProperty("next").EnumerateArray().Single(h => h.GetProperty("tool").GetString() == tool).GetProperty("arguments");

    // The arguments of the call of this tool that a result suggests next for this reason.
    private static JsonElement Hint(JsonElement view, string tool, string reason) =>
        view.GetProperty("next").EnumerateArray().Single(h => h.GetProperty("tool").GetString() == tool && h.GetProperty("reason").GetString() == reason).GetProperty("arguments");

    private static JsonElement Field(JsonElement view, string name) =>
        view.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("name").GetString() == name);

    private static string Key(JsonElement entry) =>
        entry.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("name").GetString() == "key").GetProperty("address").GetString()!;

    // The dictionary the analysis cites, read with the command-line tool.
    private static string Dictionary(string dump) => Analyze(dump, "DM0101").Evidence.Values.OfType<ObjectPathEvidence>().Single().Steps[0].Address;

    private static AnalysisReport Analyze(string dump, string rule) =>
        JsonSerializer.Deserialize(Cli("analyze", dump, "--json", "--rule", rule), AnalysisJsonContext.Default.AnalysisReport)!;

    private static ObjectReport CliObject(string dump, string address, params string[] options) =>
        JsonSerializer.Deserialize(Cli(["object", dump, address, "--json", .. options]), AnalysisJsonContext.Default.ObjectReport)!;

    private static string Cli(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(args, output, error, TestContext.Current.CancellationToken);
        Assert.True(exitCode == CliApp.Success, error.ToString());
        return output.ToString();
    }

    private static string Dump() =>
        CorpusToolTests.CorpusDumps().SingleOrDefault(d => Path.GetFileName(Path.GetDirectoryName(d)) == Case) ?? throw CorpusToolTests.SkipNoCorpus();
}
