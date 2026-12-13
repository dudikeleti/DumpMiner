// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using DumpMiner.Mcp;
using ModelContextProtocol.Client;

namespace DumpMiner.Tests.Mcp;

/// <summary><c>compare_objects</c> through a real server, against the command line's <c>compare-objects</c>.</summary>
public sealed class CompareObjectsToolTests
{
    [Fact]
    public async Task The_tool_is_read_only_and_publishes_its_output_schema()
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();

        McpClientTool tool = (await server.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken)).Single(t => t.Name == "compare_objects");

        using var published = JsonDocument.Parse(McpSchemas.ObjectComparisonView.Open());
        Assert.True(JsonElement.DeepEquals(published.RootElement, tool.ProtocolTool.OutputSchema!.Value));
        Assert.True(tool.ProtocolTool.Annotations is { ReadOnlyHint: true, IdempotentHint: true });
    }

    [Theory]
    [MemberData(nameof(CorpusToolTests.Cases), MemberType = typeof(CorpusToolTests))]
    public async Task Arrays_and_objects_compare_as_on_the_command_line_and_array_contents_only_when_the_user_allows_them(string id)
    {
        string dump = CorpusToolTests.CorpusDumps().SingleOrDefault(d => Path.GetFileName(Path.GetDirectoryName(d)) == id) ?? throw CorpusToolTests.SkipNoCorpus();
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--offline"]);
        await using McpServerProcess open = await DumpMinerProcess.StartServerAsync(["--offline", "--include-object-contents"]);
        string handle = (await server.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;
        string openHandle = (await open.CallOkAsync("open_dump", new { path = dump })).GetProperty("handle").GetString()!;
        string[] arrays = Addresses(await server.CallOkAsync("list_objects", new { handle, type = "System.Byte[]", maxItems = 2 }));
        string[] exceptions = Addresses(await server.CallOkAsync("list_exceptions", new { handle, maxItems = 2 }), "exceptions");

        // Two byte arrays a page of 3 at a time: values withheld, then given when the user allows them.
        JsonElement withheld = await server.CallOkAsync("compare_objects", new { handle, left = arrays[0], right = arrays[1], maxItems = 3 });
        JsonElement given = await open.CallOkAsync("compare_objects", new { handle = openHandle, left = arrays[0], right = arrays[1], maxItems = 3 });
        ObjectComparison cli = Cli(dump, arrays[0], arrays[1], "--max-elements", "3");
        AssertSame(cli, given, withheld: false);
        AssertSame(cli, withheld, withheld: true);
        Assert.Equal(cli.Differences + cli.NotCompared, withheld.GetProperty("page").GetProperty("total").GetInt32());

        if (cli.Elements!.NextElement is { } nextElement)
        {
            JsonElement hint = withheld.GetProperty("next").EnumerateArray().Single(n => n.GetProperty("arguments").TryGetProperty("cursor", out _));
            JsonElement next = await server.CallOkAsync("compare_objects", JsonSerializer.Deserialize<JsonObject>(hint.GetProperty("arguments").GetRawText()));
            AssertSame(Cli(dump, arrays[0], arrays[1], "--max-elements", "3", "--element-offset", $"{nextElement}"), next, withheld: true);
        }
        else
        {
            Assert.Equal(JsonValueKind.Null, withheld.GetProperty("page").GetProperty("nextCursor").ValueKind);
        }

        // Two exception objects field by field; each hint compares what a differing reference field points to.
        JsonElement fields = await server.CallOkAsync("compare_objects", new { handle, left = exceptions[0], right = exceptions[1] });
        ObjectComparison cliFields = Cli(dump, exceptions[0], exceptions[1]);
        AssertSame(cliFields, fields, withheld: false);
        string[] expectedHints = [.. cliFields.Fields!
            .Where(f => f is { Equal: false, Left: { Kind: ObjectValueKind.Reference, Address: { } }, Right: { Kind: ObjectValueKind.Reference, Address: { } } } && f.Left.ObjectType == f.Right.ObjectType)
            .Take(3).Select(f => $"{f.Left!.Address} {f.Right!.Address}")];
        Assert.Equal(expectedHints, fields.GetProperty("next").EnumerateArray().Select(n => $"{n.GetProperty("arguments").GetProperty("left").GetString()} {n.GetProperty("arguments").GetProperty("right").GetString()}"));
    }

    // The result is the command line's comparison, with the elements' values withheld when asked.
    private static void AssertSame(ObjectComparison cli, JsonElement view, bool withheld)
    {
        ObjectComparison expected = withheld && cli.Elements is { Items.Count: > 0 } elements
            ? cli with { Elements = elements with { Items = [.. elements.Items.Select(i => i with { Left = i.Left is null ? null : i.Left with { Value = null }, Right = i.Right is null ? null : i.Right with { Value = null } })] } }
            : cli;
        JsonObject expectedNode = JsonSerializer.SerializeToNode(expected, AnalysisJsonContext.Default.ObjectComparison)!.AsObject();
        expectedNode.Remove("tool");
        expectedNode.Remove("dump");
        JsonObject actual = JsonNode.Parse(view.GetRawText())!.AsObject();
        foreach (string name in (string[])["handle", "page", "redactions", "next"])
        {
            actual.Remove(name);
        }

        Assert.Equal(expectedNode.ToJsonString(), actual.ToJsonString());
        Assert.Equal(withheld && cli.Elements is { Items.Count: > 0 } ? 1 : 0, view.GetProperty("redactions").GetProperty("objectContents").GetInt32());
    }

    private static ObjectComparison Cli(string dump, string left, string right, params string[] options)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(["compare-objects", dump, left, right, "--offline", "--json", .. options], output, error, TestContext.Current.CancellationToken);
        Assert.True(exitCode == CliApp.Success, error.ToString());
        return JsonSerializer.Deserialize(output.ToString(), AnalysisJsonContext.Default.ObjectComparison)!;
    }

    private static string[] Addresses(JsonElement list, string property = "objects") =>
        [.. list.GetProperty(property).EnumerateArray().Select(o => o.GetProperty("address").GetString()!)];
}
