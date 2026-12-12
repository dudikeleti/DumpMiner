// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Net.Sockets;
using DumpMiner.AI;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.AI;

/// <summary>Listing the models a provider has, and downloading the default Ollama model, against a local server that speaks each API.</summary>
public sealed class ModelCatalogTests
{
    // What OpenAI lists: aliases, dated snapshots, and models that do not chat.
    private static readonly string[] OpenAIList =
        ["gpt-6-luna", "gpt-6.2-sol", "gpt-6.2-sol-2026-10-01", "gpt-6-luna-2026-03-01x", "text-embedding-3-large", "whisper-2", "gpt-image-2.6-flare", "omni-moderation-latest", "o9-2026-01-01"];

    [Fact]
    public async Task Ollama_lists_its_models_that_answer_with_the_default_first()
    {
        await using var server = await FakeModelServer.StartAsync("");
        server.Listed.Clear();
        server.Listed.AddRange([("llama3.2:3b", ["completion", "tools"]), ("nomic-embed-text", ["embedding"]), (ModelSettings.DefaultOllamaModel, ["completion"]), ("old:7b", null)]);

        ModelList list = await ModelCatalog.ListAsync(Ollama(server.Address), apiKey: null, TestContext.Current.CancellationToken);

        Assert.Null(list.Error);
        Assert.True(list.IsLocal);
        Assert.Null(list.ApiKeyVariable);
        Assert.Equal([ModelSettings.DefaultOllamaModel, "llama3.2:3b", "old:7b"], list.Models.Select(m => m.Name));
        Assert.Equal([true, false, false], list.Models.Select(m => m.Recommended));
        Assert.All(list.Models, m => Assert.Equal(6_600_000_000L, m.SizeBytes));
    }

    [Fact]
    public async Task OpenAI_lists_chat_models_for_the_key_with_tested_ones_first()
    {
        await using var server = await FakeModelServer.StartAsync("");
        server.Listed.Clear();
        server.Listed.AddRange(OpenAIList.Select(id => (id, (string[]?)null)));

        var endpoint = new ModelEndpoint { Provider = ModelProvider.OpenAI, Endpoint = new Uri(server.Address, "/v1"), ApiKeyVariable = ModelSettings.DefaultApiKeyVariable };
        ModelList list = await ModelCatalog.ListAsync(endpoint, ApiKey.FromEnvironment("OPENAI_API_KEY", "sk-test"), TestContext.Current.CancellationToken);

        Assert.Null(list.Error);
        Assert.True(list.ApiKeyFound);
        Assert.Equal("the API key in OPENAI_API_KEY", list.ApiKeySource);
        Assert.Equal(["gpt-6.2-sol", "gpt-6-luna", "gpt-6-luna-2026-03-01x", "o9-2026-01-01"], list.Models.Select(m => m.Name));
        Assert.Equal([true, false, false, false], list.Models.Select(m => m.Recommended));
        Assert.Equal("Bearer sk-test", Assert.Single(server.Requests).Authorization);
    }

    [Fact]
    public async Task A_server_on_this_machine_lists_the_chat_models_it_serves_without_a_key()
    {
        await using var server = await FakeModelServer.StartAsync("");
        server.Listed.Clear();
        server.Listed.AddRange([("qwen3.5-9b-instruct", null), ("text-embedding-nomic-embed-text-v1.5", null)]);

        ModelList list = await ModelCatalog.ListAsync(OpenAICompatible(server.Address), apiKey: null, TestContext.Current.CancellationToken);

        Assert.Null(list.Error);
        Assert.Equal(["qwen3.5-9b-instruct"], list.Models.Select(m => m.Name));
        Assert.Equal("Bearer no-key", Assert.Single(server.Requests).Authorization);
    }

    [Fact]
    public async Task OpenAI_without_a_key_is_not_asked()
    {
        var endpoint = ModelSettings.ResolveEndpoint("openai", null, _ => null);

        ModelList list = await ModelCatalog.ListAsync(endpoint, apiKey: null, TestContext.Current.CancellationToken);

        Assert.False(list.ApiKeyFound);
        Assert.Null(list.ApiKeySource);
        Assert.Equal(ModelSettings.DefaultApiKeyVariable, list.ApiKeyVariable);
        Assert.Empty(list.Models);
        Assert.Equal(ErrorCode.AINotConfigured, list.Error?.Code);
        Assert.Equal("OPENAI_API_KEY is not set in DumpMiner's environment.", list.Error?.Message);
    }

