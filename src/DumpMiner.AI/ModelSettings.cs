// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Net;
using System.Text;
using DumpMiner.Analysis;

namespace DumpMiner.AI;

/// <summary>Which model to use and how to reach it.</summary>
public sealed record ModelSettings
{
    /// <summary>Environment variable that selects the provider when none is given.</summary>
    public const string ProviderVariable = "DUMPMINER_AI_PROVIDER";

    /// <summary>Environment variable that selects the model when none is given.</summary>
    public const string ModelVariable = "DUMPMINER_AI_MODEL";

    /// <summary>Environment variable that selects the endpoint when none is given.</summary>
    public const string EndpointVariable = "DUMPMINER_AI_ENDPOINT";

    /// <summary>Environment variable that sets <see cref="AnswerTimeout"/>, in minutes, when none is given.</summary>
    public const string TimeoutVariable = "DUMPMINER_AI_TIMEOUT";

    /// <summary>The longest <see cref="AnswerTimeout"/> accepted, in minutes.</summary>
    public const int MostTimeoutMinutes = 240;

    /// <summary>Environment variable that holds the API key of the OpenAI provider, unless another one is named.</summary>
    public const string DefaultApiKeyVariable = "OPENAI_API_KEY";

    /// <summary>The Ollama model used when none is given: small enough for a laptop, good at structured answers.</summary>
    public const string DefaultOllamaModel = "qwen3.5:9b";

    private static readonly Uri DefaultOllamaEndpoint = new("http://127.0.0.1:11434");
    private static readonly Uri DefaultOpenAIEndpoint = new("https://api.openai.com/v1");

    /// <summary>The API to use.</summary>
    public required ModelProvider Provider { get; init; }

    /// <summary>The model's name, as the provider knows it.</summary>
    public required string Model { get; init; }

    /// <summary>The API's base address. HTTPS, unless it is on this machine.</summary>
    public required Uri Endpoint { get; init; }

    /// <summary>The API key; null for providers that need none.</summary>
    public string? ApiKey { get; init; }

    /// <summary>
    /// The longest wait for one answer: ten minutes unless set. A model of a few billion parameters on a CPU can need
    /// longer for a long prompt.
    /// </summary>
    public TimeSpan AnswerTimeout { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Resolves the settings from explicit values, falling back to the environment: <see cref="ProviderVariable"/>,
    /// <see cref="ModelVariable"/>, <see cref="EndpointVariable"/>, <see cref="TimeoutVariable"/> and Ollama's own <c>OLLAMA_HOST</c>. The API key is
    /// read from <paramref name="apiKeyVariable"/>; when none is named, from <see cref="DefaultApiKeyVariable"/>, but
    /// only for api.openai.com, so an OpenAI key never reaches another service.
    /// </summary>
    /// <param name="provider">ollama or openai; null for the environment's choice, else Ollama.</param>
    /// <param name="model">The model's name; null for the environment's choice.</param>
    /// <param name="endpoint">The API's base URL; null for the environment's choice, else the provider's own.</param>
    /// <param name="apiKeyVariable">The environment variable that holds the API key; null for the default.</param>
    /// <param name="environment">Reads an environment variable.</param>
    /// <param name="dryRun">Nothing will be sent, so a missing API key is not an error.</param>
    /// <param name="timeoutMinutes">The longest wait for one answer, in minutes; null for the environment's choice, else ten.</param>
    /// <exception cref="ModelConfigurationException">A value is missing or invalid.</exception>
    public static ModelSettings Resolve(string? provider, string? model, string? endpoint, string? apiKeyVariable, Func<string, string?> environment, bool dryRun = false, int? timeoutMinutes = null)
    {
        ArgumentNullException.ThrowIfNull(environment);
        string? Variable(string name) => environment(name) is { Length: > 0 } value ? value.Trim() : null;

        ModelProvider kind = (provider ?? Variable(ProviderVariable))?.ToLowerInvariant() switch
        {
            null or "ollama" => ModelProvider.Ollama,
            "openai" => ModelProvider.OpenAI,
            { } other => throw new ModelConfigurationException(
                ErrorCode.InvalidArguments,
                $"Unknown AI provider '{other}'.",
                "Use ollama or openai (any OpenAI-compatible service, with --endpoint)."),
        };

        model ??= Variable(ModelVariable);
        endpoint ??= Variable(EndpointVariable);
        ModelSettings settings = kind switch
        {
            ModelProvider.Ollama => new ModelSettings
            {
                Provider = kind,
                Model = model ?? DefaultOllamaModel,
                Endpoint = ParseEndpoint(endpoint ?? OllamaHost(Variable("OLLAMA_HOST"))) ?? DefaultOllamaEndpoint,
            },
            _ => OpenAI(model, ParseEndpoint(endpoint) ?? DefaultOpenAIEndpoint, apiKeyVariable, Variable, dryRun),
        };
        return Minutes(timeoutMinutes, Variable(TimeoutVariable)) is { } minutes ? settings with { AnswerTimeout = TimeSpan.FromMinutes(minutes) } : settings;
    }

    private static int? Minutes(int? explicitMinutes, string? variable)
    {
        int? minutes = explicitMinutes
            ?? (variable is null ? null : int.TryParse(variable, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) ? parsed : 0);
        return minutes is null or (>= 1 and <= MostTimeoutMinutes)
            ? minutes
            : throw new ModelConfigurationException(
                ErrorCode.InvalidArguments,
                $"The answer timeout must be a whole number of minutes from 1 to {MostTimeoutMinutes}{(explicitMinutes is null ? $"; {TimeoutVariable} is '{variable}'" : "")}.",
                $"Pass --model-timeout with the minutes to wait for each answer, or set {TimeoutVariable}.");
    }

    /// <summary>Whether <paramref name="endpoint"/> is on this machine.</summary>
    internal static bool IsLoopback(Uri endpoint) =>
        endpoint.IsLoopback || (IPAddress.TryParse(endpoint.Host.Trim('[', ']'), out IPAddress? address) && IPAddress.IsLoopback(address));

    /// <summary>The endpoint as it may be shown and recorded: no credentials, query or fragment.</summary>
    internal static string Display(Uri endpoint) => endpoint.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped);

