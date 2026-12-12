// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.AI;
using DumpMiner.Tests.AI;

namespace DumpMiner.Tests.Desktop;

/// <summary>
/// The host's <c>models</c> and <c>pullModel</c>: the page learns which models exist and whether the key is set,
/// without seeing the key, and can download only the default Ollama model.
/// </summary>
public sealed class HostModelTests
{
    private const string Key = "sk-test-0123456789";

    [Fact]
    public async Task OpenAI_without_a_key_says_so_and_asks_nothing()
    {
        await using HostProcess host = HostProcess.Start(HostProtocolTests.NoAIEnvironment);

        JsonElement list = await host.ResultAsync("models", new { provider = "openai" });

        Assert.Equal("OPENAI_API_KEY", list.GetProperty("apiKeyVariable").GetString());
        Assert.False(list.GetProperty("apiKeyFound").GetBoolean());
        Assert.False(list.GetProperty("isLocal").GetBoolean());
        Assert.Equal(0, list.GetProperty("models").GetArrayLength());
        Assert.Equal("ai-not-configured", list.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_server_on_this_machine_is_listed_and_gets_no_key()
    {
        await using FakeModelServer server = await FakeModelServer.StartAsync("");
        await using HostProcess host = HostProcess.Start(new Dictionary<string, string?>(HostProtocolTests.NoAIEnvironment) { ["OPENAI_API_KEY"] = Key });

        JsonElement list = await host.ResultAsync("models", new { provider = "openai", endpoint = new Uri(server.Address, "/v1").ToString() });

        Assert.Equal(JsonValueKind.Null, list.GetProperty("error").ValueKind);
        Assert.True(list.GetProperty("isLocal").GetBoolean());
        Assert.Equal(JsonValueKind.Null, list.GetProperty("apiKeyVariable").ValueKind);
        Assert.Equal(["fake-model"], list.GetProperty("models").EnumerateArray().Select(m => m.GetProperty("name").GetString()));
        Assert.Equal("Bearer no-key", Assert.Single(server.Requests).Authorization);
        Assert.DoesNotContain(Key, list.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_this_machine_and_OpenAI_are_asked()
    {
        await using HostProcess host = HostProcess.Start(new Dictionary<string, string?>(HostProtocolTests.NoAIEnvironment) { ["OPENAI_API_KEY"] = Key });

        JsonElement error = await host.ErrorAsync("models", new { provider = "openai", endpoint = "https://models.example.com/v1" });

        Assert.Equal("invalid-arguments", error.GetProperty("data").GetProperty("code").GetString());
        Assert.Contains("not to models.example.com", error.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ollama_lists_its_models_and_downloads_the_default_one_with_progress()
    {
        await using FakeModelServer server = await FakeModelServer.StartAsync("");
        server.Listed.Clear();
        await using HostProcess host = HostProcess.Start(new Dictionary<string, string?>(HostProtocolTests.NoAIEnvironment) { ["OLLAMA_HOST"] = server.Address.ToString() });

        JsonElement before = await host.ResultAsync("models", new { provider = "ollama" });
        long pull = await host.SendAsync("pullModel", new { model = ModelSettings.DefaultOllamaModel });
        JsonElement answer = await host.AnswerAsync(pull);
        JsonElement after = await host.ResultAsync("models", new { provider = "ollama" });

        Assert.Equal(0, before.GetProperty("models").GetArrayLength());
        Assert.True(answer.TryGetProperty("result", out _), answer.GetRawText());
        JsonElement[] steps = [.. host.Notifications.Where(n => n.GetProperty("method").GetString() == "pullModel/progress").Select(n => n.GetProperty("params"))];
        Assert.All(steps, s => Assert.Equal(pull, s.GetProperty("requestId").GetInt64()));
        Assert.Equal(["pulling manifest", "pulling abc", "pulling abc", "verifying sha256 digest", "success"], steps.Select(s => s.GetProperty("step").GetProperty("status").GetString()));
        Assert.Equal(400, steps[1].GetProperty("step").GetProperty("completedBytes").GetInt64());
        JsonElement model = Assert.Single(after.GetProperty("models").EnumerateArray());
        Assert.Equal(ModelSettings.DefaultOllamaModel, model.GetProperty("name").GetString());
        Assert.True(model.GetProperty("recommended").GetBoolean());
    }

    [Fact]
    public async Task Only_the_default_model_is_downloaded()
    {
        await using FakeModelServer server = await FakeModelServer.StartAsync("");
        await using HostProcess host = HostProcess.Start(new Dictionary<string, string?>(HostProtocolTests.NoAIEnvironment) { ["OLLAMA_HOST"] = server.Address.ToString() });

        JsonElement error = await host.ErrorAsync("pullModel", new { model = "llama3.2:3b" });

        Assert.Equal("invalid-arguments", error.GetProperty("data").GetProperty("code").GetString());
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task A_failed_download_is_an_error_with_Ollamas_reason()
    {
        await using FakeModelServer server = await FakeModelServer.StartAsync("");
        server.PullError = "pull model manifest: file does not exist";
        await using HostProcess host = HostProcess.Start(new Dictionary<string, string?>(HostProtocolTests.NoAIEnvironment) { ["OLLAMA_HOST"] = server.Address.ToString() });

        JsonElement error = await host.ErrorAsync("pullModel", new { model = ModelSettings.DefaultOllamaModel });

        Assert.Equal("ai-request-failed", error.GetProperty("data").GetProperty("code").GetString());
        Assert.Contains("file does not exist", error.GetProperty("message").GetString(), StringComparison.Ordinal);
    }
}
