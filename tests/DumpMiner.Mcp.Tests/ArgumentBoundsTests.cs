// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace DumpMiner.Tests.Mcp;

/// <summary>The bounds and defaults an input schema lists are the ones the server applies.</summary>
public sealed partial class ArgumentBoundsTests : IAsyncLifetime
{
    // Arguments that get past every check a tool makes before it looks the handle up.
    private static readonly Dictionary<string, JsonNode> Required = new()
    {
        ["handle"] = "zzzz-1",
        ["findingId"] = "F1",
        ["evidenceIds"] = new JsonArray("E1"),
        ["names"] = new JsonArray("App.dll"),
        ["value"] = "0x1000",
        ["address"] = "0x1000",
        ["length"] = 16,
        ["left"] = "0x1000",
        ["right"] = "0x2000",
        ["thread"] = 1,
        ["target"] = "0x1000",
        ["cuts"] = new JsonArray("root:x"),
        ["handles"] = new JsonArray("zzzz-1", "zzzz-2"),
        ["type"] = "System.String",
    };

    private static readonly (string Keyword, int Beyond)[] Bounds = [("minimum", -1), ("maximum", 1), ("minItems", -1), ("maxItems", 1)];

    private McpServerProcess _server = null!;
    private IList<McpClientTool> _tools = null!;

    public async ValueTask InitializeAsync()
    {
        // Every tool is offered and takes its arguments: save_memory refuses every call without the process's data.
        _server = await DumpMinerProcess.StartServerAsync(["--allow-reproduce", "--include-object-contents", "--write-files-to", Path.Combine(Path.GetTempPath(), $"dumpminer-bounds-{Guid.NewGuid():N}")]);
        _tools = await _server.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync() => _server.DisposeAsync();

    [Fact]
    public async Task Every_listed_bound_is_the_servers()
    {
        int checkedBounds = 0;
        foreach (McpClientTool tool in _tools)
        {
            foreach (JsonProperty property in tool.ProtocolTool.InputSchema.GetProperty("properties").EnumerateObject())
            {
                foreach ((string keyword, int step) in Bounds)
                {
                    if (!property.Value.TryGetProperty(keyword, out JsonElement bound))
                    {
                        continue;
                    }

                    int value = bound.GetInt32();
                    bool items = keyword.EndsWith("Items", StringComparison.Ordinal);
                    string within = await CallAsync(tool.Name, property.Name, items ? Items(property.Name, value) : value);
                    string outside = await CallAsync(tool.Name, property.Name, items ? Items(property.Name, value + step) : value + step);

                    Assert.True(within != "invalid-arguments", $"{tool.Name}.{property.Name} = {keyword} {value} is refused.");
                    Assert.True(outside == "invalid-arguments", $"{tool.Name}.{property.Name} beyond {keyword} {value} is not refused: {outside}.");
                    checkedBounds++;
                }
            }
        }

        // Every page size, frame count, threshold and list of every tool.
        Assert.True(checkedBounds > 60, $"Only {checkedBounds} bounds were checked.");
    }

    [Fact]
    public void Every_number_has_its_bounds_and_every_optional_argument_its_default()
    {
        foreach (McpClientTool tool in _tools)
        {
            JsonElement schema = tool.ProtocolTool.InputSchema;
            string[] required = schema.TryGetProperty("required", out JsonElement names) ? [.. names.EnumerateArray().Select(n => n.GetString()!)] : [];
            foreach (JsonProperty property in schema.GetProperty("properties").EnumerateObject())
            {
                string name = $"{tool.Name}.{property.Name}";
                bool nullable = property.Value.TryGetProperty("type", out JsonElement type) && type.ValueKind == JsonValueKind.Array;
                if (IsType(property.Value, "integer") && property.Name != "thread")
                {
                    Assert.True(property.Value.TryGetProperty("minimum", out _), $"{name} has no minimum.");
                }

                if (IsType(property.Value, "array") && !nullable && property.Name != "kinds")
                {
                    Assert.True(property.Value.TryGetProperty("minItems", out _) && property.Value.TryGetProperty("maxItems", out _), $"{name} has no bounds.");
                }

                if (!required.Contains(property.Name) && !nullable)
                {
                    Assert.True(property.Value.TryGetProperty("default", out _), $"{name} has no default.");
                }

                // The schema states the bounds and the default; the text says what the argument means.
                string description = property.Value.GetProperty("description").GetString()!;
                Assert.False(NumbersInParentheses().IsMatch(description), $"{name} repeats a bound or a default: {description}");
            }
        }
    }

    [Fact]
    public void The_listed_defaults_are_those_the_documentation_gives()
    {
        JsonElement properties(string tool) => _tools.Single(t => t.Name == tool).ProtocolTool.InputSchema.GetProperty("properties");

        Assert.Equal(20, properties("list_types").GetProperty("maxItems").GetProperty("default").GetInt32());
        Assert.Equal(0, properties("list_types").GetProperty("minBytes").GetProperty("default").GetInt64());
        Assert.Equal(1_048_576, properties("get_retained").GetProperty("minBytes").GetProperty("default").GetInt64());
        Assert.Equal("owners", properties("get_retained").GetProperty("list").GetProperty("default").GetString());
        Assert.Equal("heap", properties("analyze_dump").GetProperty("maxCost").GetProperty("default").GetString());
        Assert.True(properties("diff_dumps").GetProperty("owners").GetProperty("default").GetBoolean());
        Assert.Equal(400, properties("decompile").GetProperty("maxLines").GetProperty("default").GetInt32());
        Assert.Equal(20, properties("reproduce_exception").GetProperty("timeLimitSeconds").GetProperty("default").GetInt32());
        Assert.Equal(300, properties("reproduce_exception").GetProperty("timeLimitSeconds").GetProperty("maximum").GetInt32());
    }

    [Theory]
    [InlineData(null, 4)]
    [InlineData(new[] { "--max-open-dumps", "2" }, 2)]
    [InlineData(new[] { "--max-open-dumps", "16" }, 8)]
    public async Task Diff_dumps_takes_no_more_dumps_than_the_server_keeps_open(string[]? options, int most)
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(options);
        IList<McpClientTool> tools = await server.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);

