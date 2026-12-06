// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using DumpMiner.AI;
using DumpMiner.Analysis;
using DumpMiner.Tests.Analysis;

namespace DumpMiner.Tests.AI;

/// <summary>Checks what each provider adapter puts on the wire, against a local server that speaks its API.</summary>
public sealed class ProviderTests
{
    private const string Answer = """{"statements":[{"kind":"fact","citations":["F1"],"text":"Threads 4 and 5 are deadlocked."}]}""";

    private static readonly ExplanationRequest Request = new() { FindingIds = [], IncludeExceptionMessages = false, IncludePaths = false };

    [Fact]
    public async Task Ollama_request_sets_the_context_window_and_turns_thinking_off()
    {
        await using var server = await FakeModelServer.StartAsync(Answer);

        Explanation explanation = await Explain(server, ModelProvider.Ollama);

        Assert.Equal(ExplanationStatus.Complete, explanation.Status);
        Assert.Equal(StatementStatus.Accepted, Assert.Single(explanation.Statements).Status);
        Assert.Equal(120, explanation.Usage?.InputTokens);
        var (path, authorization, body) = Assert.Single(server.Requests);
        Assert.Equal("/api/chat", path);
        Assert.Null(authorization);
        Assert.Equal("m", body["model"]?.GetValue<string>());
        Assert.False(body["stream"]?.GetValue<bool>());
        Assert.False(body["think"]?.GetValue<bool>());
        Assert.Equal(0, body["options"]?["temperature"]?.GetValue<double>());
        Assert.True(body["options"]?["num_ctx"]?.GetValue<int>() >= 8192);
        AssertAnswerSchema(body["format"]);
    }

    [Fact]
    public async Task OpenAI_request_asks_for_the_answer_schema_and_sends_the_key()
    {
        await using var server = await FakeModelServer.StartAsync(Answer);

        Explanation explanation = await Explain(server, ModelProvider.OpenAI, apiKey: "sk-test");

        Assert.Equal(ExplanationStatus.Complete, explanation.Status);
        Assert.Equal(StatementStatus.Accepted, Assert.Single(explanation.Statements).Status);
        var (path, authorization, body) = Assert.Single(server.Requests);
        Assert.Equal("/v1/chat/completions", path);
        Assert.Equal("Bearer sk-test", authorization);
        Assert.Null(body["temperature"]);
        Assert.Equal("json_schema", body["response_format"]?["type"]?.GetValue<string>());
        AssertAnswerSchema(body["response_format"]?["json_schema"]?["schema"]);
    }

    [Theory]
    [InlineData(ModelProvider.Ollama, 404, ErrorCode.AIModelNotFound)]
    [InlineData(ModelProvider.OpenAI, 404, ErrorCode.AIModelNotFound)]
    [InlineData(ModelProvider.OpenAI, 401, ErrorCode.AIRequestFailed)]
    public async Task Refusal_by_the_server_is_classified(ModelProvider provider, int status, ErrorCode expected)
    {
        await using var server = await FakeModelServer.StartAsync(Answer, status);

        Explanation explanation = await Explain(server, provider, apiKey: "sk-test-0123456789");

        Assert.Equal(ExplanationStatus.Failed, explanation.Status);
        Assert.Equal(expected, explanation.Error?.Code);
        Assert.DoesNotContain("sk-test-0123456789", explanation.Error?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Server_that_is_not_running_is_unavailable()
    {
        // A bound socket that does not listen refuses connections, and no other process can take its port.
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var address = new Uri($"http://127.0.0.1:{((IPEndPoint)socket.LocalEndPoint!).Port}");

        using var connection = ModelConnection.Create(new ModelSettings { Provider = ModelProvider.Ollama, Model = "m", Endpoint = address });
        Explanation explanation = await new Explainer(connection).ExplainAsync(SampleReport.Create(), Request, TestContext.Current.CancellationToken);

        Assert.Equal(ErrorCode.AIUnavailable, explanation.Error?.Code);
    }

    private static async Task<Explanation> Explain(FakeModelServer server, ModelProvider provider, string? apiKey = null)
    {
        var settings = new ModelSettings
        {
            Provider = provider,
            Model = "m",
            Endpoint = provider == ModelProvider.Ollama ? server.Address : new Uri(server.Address, "v1"),
            ApiKey = apiKey,
        };
        using var connection = ModelConnection.Create(settings);
        return await new Explainer(connection).ExplainAsync(SampleReport.Create(), Request, TestContext.Current.CancellationToken);
    }

    private static void AssertAnswerSchema(JsonNode? schema)
    {
        Assert.NotNull(schema);
        Assert.Equal("object", schema["type"]?.GetValue<string>());
        Assert.False(schema["additionalProperties"]?.GetValue<bool>());
        JsonNode? statement = schema["properties"]?["statements"]?["items"];
        Assert.Equal(["kind", "citations", "text"], statement?["required"]?.AsArray().Select(n => n!.GetValue<string>()));
    }
}
