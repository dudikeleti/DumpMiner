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

    private const string Token = "0123456789abcdef0123456789abcdef";

    // A shell's host, which reaches api.openai.com through a proxy that refuses every connection, so nothing leaves
    // the machine.
    private static HostProcess StartShellHost(string? environmentKey = null) => HostProcess.Start(new Dictionary<string, string?>(HostProtocolTests.NoAIEnvironment)
    {
        ["OPENAI_API_KEY"] = environmentKey,
        ["DUMPMINER_SHELL_TOKEN"] = Token,
        // .NET reads the lowercase names first on Linux and macOS; Windows has no case.
        ["https_proxy"] = "http://127.0.0.1:9",
        ["HTTPS_PROXY"] = "http://127.0.0.1:9",
        ["all_proxy"] = null,
        ["ALL_PROXY"] = null,
        ["no_proxy"] = null,
        ["NO_PROXY"] = null,
    });

    private static string SavedKeyLine(string token, string? key, string? error = null, long? id = null) =>
        JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method = "$/shell/apiKey", @params = new { token, key, error } }, Json.Options);

    [Fact]
    public async Task The_key_the_shell_gives_is_used_instead_of_the_environments_until_it_is_removed()
    {
        await using HostProcess host = StartShellHost(environmentKey: Key);

        JsonElement fromEnvironment = await host.ResultAsync("models", new { provider = "openai" });
        await host.WriteLineAsync(SavedKeyLine(Token, "  sk-saved-0123456789 "));
        JsonElement saved = await host.ResultAsync("models", new { provider = "openai" });
        await host.WriteLineAsync(SavedKeyLine(Token, key: null));
        JsonElement removed = await host.ResultAsync("models", new { provider = "openai" });

        Assert.Equal("the API key in OPENAI_API_KEY", fromEnvironment.GetProperty("apiKeySource").GetString());
        Assert.True(saved.GetProperty("apiKeyFound").GetBoolean());
        Assert.Equal("the key saved in DumpMiner", saved.GetProperty("apiKeySource").GetString());
        Assert.Equal("ai-unavailable", saved.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("the API key in OPENAI_API_KEY", removed.GetProperty("apiKeySource").GetString());
        Assert.DoesNotContain("sk-saved", string.Join('\n', host.Errors), StringComparison.Ordinal);
        Assert.Empty(host.Unmatched);
    }

    [Fact]
    public async Task Explain_sends_with_the_key_the_shell_gives()
    {
        await using HostProcess host = StartShellHost();
        var parameters = new { handle = "x-1", provider = "openai", model = "m", send = true };

        JsonElement missing = await host.ErrorAsync("explain", parameters);
        await host.WriteLineAsync(SavedKeyLine(Token, "sk-saved-0123456789"));
        JsonElement withKey = await host.ErrorAsync("explain", parameters);

        Assert.Equal("ai-not-configured", missing.GetProperty("data").GetProperty("code").GetString());
        Assert.Equal("DumpMiner has no OpenAI API key yet.", missing.GetProperty("message").GetString());
        Assert.Equal("Set the OpenAI key in the AI settings.", missing.GetProperty("data").GetProperty("hint").GetString());
        // The key is found, so the next failure is the missing analysis.
        Assert.Contains("analyze the dump first", withKey.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_message_without_the_shells_token_changes_nothing_and_gets_no_answer()
    {
        await using HostProcess host = StartShellHost();

        await host.WriteLineAsync(SavedKeyLine("not-the-token", "sk-page-0123456789", id: 41));
        await host.WriteLineAsync(SavedKeyLine(Token[..^1], "sk-page-0123456789"));
        await host.WriteLineAsync("""{"jsonrpc":"2.0","method":"$/shell/apiKey","params":{"key":"sk-page-0123456789"}}""");
        JsonElement list = await host.ResultAsync("models", new { provider = "openai" });

        Assert.False(list.GetProperty("apiKeyFound").GetBoolean());
        Assert.Equal("DumpMiner has no OpenAI API key yet.", list.GetProperty("error").GetProperty("message").GetString());
        Assert.Empty(host.Unmatched);
    }

    [Fact]
    public async Task A_host_no_shell_started_takes_no_key_from_its_input()
    {
        await using HostProcess host = HostProcess.Start(HostProtocolTests.NoAIEnvironment);

        await host.WriteLineAsync(SavedKeyLine("", "sk-page-0123456789"));
        JsonElement list = await host.ResultAsync("models", new { provider = "openai" });

        Assert.False(list.GetProperty("apiKeyFound").GetBoolean());
        Assert.Equal("OPENAI_API_KEY is not set in DumpMiner's environment.", list.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public async Task A_saved_key_the_shell_could_not_read_is_reported_as_it_says()
    {
        await using HostProcess host = StartShellHost();

        await host.WriteLineAsync(SavedKeyLine(Token, key: null, error: "DumpMiner could not read the key saved in the test store: locked."));
        JsonElement list = await host.ResultAsync("models", new { provider = "openai" });

        Assert.Equal("DumpMiner could not read the key saved in the test store: locked.", list.GetProperty("error").GetProperty("message").GetString());
        Assert.Contains("OPENAI_API_KEY", list.GetProperty("error").GetProperty("hint").GetString(), StringComparison.Ordinal);
    }
}