        JsonElement handles = tools.Single(t => t.Name == "diff_dumps").ProtocolTool.InputSchema.GetProperty("properties").GetProperty("handles");

        Assert.Equal(most, handles.GetProperty("maxItems").GetInt32());
        Assert.Equal("unknown-handle", await server.CallFailingAsync("diff_dumps", new { handles = Enumerable.Range(1, most).Select(i => $"zzzz-{i}") }));
        Assert.Equal("invalid-arguments", await server.CallFailingAsync("diff_dumps", new { handles = Enumerable.Range(1, most + 1).Select(i => $"zzzz-{i}") }));
    }

    [Fact]
    public async Task A_refusal_names_the_argument_and_its_bounds()
    {
        CallToolResult result = await _server.CallAsync("list_types", new { handle = "zzzz-1", maxItems = 201 });

        string text = McpServerProcess.TextOf(result);
        Assert.Contains("maxItems must be from 1 to 200; it is 201.", text, StringComparison.Ordinal);
    }

    private static bool IsType(JsonElement schema, string type) =>
        schema.TryGetProperty("type", out JsonElement value)
        && (value.ValueKind == JsonValueKind.String ? value.GetString() == type : value.EnumerateArray().Any(t => t.GetString() == type));

    private static JsonArray Items(string property, int count) =>
        [.. Enumerable.Range(0, Math.Max(count, 0)).Select(i => (JsonNode)(property == "handles" ? $"zzzz-{i + 1}" : $"{Required[property]![0]!.GetValue<string>()}{i}"))];

    // The error code of a call with every required argument and one argument set to value.
    private async Task<string> CallAsync(string tool, string property, JsonNode value)
    {
        JsonElement schema = _tools.Single(t => t.Name == tool).ProtocolTool.InputSchema;
        var arguments = new Dictionary<string, object?>();
        string[] required = schema.TryGetProperty("required", out JsonElement names) ? [.. names.EnumerateArray().Select(n => n.GetString()!)] : [];
        foreach (string name in required)
        {
            arguments[name] = JsonSerializer.SerializeToElement(Required[name]);
        }

        // Arguments a tool needs one of, which its schema cannot list as required.
        if (tool switch { "list_objects" or "query_heap" => "type", "get_stack" => "thread", _ => null } is { } oneOf)
        {
            arguments[oneOf] = JsonSerializer.SerializeToElement(Required[oneOf]);
        }

        // A least number of objects is that of a group.
        if ((tool, property) == ("query_heap", "minCount"))
        {
            arguments["groupBy"] = JsonSerializer.SerializeToElement(new JsonArray("type()"));
        }

        arguments[property] = JsonSerializer.SerializeToElement(value);
        CallToolResult result = await _server.Client.CallToolAsync(tool, arguments, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.IsError, $"{tool} did not fail: {McpServerProcess.TextOf(result)}");
        return JsonElement.Parse(McpServerProcess.TextOf(result)).GetProperty("error").GetProperty("code").GetString()!;
    }

    [GeneratedRegex(@"\(\d+-\d+|default \d|default (true|false)\)")]
    private static partial Regex NumbersInParentheses();
}
