// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Mcp;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace DumpMiner.Tests.Mcp;

/// <summary>The user's observability servers, as an investigation asks them about a trace, and what it sends them.</summary>
public sealed class TraceSourcesTests
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";
    private const string SpanId = "00f067aa0ba902b7";
    private static readonly DateTimeOffset Start = new(2026, 12, 12, 9, 30, 15, TimeSpan.Zero);

    [Fact]
    public async Task Sources_are_read_with_secrets_from_the_environment()
    {
        await using TraceSources sources = TraceSources.Parse(
            """
            {
              // Comments are allowed.
              "sources": {
                "datadog": {
                  "url": "https://mcp.datadoghq.eu/v1/mcp",
                  "headers": { "Authorization": "Bearer ${DD_ACCESS_TOKEN}" },
                  "calls": [ { "tool": "get_datadog_trace", "arguments": { "trace_id": "{traceId}" } } ]
                },
                "local": { "command": "otel-mcp", "args": ["--port", "${PORT}"], "calls": [ { "tool": "logs", "arguments": { "query": "trace_id:{traceId}", "from": "{from}" } } ] }
              }
            }
            """,
            Environment(("DD_ACCESS_TOKEN", "secret"), ("PORT", "4317")));

        Assert.Equal(["datadog", "local"], sources.Names);
    }

    [Theory]
    [InlineData("""{}""", "one property, \"sources\"")]
    [InlineData("""{"sources": {}}""", "one property, \"sources\"")]
    [InlineData("""{"sources": {"a": {"url": "https://x.example/mcp", "calls": [{"tool": "t", "arguments": {"id": "{traceId}"}}]}}, "more": 1}""", "one property, \"sources\"")]
    [InlineData("""{"sources": {"a": {"url": "https://x.example/mcp", "token": "x", "calls": [{"tool": "t", "arguments": {"id": "{traceId}"}}]}}}""", "unknown property \"token\"")]
    [InlineData("""{"sources": {"a": {"url": "https://x.example/mcp", "command": "x", "calls": [{"tool": "t", "arguments": {"id": "{traceId}"}}]}}}""", "either \"url\" or \"command\"")]
    [InlineData("""{"sources": {"a": {"calls": [{"tool": "t", "arguments": {"id": "{traceId}"}}]}}}""", "either \"url\" or \"command\"")]
    [InlineData("""{"sources": {"a": {"url": "ftp://x.example/mcp", "calls": [{"tool": "t", "arguments": {"id": "{traceId}"}}]}}}""", "not an http or https address")]
    [InlineData("""{"sources": {"a": {"url": "https://x.example/mcp", "args": ["x"], "calls": [{"tool": "t", "arguments": {"id": "{traceId}"}}]}}}""", "takes \"headers\"")]
    [InlineData("""{"sources": {"a": {"command": "x", "headers": {"a": "b"}, "calls": [{"tool": "t", "arguments": {"id": "{traceId}"}}]}}}""", "takes \"args\" and \"env\"")]
    [InlineData("""{"sources": {"a": {"url": "https://x.example/mcp", "calls": []}}}""", "needs \"calls\"")]
    [InlineData("""{"sources": {"a": {"url": "https://x.example/mcp", "calls": [{"tool": "t", "arguments": {"id": "{threadId}"}}]}}}""", "has {threadId}")]
    [InlineData("""{"sources": {"a": {"url": "https://x.example/mcp", "calls": [{"tool": "t", "arguments": {"service": "orders"}}]}}}""", "asks nothing about the trace")]
    [InlineData("""{"sources": {"a": {"url": "https://x.example/mcp", "calls": [{"name": "t"}]}}}""", "must be {\"tool\"")]
    [InlineData("""{"sources": {"a": {"url": "https://x.example/mcp", "headers": {"Authorization": "Bearer ${NO_SUCH_VARIABLE}"}, "calls": [{"tool": "t", "arguments": {"id": "{traceId}"}}]}}}""", "NO_SUCH_VARIABLE, which is not set")]
    [InlineData("""not json""", "not JSON")]
    [InlineData("""{"sources": {"a": {"url": "https://x.example/mcp", "calls": [{"tool": "t", "arguments": {"id": "{traceId}"}}]}, "a": {"command": "x", "calls": [{"tool": "t", "arguments": {"id": "{traceId}"}}]}}}""", "not JSON")]
    public void Settings_that_do_not_describe_sources_are_refused_with_what_is_wrong(string json, string expected)
    {
        TraceSourceException failure = Assert.Throws<TraceSourceException>(() => TraceSources.Parse(json, Environment()));

        Assert.Contains(expected, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Placeholders_are_filled_with_the_trace_alone()
    {
        JsonObject template = JsonNode.Parse("""{"query": "trace_id:{traceId} span:{spanId}", "range": {"from": "{from}", "to": "{to}", "at": "{start}"}, "limit": 50, "tags": ["{traceId}"]}""")!.AsObject();

        JsonObject? filled = TraceSources.Fill(template, new TraceContext(TraceId, SpanId, Start));

        Assert.Equal(
            """{"query":"trace_id:4bf92f3577b34da6a3ce929d0e0e4736 span:00f067aa0ba902b7","range":{"from":"2026-12-12T09:15:15Z","to":"2026-12-12T10:30:15Z","at":"2026-12-12T09:30:15Z"},"limit":50,"tags":["4bf92f3577b34da6a3ce929d0e0e4736"]}""",
            filled!.ToJsonString());
        Assert.Null(TraceSources.Fill(template, new TraceContext(TraceId, SpanId, null)));
        Assert.Null(TraceSources.Fill(template, new TraceContext(TraceId, null, Start)));
    }

    [Fact]
    public async Task A_source_gets_exactly_its_calls_filled_in_and_its_answers_come_back()
    {
        await using var server = new FakeServer();
        await using var sources = new TraceSources([new TraceSource(
            "apm",
            [
                new TraceCall("get_trace", JsonNode.Parse("""{"trace_id": "{traceId}"}""")!.AsObject()),
                new TraceCall("search_logs", JsonNode.Parse("""{"query": "trace_id:{traceId}", "from": "{from}", "to": "{to}"}""")!.AsObject()),
                new TraceCall("no_such_tool", JsonNode.Parse("""{"id": "{traceId}"}""")!.AsObject()),
                new TraceCall("failing", JsonNode.Parse("""{"id": "{spanId}"}""")!.AsObject()),
            ],
            server.ConnectAsync,
            null)]);

        JsonArray results = await sources.QueryAsync("apm", new TraceContext(TraceId, SpanId, Start), TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                """get_trace {"trace_id":"4bf92f3577b34da6a3ce929d0e0e4736"}""",
                """search_logs {"query":"trace_id:4bf92f3577b34da6a3ce929d0e0e4736","from":"2026-12-12T09:15:15Z","to":"2026-12-12T10:30:15Z"}""",
                """failing {"id":"00f067aa0ba902b7"}""",
            ],
            server.Received);
        Assert.Equal("orders", results[0]!["result"]!["spans"]![0]!["service"]!.GetValue<string>());
        Assert.Equal("no spans matched", results[1]!["result"]!.GetValue<string>());
        Assert.Equal("apm has no tool no_such_tool.", results[2]!["error"]!.GetValue<string>());
        Assert.Equal("rate limited", results[3]!["error"]!.GetValue<string>());
        Assert.Equal("""{"trace_id":"4bf92f3577b34da6a3ce929d0e0e4736"}""", results[0]!["arguments"]!.ToJsonString());
    }

    [Fact]
    public async Task A_call_the_dump_has_no_value_for_is_not_made()
    {
        await using var server = new FakeServer();
        await using var sources = new TraceSources([new TraceSource("apm", [new TraceCall("search_logs", JsonNode.Parse("""{"from": "{from}"}""")!.AsObject())], server.ConnectAsync, null)]);

        JsonArray results = await sources.QueryAsync("apm", new TraceContext(TraceId, null, null), TestContext.Current.CancellationToken);

        Assert.Empty(server.Received);
        Assert.StartsWith("Not asked:", results[0]!["error"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_source_that_cannot_be_reached_is_an_error_of_each_call()
    {
        var said = new List<string>();
        await using var sources = new TraceSources([new TraceSource(
            "apm",
            [new TraceCall("get_trace", JsonNode.Parse("""{"trace_id": "{traceId}"}""")!.AsObject())],
            _ => throw new HttpRequestException("Connection refused (mcp.example:443)"),
            said.Add)]);

        JsonArray results = await sources.QueryAsync("apm", new TraceContext(TraceId, null, null), TestContext.Current.CancellationToken);

        Assert.Equal("apm could not be reached.", results[0]!["error"]!.GetValue<string>());
        Assert.Contains(said, line => line.Contains("Connection refused", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_long_text_is_cut()
    {
        await using var server = new FakeServer();
        await using var sources = new TraceSources([new TraceSource("apm", [new TraceCall("long", JsonNode.Parse("""{"id": "{traceId}"}""")!.AsObject())], server.ConnectAsync, null)]);

        JsonArray results = await sources.QueryAsync("apm", new TraceContext(TraceId, null, null), TestContext.Current.CancellationToken);

        string text = results[0]!["result"]!.GetValue<string>();
        Assert.StartsWith(new string('x', TraceSources.MaxTextLength), text, StringComparison.Ordinal);
        Assert.EndsWith(" [1000 more characters cut]", text, StringComparison.Ordinal);
    }

    private static Func<string, string?> Environment(params (string Name, string Value)[] variables) =>
        name => variables.FirstOrDefault(v => v.Name == name).Value;

    /// <summary>An observability server in this process that records every call it receives.</summary>
    internal sealed class FakeServer : IAsyncDisposable
    {
        private static readonly string[] ToolNames = ["get_trace", "search_logs", "failing", "long"];

        private readonly ConcurrentQueue<string> _received = new();
        private readonly List<IAsyncDisposable> _owned = [];
        private readonly List<Task> _running = [];
        private readonly CancellationTokenSource _stop = new();

        /// <summary>Every call, as its tool and its arguments' JSON, in the order received.</summary>
        public IReadOnlyList<string> Received => [.. _received];

        public async Task<McpClient> ConnectAsync(CancellationToken cancellationToken)
        {
            var toServer = new Pipe();
            var toClient = new Pipe();
            var options = new McpServerOptions
            {
                ServerInfo = new Implementation { Name = "fake-apm", Version = "1.0" },
                Capabilities = new ServerCapabilities { Tools = new ToolsCapability() },
                Handlers = new McpServerHandlers
                {
                    ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult
                    {
                        Tools = [.. ToolNames.Select(name => new Tool { Name = name, InputSchema = JsonElement.Parse("""{"type":"object"}""") })],
                    }),
                    CallToolHandler = (request, _) =>
                    {
                        string arguments = JsonSerializer.Serialize(request.Params!.Arguments ?? new Dictionary<string, JsonElement>());
                        _received.Enqueue($"{request.Params.Name} {arguments}");
                        return ValueTask.FromResult(request.Params.Name switch
                        {
                            "get_trace" => new CallToolResult { Content = [new TextContentBlock { Text = """{"spans":[{"service":"orders","error":"timeout"}]}""" }] },
                            "failing" => new CallToolResult { Content = [new TextContentBlock { Text = "rate limited" }], IsError = true },
                            "long" => new CallToolResult { Content = [new TextContentBlock { Text = new string('x', TraceSources.MaxTextLength + 1000) }] },
                            _ => new CallToolResult { Content = [new TextContentBlock { Text = "no spans matched" }] },
                        });
                    },
                },
            };
            McpServer server = McpServer.Create(new StreamServerTransport(toServer.Reader.AsStream(), toClient.Writer.AsStream(), "fake-apm"), options);
            _owned.Add(server);
            _running.Add(server.RunAsync(_stop.Token));
            McpClient client = await McpClient.CreateAsync(new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream()), cancellationToken: cancellationToken);
            return client;
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            foreach (Task running in _running)
            {
                try
                {
                    await running;
                }
                catch (OperationCanceledException)
                {
                }
            }

            foreach (IAsyncDisposable owned in _owned)
            {
                await owned.DisposeAsync();
            }

            _stop.Dispose();
        }
    }
}