    [Fact]
    public async Task A_refused_key_is_reported_without_the_key()
    {
        await using var server = await FakeModelServer.StartAsync("", status: 401);
        var endpoint = new ModelEndpoint { Provider = ModelProvider.OpenAI, Endpoint = new Uri(server.Address, "/v1"), ApiKeyVariable = "TEST_KEY" };

        ModelList list = await ModelCatalog.ListAsync(endpoint, ApiKey.FromEnvironment("TEST_KEY", "sk-test-0123456789"), TestContext.Current.CancellationToken);

        Assert.True(list.ApiKeyFound);
        Assert.Empty(list.Models);
        Assert.Equal(ErrorCode.AIRequestFailed, list.Error?.Code);
        Assert.Contains("refused the API key in TEST_KEY", list.Error?.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-test-0123456789", list.Error?.Message, StringComparison.Ordinal);
        Assert.Contains("start DumpMiner again", list.Error?.Hint, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_key_is_named_and_replaced_as_its_source_says()
    {
        await using var server = await FakeModelServer.StartAsync("", status: 401);
        var endpoint = new ModelEndpoint { Provider = ModelProvider.OpenAI, Endpoint = new Uri(server.Address, "/v1"), ApiKeyVariable = "TEST_KEY" };
        var saved = new ApiKey { Value = "sk-saved-0123456789", Source = "the key saved in the app", ReplaceHint = "Change the key in the settings." };

        ModelList list = await ModelCatalog.ListAsync(endpoint, saved, TestContext.Current.CancellationToken);

        Assert.Equal("the key saved in the app", list.ApiKeySource);
        Assert.Contains("refused the key saved in the app", list.Error?.Message, StringComparison.Ordinal);
        Assert.Equal("Change the key in the settings.", list.Error?.Hint);
        Assert.Equal("the key saved in the app", saved.ToString());
    }

    [Fact]
    public async Task A_server_that_wants_a_key_the_app_does_not_send_says_so()
    {
        await using var server = await FakeModelServer.StartAsync("", status: 401);

        ModelList list = await ModelCatalog.ListAsync(OpenAICompatible(server.Address), apiKey: null, TestContext.Current.CancellationToken);

        Assert.False(list.ApiKeyFound);
        Assert.Equal(ErrorCode.AIRequestFailed, list.Error?.Code);
        Assert.Contains("wants an API key", list.Error?.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ModelProvider.Ollama, "Ollama does not answer at")]
    [InlineData(ModelProvider.OpenAI, "No server answers at")]
    public async Task A_server_that_is_not_running_is_unavailable(ModelProvider provider, string message)
    {
        // A bound socket that does not listen refuses connections, and no other process can take its port.
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var address = new Uri($"http://127.0.0.1:{((IPEndPoint)socket.LocalEndPoint!).Port}");

        ModelList list = await ModelCatalog.ListAsync(provider == ModelProvider.Ollama ? Ollama(address) : OpenAICompatible(address), apiKey: null, TestContext.Current.CancellationToken);

        Assert.Equal(ErrorCode.AIUnavailable, list.Error?.Code);
        Assert.StartsWith(message, list.Error?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ollama_downloads_the_default_model_step_by_step()
    {
        await using var server = await FakeModelServer.StartAsync("");
        server.Listed.Clear();
        var steps = new List<PullProgress>();

        ErrorDetail? failure = await ModelCatalog.PullAsync(Ollama(server.Address), ModelSettings.DefaultOllamaModel, steps.Add, TestContext.Current.CancellationToken);

        Assert.Null(failure);
        Assert.Equal(["pulling manifest", "pulling abc", "pulling abc", "verifying sha256 digest", "success"], steps.Select(s => s.Status));
        Assert.Equal([null, 400L, 1000L, null, null], steps.Select(s => s.CompletedBytes));
        Assert.Equal([null, 1000L, 1000L, null, null], steps.Select(s => s.TotalBytes));
        Assert.Equal([null, "sha256:abc", "sha256:abc", null, null], steps.Select(s => s.Part));
        Assert.Equal(ModelSettings.DefaultOllamaModel, Assert.Single(server.Requests).Body["model"]?.GetValue<string>());
        Assert.Equal([ModelSettings.DefaultOllamaModel], (await ModelCatalog.ListAsync(Ollama(server.Address), null, TestContext.Current.CancellationToken)).Models.Select(m => m.Name));
    }

    [Fact]
    public async Task A_download_that_Ollama_fails_is_reported()
    {
        await using var server = await FakeModelServer.StartAsync("");
        server.PullError = "pull model manifest: file does not exist";

        ErrorDetail? failure = await ModelCatalog.PullAsync(Ollama(server.Address), ModelSettings.DefaultOllamaModel, _ => { }, TestContext.Current.CancellationToken);

        Assert.Equal(ErrorCode.AIRequestFailed, failure?.Code);
        Assert.Contains("pull model manifest: file does not exist", failure?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_the_default_model_can_be_downloaded()
    {
        await using var server = await FakeModelServer.StartAsync("");

        await Assert.ThrowsAsync<ArgumentException>(() => ModelCatalog.PullAsync(Ollama(server.Address), "llama3.2:3b", _ => { }, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => ModelCatalog.PullAsync(OpenAICompatible(server.Address), ModelSettings.DefaultOllamaModel, _ => { }, TestContext.Current.CancellationToken));
        Assert.Empty(server.Requests);
    }

    [Theory]
    [InlineData("gpt-6.2-sol", true)]
    [InlineData("gpt-6.2-sol-2026-10-01", false)]
    [InlineData("gpt-4o-2024-08-06", true)]
    [InlineData("ft:gpt-6-luna:acme::abc", true)]
    [InlineData("text-embedding-3-small", false)]
    [InlineData("gpt-realtime", false)]
    [InlineData("gpt-4o-mini-tts", false)]
    [InlineData("gpt-4o-transcribe", false)]
    [InlineData("dall-e-3", false)]
    [InlineData("gpt-image-1", false)]
    [InlineData("omni-moderation-latest", false)]
    [InlineData("gpt-4o-search-preview", false)]
    public void Chat_models_are_told_from_the_others_by_their_IDs(string id, bool expected) =>
        Assert.Equal(expected, ModelCatalog.IsChatModel(id, ["gpt-6.2-sol", id]));

    private static ModelEndpoint Ollama(Uri address) => new() { Provider = ModelProvider.Ollama, Endpoint = address };

    private static ModelEndpoint OpenAICompatible(Uri address) => new() { Provider = ModelProvider.OpenAI, Endpoint = new Uri(address, "/v1") };
}
