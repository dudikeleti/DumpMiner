// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using OllamaSharp;
using OllamaSharp.Models;
using OllamaSharp.Models.Exceptions;
using OpenAI;
using OpenAI.Models;

namespace DumpMiner.AI;

/// <summary>
/// The models a provider has, so that a person picks one from a list rather than types a name: the models Ollama has
/// downloaded, or those an OpenAI-compatible API lists for its key.
/// </summary>
public static partial class ModelCatalog
{
    /// <summary>
    /// The OpenAI models <c>dumpminer explain</c> was tested with, best first: each answered with every statement
    /// accepted. They are recommended only while OpenAI still lists them.
    /// </summary>
    public static IReadOnlyList<string> TestedOpenAIModels { get; } = ["gpt-6.2-sol"];

    /// <summary>The Ollama models the app may download: only the default, so a page cannot fill the disk with others.</summary>
    public static IReadOnlyList<string> DownloadableOllamaModels { get; } = [ModelSettings.DefaultOllamaModel];

    private static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(15);

    // Model families of OpenAI's list that do not answer a chat, by a word in their IDs.
    private static readonly string[] NotChatWords =
        ["embedding", "tts", "whisper", "transcribe", "audio", "realtime", "image", "dall-e", "moderation", "search", "sora", "computer-use", "davinci", "babbage"];

    /// <summary>Lists the models <paramref name="endpoint"/> has. Failures are reported in the list, not thrown.</summary>
    /// <param name="endpoint">Where the provider is.</param>
    /// <param name="apiKey">The API key for the provider; null when none was found or none is needed.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static async Task<ModelList> ListAsync(ModelEndpoint endpoint, ApiKey? apiKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ModelSettings.RequireEncryption(endpoint.Endpoint);
        var list = new ModelList
        {
            Provider = endpoint.Provider,
            Endpoint = endpoint.Display,
            IsLocal = endpoint.IsLocal,
            ApiKeyVariable = endpoint.ApiKeyVariable,
            ApiKeyFound = apiKey is not null,
            ApiKeySource = apiKey?.Source,
        };
        if (endpoint.ApiKeyVariable is not null && apiKey is null && !endpoint.IsLocal)
        {
            return list with
            {
                Error = Error(ErrorCode.AINotConfigured, $"{endpoint.ApiKeyVariable} is not set in DumpMiner's environment.", $"Set it to your API key, then start DumpMiner again."),
            };
        }

