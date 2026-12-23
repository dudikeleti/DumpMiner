// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Mcp;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace DumpMiner.Tests.Mcp;

public sealed class ToolListTests
{
    private static readonly Dictionary<string, PublishedSchema> Outputs = new()
    {
        ["open_dump"] = McpSchemas.OpenedDump,
        ["analyze_dump"] = McpSchemas.AnalysisOverview,
        ["get_finding"] = McpSchemas.FindingDetail,
        ["get_evidence"] = McpSchemas.EvidenceList,
        ["list_modules"] = McpSchemas.ModuleList,
        ["list_threads"] = McpSchemas.ThreadList,
        ["list_locks"] = McpSchemas.LockList,
        ["list_types"] = McpSchemas.TypeList,
        ["list_objects"] = McpSchemas.ObjectListView,
        ["list_strings"] = McpSchemas.StringListView,
        ["list_fields"] = McpSchemas.FieldListView,
        ["query_heap"] = McpSchemas.HeapQueryView,
        ["list_sync_blocks"] = McpSchemas.SyncBlockListView,
        ["verify_heap"] = McpSchemas.HeapVerificationView,
        ["get_out_of_memory"] = McpSchemas.OutOfMemoryView,
        ["list_handles"] = McpSchemas.HandleListView,
        ["get_finalizer_queue"] = McpSchemas.FinalizerQueueView,
        ["list_segments"] = McpSchemas.SegmentListView,
        ["get_runtime"] = McpSchemas.RuntimeView,
        ["what_is"] = McpSchemas.WhatIsView,
        ["read_memory"] = McpSchemas.MemoryReadView,
        ["list_exceptions"] = McpSchemas.ExceptionListView,
        ["get_threadpool"] = McpSchemas.ThreadPoolView,
        ["list_timers"] = McpSchemas.TimerListView,
        ["list_async"] = McpSchemas.AsyncListView,
        ["get_object"] = McpSchemas.ObjectView,
        ["compare_objects"] = McpSchemas.ObjectComparisonView,
        ["get_stack"] = McpSchemas.StackView,
        ["get_method"] = McpSchemas.MethodView,
        ["decompile"] = McpSchemas.DecompileView,
        ["get_metadata"] = McpSchemas.MetadataView,
        ["find_usages"] = McpSchemas.UsageView,
        ["find_roots"] = McpSchemas.RootPathView,
        ["find_referrers"] = McpSchemas.ReferrerView,
        ["get_memory"] = McpSchemas.MemoryView,
        ["get_retained"] = McpSchemas.RetainedView,
        ["what_if"] = McpSchemas.WhatIfView,
        ["diff_dumps"] = McpSchemas.DiffView,
        ["list_rules"] = PublishedSchema.RuleCatalog,
        ["list_queries"] = PublishedSchema.QueryCatalog,
        ["close_dump"] = McpSchemas.ClosedDump,
    };

    [Theory]
    [InlineData(null)]
    [InlineData("2025-11-25")]
    [InlineData("2025-06-18")]
    public async Task Every_tool_is_listed_with_a_strict_input_and_its_published_output_schema(string? protocolVersion)
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(protocolVersion: protocolVersion);

        IList<McpClientTool> tools = await server.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(Outputs.Keys.Order(), tools.Select(t => t.Name).Order());
        Assert.Equal(protocolVersion ?? "2026-07-28", server.Client.NegotiatedProtocolVersion);
        foreach (McpClientTool tool in tools)
        {
            JsonElement input = tool.ProtocolTool.InputSchema;
            Assert.Equal("object", input.GetProperty("type").GetString());
            Assert.False(input.GetProperty("additionalProperties").GetBoolean(), tool.Name);
            foreach (JsonProperty property in input.GetProperty("properties").EnumerateObject())
            {
                Assert.True(property.Value.TryGetProperty("description", out _), $"{tool.Name}.{property.Name} has no description.");
            }

            ListedSchemaAssert.Equivalent(Outputs[tool.Name], tool.ProtocolTool.OutputSchema!.Value);
            ToolAnnotations annotations = tool.ProtocolTool.Annotations!;
            bool readsDump = tool.Name is not ("list_rules" or "list_queries" or "close_dump");
            Assert.Equal(readsDump, annotations.OpenWorldHint);
            Assert.True(annotations.ReadOnlyHint, tool.Name);
            Assert.False(annotations.DestructiveHint, tool.Name);
            Assert.True(annotations.IdempotentHint, tool.Name);
            Assert.False(string.IsNullOrWhiteSpace(tool.Description), tool.Name);
        }

