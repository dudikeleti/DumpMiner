// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.ClientModel;
using System.Text.Json;
using DumpMiner.Analysis;
using Microsoft.Extensions.AI;
using OllamaSharp;
using OpenAI;
using OllamaOption = OllamaSharp.Models.OllamaOption;

namespace DumpMiner.AI;

/// <summary>A chat client and the model it talks to.</summary>
public sealed class ModelConnection : IDisposable
{
    /// <summary>Longest answer asked of a local model; <see cref="Prompt.MaxStatements"/> statements fit with room to spare.</summary>
    internal const int AnswerTokens = 4096;

    private readonly HttpClient? _http;
    private readonly string? _apiKey;

    /// <summary>Wraps a client, which the connection disposes.</summary>
    /// <param name="model">The model, as the explanation records it.</param>
    /// <param name="client">
    /// The client. Any <see cref="IChatClient"/> works, so a host can plug in a provider DumpMiner has no adapter for.
    /// </param>
    /// <param name="answerTimeout">The longest wait for one answer; ten minutes when null.</param>
    public ModelConnection(ModelInfo model, IChatClient client, TimeSpan? answerTimeout = null)
    {
        Model = model;
        Client = client;
        AnswerTimeout = answerTimeout ?? TimeSpan.FromMinutes(10);
    }

    private ModelConnection(ModelInfo model, IChatClient client, TimeSpan answerTimeout, HttpClient? http, string? apiKey)
        : this(model, client, answerTimeout)
    {
        _http = http;
        _apiKey = apiKey;
    }

    /// <summary>The model.</summary>
    public ModelInfo Model { get; }

    /// <summary>The longest wait for one answer.</summary>
    public TimeSpan AnswerTimeout { get; }

    internal IChatClient Client { get; }

    /// <summary>Connects to the model that <paramref name="settings"/> describe. Nothing is sent until a request is made.</summary>
    /// <exception cref="ModelConfigurationException">The endpoint is plain HTTP and not on this machine.</exception>
    public static ModelConnection Create(ModelSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ModelSettings.RequireEncryption(settings.Endpoint);
        var info = new ModelInfo
        {
            Provider = settings.Provider,
            Name = settings.Model,
            Endpoint = ModelSettings.Display(settings.Endpoint),
            IsLocal = ModelSettings.IsLoopback(settings.Endpoint),
        };
        if (settings.Provider == ModelProvider.Ollama)
        {
            // OllamaSharp's own HttpClient gives up after 100 seconds, before a local model on a CPU is done.
            var http = new HttpClient { BaseAddress = settings.Endpoint, Timeout = settings.AnswerTimeout };
            return new ModelConnection(info, new OllamaApiClient(http, settings.Model), settings.AnswerTimeout, http, null);
        }

        // The client needs a key even for a server that ignores it; a dry run sends nothing.
        IChatClient client = new OpenAIClient(
                new ApiKeyCredential(settings.ApiKey ?? "no-key"),
                new OpenAIClientOptions { Endpoint = settings.Endpoint, NetworkTimeout = settings.AnswerTimeout })
            .GetChatClient(settings.Model)
            .AsIChatClient();
        return new ModelConnection(info, client, settings.AnswerTimeout, null, settings.ApiKey);
    }

    /// <summary>Removes the API key from text that is shown or written, such as an error message an endpoint echoed.</summary>
    internal string Redact(string text) => _apiKey is { Length: > 0 } key ? text.Replace(key, "***", StringComparison.Ordinal) : text;

    /// <summary>The request options for an explanation prompt of <paramref name="promptCharacters"/> characters.</summary>
    internal ChatOptions CreateOptions(int promptCharacters) => CreateOptions(
        Prompt.AnswerSchema, "dumpminer_explanation", "Statements explaining a DumpMiner analysis report.", ContextTokens(promptCharacters));

    /// <summary>The request options for an answer in the format of <paramref name="schema"/>.</summary>
    /// <param name="schema">JSON Schema of the answer.</param>
    /// <param name="schemaName">The schema's name, as providers ask for one.</param>
    /// <param name="schemaDescription">What the answer is.</param>
    /// <param name="contextTokens">
    /// The context window to ask Ollama for. A conversation keeps the same window throughout, because Ollama reloads
    /// the model, and reads the whole conversation again, when it changes.
    /// </param>
    internal ChatOptions CreateOptions(JsonElement schema, string schemaName, string schemaDescription, int contextTokens)
    {
        var options = new ChatOptions
        {
            ModelId = Model.Name,
            ResponseFormat = ChatResponseFormat.ForJsonSchema(schema, schemaName, schemaDescription),
        };
        if (Model.Provider != ModelProvider.Ollama)
        {
            // Hosted reasoning models reject a temperature and count reasoning against the output limit, so
            // their defaults are kept.
            return options;
        }

        options.Temperature = 0;
        options.Seed = 0;
        options.MaxOutputTokens = AnswerTokens;
        options.Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None };

        // Ollama's default context is 4096 tokens on most machines, and it cuts a longer prompt without telling the
        // client, so the window is always set.
        return options.AddOllamaOption(OllamaOption.NumCtx, contextTokens);
    }

    /// <summary>
    /// The context window for a prompt of <paramref name="promptCharacters"/> characters and the longest answer, in
    /// steps of 4096 tokens. English and JSON run at three to four characters a token; two leaves a margin that no
    /// prompt of ours exceeds.
    /// </summary>
    internal static int ContextTokens(int promptCharacters) => Math.Max(8192, ((promptCharacters / 2) + AnswerTokens + 4095) / 4096 * 4096);

    /// <inheritdoc/>
    public void Dispose()
    {
        Client.Dispose();
        _http?.Dispose();
    }
}