        try
        {
            IReadOnlyList<ListedModel> models = endpoint.Provider == ModelProvider.Ollama
                ? await ListOllamaAsync(endpoint.Endpoint, cancellationToken).ConfigureAwait(false)
                : await ListOpenAIAsync(endpoint, apiKey?.Value, cancellationToken).ConfigureAwait(false);
            return list with { Models = models };
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && Failure(ex, endpoint, apiKey) is { } error)
        {
            return list with { Error = error };
        }
    }

    /// <summary>
    /// Downloads <paramref name="model"/> into the Ollama at <paramref name="endpoint"/>, reporting each step. Ollama
    /// keeps what it downloaded, so a download that stops resumes when it is asked again.
    /// </summary>
    /// <param name="endpoint">Where Ollama is.</param>
    /// <param name="model">One of <see cref="DownloadableOllamaModels"/>.</param>
    /// <param name="progress">Gets each step.</param>
    /// <param name="cancellationToken">Stops the download.</param>
    /// <returns>Null when the model was downloaded; else why not.</returns>
    /// <exception cref="ArgumentException"><paramref name="model"/> is not downloadable, or the endpoint is not Ollama's.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static async Task<ErrorDetail?> PullAsync(ModelEndpoint endpoint, string model, Action<PullProgress> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(progress);
        if (endpoint.Provider != ModelProvider.Ollama || !DownloadableOllamaModels.Contains(model, StringComparer.Ordinal))
        {
            throw new ArgumentException($"Only {string.Join(", ", DownloadableOllamaModels)} can be downloaded, from Ollama.", nameof(model));
        }

        ModelSettings.RequireEncryption(endpoint.Endpoint);

        // A download of several gigabytes takes as long as it takes; only a stalled connection ends it.
        using var http = new HttpClient { BaseAddress = endpoint.Endpoint, Timeout = Timeout.InfiniteTimeSpan };
        using var ollama = new OllamaApiClient(http);
        try
        {
            await foreach (PullModelResponse? step in ollama.PullModelAsync(new PullModelRequest { Model = model }, cancellationToken).ConfigureAwait(false))
            {
                if (step is null)
                {
                    continue;
                }

                progress(new PullProgress
                {
                    Status = step.Status ?? "",
                    Part = step.Total > 0 ? step.Digest : null,
                    CompletedBytes = step.Total > 0 ? step.Completed : null,
                    TotalBytes = step.Total > 0 ? step.Total : null,
                });
            }

            return null;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && Failure(ex, endpoint, apiKey: null) is { } error)
        {
            return error;
        }
    }

    private static async Task<IReadOnlyList<ListedModel>> ListOllamaAsync(Uri endpoint, CancellationToken cancellationToken)
    {
        using var http = new HttpClient { BaseAddress = endpoint, Timeout = ListTimeout };
        using var ollama = new OllamaApiClient(http);
        var models = new List<ListedModel>();
        foreach (Model model in await ollama.ListLocalModelsAsync(cancellationToken).ConfigureAwait(false))
        {
            // An embedding model cannot answer; Ollama before 0.6 names no capabilities, so its models are kept.
            ShowModelResponse shown = await ollama.ShowModelAsync(new ShowModelRequest { Model = model.Name }, cancellationToken).ConfigureAwait(false);
            if (shown.Capabilities is { Length: > 0 } capabilities && !capabilities.Contains("completion", StringComparer.Ordinal))
            {
                continue;
            }

            models.Add(new ListedModel { Name = model.Name, SizeBytes = model.Size, Recommended = model.Name == ModelSettings.DefaultOllamaModel });
        }

        return Ordered(models);
    }

    private static async Task<IReadOnlyList<ListedModel>> ListOpenAIAsync(ModelEndpoint endpoint, string? apiKey, CancellationToken cancellationToken)
    {
        var options = new OpenAIClientOptions { Endpoint = endpoint.Endpoint, NetworkTimeout = ListTimeout, RetryPolicy = new ClientRetryPolicy(maxRetries: 0) };
        var client = new OpenAIModelClient(new ApiKeyCredential(apiKey ?? "no-key"), options);
        ClientResult<OpenAIModelCollection> result = await client.GetModelsAsync(cancellationToken).ConfigureAwait(false);
        string[] ids = [.. result.Value.Select(m => m.Id).Distinct(StringComparer.Ordinal)];

        // OpenAI lists every model of every kind the key may use, and a local server can serve embedding models too.
        return Ordered([.. ids.Where(id => IsChatModel(id, ids)).Select(id => new ListedModel { Name = id, Recommended = TestedOpenAIModels.Contains(id, StringComparer.Ordinal) })]);
    }

    /// <summary>
    /// Whether a model ID names a model that answers a chat: not an embedding, speech, image or moderation model, and
    /// not a dated snapshot of a model that is listed under its own name too. The APIs say no more than the ID.
    /// </summary>
    internal static bool IsChatModel(string id, IReadOnlyCollection<string> listed)
    {
        if (NotChatWords.Any(word => id.Contains(word, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        Match dated = DatedSnapshot().Match(id);
        return !dated.Success || !listed.Contains(id[..dated.Index]);
    }

    private static IReadOnlyList<ListedModel> Ordered(List<ListedModel> models) =>
        [.. models.OrderByDescending(m => m.Recommended).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)];

    private static ErrorDetail? Failure(Exception ex, ModelEndpoint endpoint, ApiKey? apiKey)
    {
        string where = endpoint.Provider == ModelProvider.Ollama ? $"Ollama at {endpoint.Display}" : endpoint.IsLocal ? $"The server at {endpoint.Display}" : endpoint.Endpoint.Host;
        string Redacted(string text) => apiKey is { Value.Length: > 0 } ? text.Replace(apiKey.Value, "***", StringComparison.Ordinal) : text;
        return ex switch
        {
            HttpRequestException { StatusCode: null } or ClientResultException { Status: 0 } or TaskCanceledException => endpoint.Provider == ModelProvider.Ollama
                ? Error(ErrorCode.AIUnavailable, $"Ollama does not answer at {endpoint.Display}.", "Install Ollama from ollama.com and start it, then check again.")
                : endpoint.IsLocal
                    ? Error(ErrorCode.AIUnavailable, $"No server answers at {endpoint.Display}.", "Start the server, or check its address, then check again.")
                    : Error(ErrorCode.AIUnavailable, $"{endpoint.Endpoint.Host} could not be reached.", "Check the internet connection, then check again."),
            ClientResultException { Status: 401 or 403 } refused => apiKey is null
                ? Error(ErrorCode.AIRequestFailed, $"{where} wants an API key: {refused.Message}", "Use a server that needs no key, or dumpminer explain with --api-key-env.")
                : Error(ErrorCode.AIRequestFailed, $"{where} refused {apiKey.Source}: {Redacted(refused.Message)}", apiKey.ReplaceHint),
            HttpRequestException or ClientResultException or OllamaException or IOException or System.Text.Json.JsonException =>
                Error(ErrorCode.AIRequestFailed, $"{where} failed the request: {Redacted(ex.Message)}", endpoint.Provider == ModelProvider.Ollama ? null : "Check that the address is of an OpenAI-compatible API."),
            _ => null,
        };
    }

    private static ErrorDetail Error(ErrorCode code, string message, string? hint) => new() { Code = code, Message = message, Hint = hint };

    [GeneratedRegex(@"-\d{4}-\d{2}-\d{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex DatedSnapshot();
}

/// <summary>The models a provider has, from <see cref="ModelCatalog.ListAsync"/>.</summary>
public sealed record ModelList
{
    /// <summary>The API.</summary>
    public required ModelProvider Provider { get; init; }

    /// <summary>The API's base address, without credentials.</summary>
    public required string Endpoint { get; init; }

    /// <summary>Whether the provider is on this machine, so nothing sent to it leaves the machine.</summary>
    public required bool IsLocal { get; init; }

    /// <summary>The environment variable the API key is read from; null when the provider gets no key.</summary>
    public string? ApiKeyVariable { get; init; }

    /// <summary>Whether a key was found for the provider. The key itself is never returned.</summary>
    public bool ApiKeyFound { get; init; }

    /// <summary>Where the key was found, as messages name it, such as "the API key in OPENAI_API_KEY"; null without one.</summary>
    public string? ApiKeySource { get; init; }

    /// <summary>The models to choose from, recommended ones first; empty when the provider could not be asked.</summary>
    public IReadOnlyList<ListedModel> Models { get; init; } = [];

    /// <summary>Why the provider could not be asked; null when it answered.</summary>
    public ErrorDetail? Error { get; init; }
}

/// <summary>A model a provider has.</summary>
public sealed record ListedModel
{
    /// <summary>The name to ask for it by.</summary>
    public required string Name { get; init; }

    /// <summary>Its size on disk, for a model on this machine; null when the provider does not say.</summary>
    public long? SizeBytes { get; init; }

    /// <summary>Whether DumpMiner was tested with it, or uses it by default.</summary>
    public bool Recommended { get; init; }
}

/// <summary>A step of <see cref="ModelCatalog.PullAsync"/>.</summary>
public sealed record PullProgress
{
    /// <summary>What Ollama is doing, such as "pulling manifest" or "verifying sha256 digest".</summary>
    public required string Status { get; init; }

    /// <summary>
    /// The part being downloaded, such as <c>sha256:…</c>; null when the step is not a download. A model downloads in
    /// several parts, one after another, so the whole download is the sum of its parts.
    /// </summary>
    public string? Part { get; init; }

    /// <summary>Bytes of the current part downloaded so far; null when the step is not a download.</summary>
    public long? CompletedBytes { get; init; }

    /// <summary>Bytes of the current part; null when the step is not a download.</summary>
    public long? TotalBytes { get; init; }
}
