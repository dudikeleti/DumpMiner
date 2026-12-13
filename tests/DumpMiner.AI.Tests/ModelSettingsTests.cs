// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.AI;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.AI;

public sealed class ModelSettingsTests
{
    [Fact]
    public void Default_is_the_local_Ollama_model()
    {
        ModelSettings settings = Resolve();

        Assert.Equal(ModelProvider.Ollama, settings.Provider);
        Assert.Equal(ModelSettings.DefaultOllamaModel, settings.Model);
        Assert.Equal(new Uri("http://127.0.0.1:11434"), settings.Endpoint);
        Assert.Null(settings.ApiKey);
    }

    [Theory]
    [InlineData("0.0.0.0:11500", "http://127.0.0.1:11500/")]
    [InlineData("0.0.0.0", "http://127.0.0.1:11434/")]
    [InlineData("[::]:11434", "http://127.0.0.1:11434/")]
    [InlineData("localhost:11434", "http://localhost:11434/")]
    [InlineData("http://0.0.0.0:11434", "http://127.0.0.1:11434/")]
    [InlineData("https://ollama.example.com", "https://ollama.example.com/")]
    public void Ollama_host_variable_is_followed(string host, string expected) =>
        Assert.Equal(new Uri(expected), Resolve(environment: new() { ["OLLAMA_HOST"] = host }).Endpoint);

    [Fact]
    public void Environment_supplies_what_the_command_line_does_not()
    {
        ModelSettings settings = Resolve(model: "cli-model", environment: new()
        {
            [ModelSettings.ProviderVariable] = "OpenAI",
            [ModelSettings.ModelVariable] = "env-model",
            [ModelSettings.EndpointVariable] = "https://openrouter.ai/api/v1",
            ["OPENROUTER_API_KEY"] = "sk-test",
        }, apiKeyVariable: "OPENROUTER_API_KEY");

        Assert.Equal(ModelProvider.OpenAI, settings.Provider);
        Assert.Equal("cli-model", settings.Model);
        Assert.Equal(new Uri("https://openrouter.ai/api/v1"), settings.Endpoint);
        Assert.Equal("sk-test", settings.ApiKey);
    }

    [Fact]
    public void OpenAI_needs_a_model() =>
        Assert.Equal(ErrorCode.AINotConfigured, Refused(provider: "openai", environment: new() { [ModelSettings.DefaultApiKeyVariable] = "sk-test" }).Code);

    [Fact]
    public void OpenAI_needs_a_key_unless_the_server_is_on_this_machine()
    {
        ModelConfigurationException refused = Refused(provider: "openai", model: "m");
        ModelSettings local = Resolve(provider: "openai", model: "m", endpoint: "http://localhost:1234/v1");

        Assert.Equal(ErrorCode.AINotConfigured, refused.Code);
        Assert.Contains(ModelSettings.DefaultApiKeyVariable, refused.Message, StringComparison.Ordinal);
        Assert.Null(local.ApiKey);
    }

    [Fact]
    public void OpenAI_key_is_not_sent_to_another_service()
    {
        var environment = new Dictionary<string, string> { [ModelSettings.DefaultApiKeyVariable] = "sk-openai" };

        ModelConfigurationException refused = Refused(provider: "openai", model: "m", endpoint: "https://gateway.example.com/v1", environment: environment);

        Assert.Equal("sk-openai", Resolve(provider: "openai", model: "m", environment: environment).ApiKey);
        Assert.Equal(ErrorCode.AINotConfigured, refused.Code);
        Assert.Contains("--api-key-env", refused.Hint, StringComparison.Ordinal);
    }

    [Fact]
    public void Server_on_this_machine_gets_a_key_only_when_one_is_named()
    {
        var environment = new Dictionary<string, string> { [ModelSettings.DefaultApiKeyVariable] = "sk-openai", ["LOCAL_KEY"] = "local" };

        Assert.Null(Resolve(provider: "openai", model: "m", endpoint: "http://127.0.0.1:1234/v1", environment: environment).ApiKey);
        Assert.Equal("local", Resolve(provider: "openai", model: "m", endpoint: "http://127.0.0.1:1234/v1", apiKeyVariable: "LOCAL_KEY", environment: environment).ApiKey);
    }

    [Fact]
    public void Answer_timeout_comes_from_the_command_line_else_the_environment_else_ten_minutes()
    {
        Dictionary<string, string> environment = new() { [ModelSettings.TimeoutVariable] = "45" };

        Assert.Equal(TimeSpan.FromMinutes(10), Resolve().AnswerTimeout);
        Assert.Equal(TimeSpan.FromMinutes(45), Resolve(environment: environment).AnswerTimeout);
        Assert.Equal(TimeSpan.FromMinutes(30), ModelSettings.Resolve(null, null, null, null, environment.GetValueOrDefault, timeoutMinutes: 30).AnswerTimeout);
        using ModelConnection connection = ModelConnection.Create(Resolve() with { AnswerTimeout = TimeSpan.FromMinutes(20) });
        Assert.Equal(TimeSpan.FromMinutes(20), connection.AnswerTimeout);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("241")]
    [InlineData("-5")]
    [InlineData("ten")]
    [InlineData("1.5")]
    public void Answer_timeout_outside_its_range_is_refused(string minutes)
    {
        ModelConfigurationException refused = Refused(environment: new() { [ModelSettings.TimeoutVariable] = minutes });

        Assert.Equal(ErrorCode.InvalidArguments, refused.Code);
        Assert.Contains(ModelSettings.TimeoutVariable, refused.Message, StringComparison.Ordinal);
        Assert.Equal(ErrorCode.InvalidArguments, Assert.Throws<ModelConfigurationException>(() => ModelSettings.Resolve(null, null, null, null, _ => null, timeoutMinutes: 0)).Code);
    }