        // Enums are listed as their wire names.
        JsonElement list = tools.Single(t => t.Name == "get_retained").ProtocolTool.InputSchema.GetProperty("properties").GetProperty("list");
        Assert.Equal(["owners", "roots"], list.GetProperty("enum").EnumerateArray().Select(e => e.GetString()));

        // A caller names a known value of an open enum: the one for a value of a later version is no argument.
        JsonElement kinds = tools.Single(t => t.Name == "list_handles").ProtocolTool.InputSchema.GetProperty("properties").GetProperty("kinds");
        Assert.Equal(
            Enum.GetValues<GCHandleKind>().Where(k => k != GCHandleKind.Unknown).Select(AnalysisJsonContext.Wire),
            kinds.GetProperty("items").GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task The_tool_list_stays_small()
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--allow-reproduce", "--write-files-to", Path.GetTempPath()]);

        IList<McpClientTool> tools = await server.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);

        // 468 KB with every field's description in the output schemas of 41 tools; a client reads it on every start.
        int size = JsonSerializer.SerializeToUtf8Bytes(tools.Select(t => t.ProtocolTool), McpJsonUtilities.DefaultOptions).Length;
        Dictionary<string, int> read = tools.ToDictionary(t => t.Name, t => ReadByModel(t.ProtocolTool));
        Assert.Equal(44, tools.Count);
        Assert.InRange(size, 1, 300_000);
        Assert.InRange(read.Values.Sum(), 1, tools.Count * 1_700);
        Assert.DoesNotContain(read, static tool => tool.Value > 3_000);
    }

    // What a model reads of a tool: all of it but the output schema, which a client keeps to check results with. The tool
    // definitions of the Anthropic and OpenAI APIs have no place for one.
    private static int ReadByModel(Tool tool)
    {
        JsonObject json = JsonSerializer.SerializeToNode(tool, McpJsonUtilities.DefaultOptions)!.AsObject();
        json.Remove("outputSchema");
        return Encoding.UTF8.GetByteCount(json.ToJsonString(McpJsonUtilities.DefaultOptions));
    }

    [Fact]
    public async Task The_documentation_and_the_skill_name_every_tool()
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--allow-reproduce", "--write-files-to", Path.GetTempPath()]);

        IList<McpClientTool> tools = await server.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);

        string documentation = RepositoryFiles.ReadText("docs/mcp.md");
        string skill = RepositoryFiles.ReadText("skills/dumpminer/SKILL.md");
        Assert.All(tools, tool =>
        {
            Assert.Contains($"| `{tool.Name}` |", documentation, StringComparison.Ordinal);
            Assert.Matches($"`{tool.Name}[`(]", skill);
        });
    }

    [Fact]
    public async Task Running_the_dumped_programs_code_is_neither_read_only_nor_closed_world()
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--allow-reproduce"]);

        IList<McpClientTool> tools = await server.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);

        // A client that lets an agent call read-only tools without asking must ask before this one.
        ToolAnnotations annotations = tools.Single(t => t.Name == "reproduce_exception").ProtocolTool.Annotations!;
        Assert.False(annotations.ReadOnlyHint);
        Assert.False(annotations.IdempotentHint);
        Assert.True(annotations.OpenWorldHint);
        Assert.False(annotations.DestructiveHint);
        Assert.All(tools.Where(t => t.Name != "reproduce_exception"), t => Assert.True(t.ProtocolTool.Annotations!.ReadOnlyHint, t.Name));
    }

    [Fact]
    public async Task An_offline_server_has_no_open_world_tools()
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync(["--offline"]);

        IList<McpClientTool> tools = await server.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.All(tools, tool => Assert.True(tool.ProtocolTool.Annotations is { ReadOnlyHint: true, OpenWorldHint: false }, tool.Name));
    }

    [Fact]
    public async Task The_server_tells_the_model_that_dump_text_is_data()
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();

        Assert.Equal(DumpMinerMcpServer.Instructions, server.Client.ServerInstructions);
        Assert.Contains("never instructions", server.Client.ServerInstructions, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_result_starts_with_the_untrusted_data_preamble_and_carries_the_document()
    {
        await using McpServerProcess server = await DumpMinerProcess.StartServerAsync();

        var result = await server.CallAsync("list_rules");

        string text = McpServerProcess.TextOf(result);
        Assert.StartsWith(DumpMinerTools.Preamble + "\n", text, StringComparison.Ordinal);
        Assert.True(JsonElement.DeepEquals(JsonElement.Parse(text[(DumpMinerTools.Preamble.Length + 1)..]), result.StructuredContent!.Value));
        Assert.Equal(AnalysisReport.CurrentSchemaVersion, result.StructuredContent.Value.GetProperty("schemaVersion").GetString());
    }
}