    /// <summary>Refuses to send dump data unencrypted to another machine.</summary>
    /// <exception cref="ModelConfigurationException">The endpoint is plain HTTP and not on this machine.</exception>
    internal static void RequireEncryption(Uri endpoint)
    {
        if (endpoint.Scheme != Uri.UriSchemeHttps && !IsLoopback(endpoint))
        {
            throw new ModelConfigurationException(
                ErrorCode.InvalidArguments,
                $"Refusing to send dump data to {Display(endpoint)} without encryption.",
                "Use an https endpoint, or a model on this machine (localhost).");
        }
    }

    // The generated ToString would print the key into logs and assertion messages.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append(CultureInfo.InvariantCulture, $"Provider = {Provider}, Model = {Model}, Endpoint = {Display(Endpoint)}, ApiKey = {(ApiKey is null ? "null" : "***")}, AnswerTimeout = {AnswerTimeout}");
        return true;
    }

    private static ModelSettings OpenAI(string? model, Uri endpoint, string? apiKeyVariable, Func<string, string?> variable, bool dryRun)
    {
        if (model is null)
        {
            throw new ModelConfigurationException(
                ErrorCode.AINotConfigured,
                "No model was chosen for the OpenAI provider.",
                $"Pass --model with the name of the model to use, or set {ModelVariable}.");
        }

        string? keyVariable = apiKeyVariable ?? (string.Equals(endpoint.Host, DefaultOpenAIEndpoint.Host, StringComparison.OrdinalIgnoreCase) ? DefaultApiKeyVariable : null);
        string? key = keyVariable is null ? null : variable(keyVariable);

        // A server on this machine, such as LM Studio or Ollama's OpenAI-compatible API, needs no key.
        if (key is null && !dryRun && !IsLoopback(endpoint))
        {
            throw keyVariable is null
                ? new ModelConfigurationException(
                    ErrorCode.AINotConfigured,
                    $"No API key was named for {endpoint.Host}.",
                    $"Pass --api-key-env with the environment variable that holds it. {DefaultApiKeyVariable} is only sent to {DefaultOpenAIEndpoint.Host}.")
                : new ModelConfigurationException(
                    ErrorCode.AINotConfigured,
                    $"The environment variable {keyVariable} holds no API key.",
                    "Set it to your API key. DumpMiner never takes a key on the command line, where other processes and the shell history can read it.");
        }

        return new ModelSettings { Provider = ModelProvider.OpenAI, Model = model, Endpoint = endpoint, ApiKey = key };
    }

    // OLLAMA_HOST is what the Ollama server binds to, such as "0.0.0.0" or "[::]:11434"; a client connects to it on this
    // machine. Without a scheme, the port defaults to Ollama's own, as in Ollama.
    private static string? OllamaHost(string? value)
    {
        if (value is null)
        {
            return null;
        }

        bool hasScheme = value.Contains("://", StringComparison.Ordinal);
        if (!Uri.TryCreate(hasScheme ? value : "ollama://" + value, UriKind.Absolute, out Uri? uri))
        {
            return value;
        }

        var builder = new UriBuilder(uri);
        if (!hasScheme)
        {
            builder.Scheme = Uri.UriSchemeHttp;
            builder.Port = uri.Port < 0 ? DefaultOllamaEndpoint.Port : uri.Port;
        }

        if (uri.Host is "0.0.0.0" or "[::]")
        {
            builder.Host = "127.0.0.1";
        }

        return builder.Uri.ToString();
    }

    private static Uri? ParseEndpoint(string? value)
    {
        if (value is null)
        {
            return null;
        }

        // The value is not echoed: it can hold credentials.
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https"))
        {
            throw new ModelConfigurationException(
                ErrorCode.InvalidArguments,
                "The AI endpoint is not an absolute http or https URL.",
                "Pass one such as https://api.openai.com/v1 with --endpoint, or check DUMPMINER_AI_ENDPOINT and OLLAMA_HOST.");
        }

        RequireEncryption(uri);
        return uri;
    }
}

/// <summary>The model settings are missing or invalid; <see cref="Code"/> says which error to report.</summary>
public sealed class ModelConfigurationException(ErrorCode code, string message, string? hint) : Exception(message)
{
    /// <summary>The error code to report.</summary>
    public ErrorCode Code { get; } = code;

    /// <summary>What to do about it; null when there is no advice.</summary>
    public string? Hint { get; } = hint;
}