    [Fact]
    public void Dry_run_needs_no_key()
    {
        ModelSettings settings = ModelSettings.Resolve("openai", "m", null, null, _ => null, dryRun: true);

        Assert.Null(settings.ApiKey);
        Assert.Equal(new Uri("https://api.openai.com/v1"), settings.Endpoint);
    }

    [Fact]
    public void Key_is_not_printed()
    {
        var settings = new ModelSettings { Provider = ModelProvider.OpenAI, Model = "m", Endpoint = new("https://api.openai.com/v1"), ApiKey = "sk-secret" };

        Assert.DoesNotContain("sk-secret", settings.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Invalid_endpoint_is_not_echoed() =>
        Assert.DoesNotContain("secret", Refused(endpoint: "https://user:secret@[bad").Message, StringComparison.Ordinal);

    [Fact]
    public void Connection_refuses_unencrypted_remote_settings_built_by_hand()
    {
        var settings = new ModelSettings { Provider = ModelProvider.Ollama, Model = "m", Endpoint = new("http://ollama.example.com:11434") };

        Assert.Equal(ErrorCode.InvalidArguments, Assert.Throws<ModelConfigurationException>(() => ModelConnection.Create(settings)).Code);
    }

    [Fact]
    public void Connection_removes_the_key_from_messages()
    {
        using var connection = ModelConnection.Create(new ModelSettings { Provider = ModelProvider.OpenAI, Model = "m", Endpoint = new("https://api.openai.com/v1"), ApiKey = "sk-secret-0123" });

        Assert.Equal("Incorrect API key provided: ***.", connection.Redact("Incorrect API key provided: sk-secret-0123."));
    }

    [Theory]
    [InlineData("http://ollama.example.com:11434")]
    [InlineData("http://192.168.1.20:11434")]
    [InlineData("ftp://127.0.0.1")]
    [InlineData("not a url")]
    public void Unencrypted_remote_or_invalid_endpoint_is_refused(string endpoint) =>
        Assert.Equal(ErrorCode.InvalidArguments, Refused(endpoint: endpoint).Code);

    [Theory]
    [InlineData("http://127.0.0.1:11434", true)]
    [InlineData("http://[::1]:11434", true)]
    [InlineData("http://localhost:11434", true)]
    [InlineData("https://api.openai.com/v1", false)]
    public void Loopback_is_recognised(string endpoint, bool expected) =>
        Assert.Equal(expected, ModelSettings.IsLoopback(new Uri(endpoint)));

    [Fact]
    public void Endpoint_is_shown_without_credentials_or_query() =>
        Assert.Equal("https://host.example.com/v1", ModelSettings.Display(new Uri("https://user:secret@host.example.com/v1?api-key=secret")));

    [Fact]
    public void Unknown_provider_is_refused() =>
        Assert.Equal(ErrorCode.InvalidArguments, Refused(provider: "gemini").Code);

    [Theory]
    [InlineData("openai", null, "https://api.openai.com/v1", "OPENAI_API_KEY")]
    [InlineData("openai", "http://127.0.0.1:1234/v1", "http://127.0.0.1:1234/v1", null)]
    [InlineData("openai", "https://openrouter.ai/api/v1", "https://openrouter.ai/api/v1", null)]
    [InlineData(null, null, "http://127.0.0.1:11434/", null)]
    public void An_endpoint_resolves_without_a_model_and_names_the_key_only_OpenAI_gets(string? provider, string? endpoint, string expected, string? keyVariable)
    {
        var read = new List<string>();
        ModelEndpoint resolved = ModelSettings.ResolveEndpoint(provider, endpoint, name =>
        {
            read.Add(name);
            return null;
        });

        Assert.Equal(new Uri(expected), resolved.Endpoint);
        Assert.Equal(keyVariable, resolved.ApiKeyVariable);
        Assert.DoesNotContain("OPENAI_API_KEY", read);
    }

    [Theory]
    [InlineData("sk-test", "sk-test")]
    [InlineData("  sk-test ", "sk-test")]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void The_key_is_read_from_its_variable(string? value, string? expected)
    {
        ModelEndpoint endpoint = ModelSettings.ResolveEndpoint("openai", null, _ => null);

        ApiKey? key = ModelSettings.ReadApiKey(endpoint, name => name == "OPENAI_API_KEY" ? value : null);

        Assert.Equal(expected, key?.Value);
        Assert.Equal(expected is null ? null : "the API key in OPENAI_API_KEY", key?.Source);
    }

    private static ModelSettings Resolve(string? provider = null, string? model = null, string? endpoint = null, string? apiKeyVariable = null, Dictionary<string, string>? environment = null) =>
        ModelSettings.Resolve(provider, model, endpoint, apiKeyVariable, name => environment?.GetValueOrDefault(name));

    private static ModelConfigurationException Refused(string? provider = null, string? model = null, string? endpoint = null, Dictionary<string, string>? environment = null) =>
        Assert.Throws<ModelConfigurationException>(() => Resolve(provider, model, endpoint, null, environment));
}
