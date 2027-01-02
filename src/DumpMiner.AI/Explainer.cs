// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.ClientModel;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using DumpMiner.Analysis;
using Microsoft.Extensions.AI;

namespace DumpMiner.AI;

/// <summary>
/// Asks a model to explain an analysis report and checks every statement of its answer against the report's
/// evidence. Every front end explains through this class, so they all send and check the same content.
/// </summary>
/// <param name="connection">The model to ask.</param>
/// <param name="time">The clock for <see cref="ExplanationTiming"/>; defaults to the system clock.</param>
public sealed partial class Explainer(ModelConnection connection, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>How long to wait for the model's answer.</summary>
    internal TimeSpan Timeout { get; init; } = connection.AnswerTimeout;

    /// <summary>Prepares what would be sent, without sending it.</summary>
    /// <exception cref="ArgumentException">The request names a finding that is not in the report.</exception>
    public Explanation Prepare(AnalysisReport report, ExplanationRequest request)
    {
        long start = _time.GetTimestamp();
        Request prepared = Build(report, request);
        return Result(report, request, prepared, start) with { Status = ExplanationStatus.NotSent };
    }

    /// <summary>
    /// Sends the report to the model and checks its answer. Failures of the model or its endpoint are reported in
    /// the explanation, with status <see cref="ExplanationStatus.Failed"/>, rather than thrown.
    /// </summary>
    /// <exception cref="ArgumentException">The request names a finding that is not in the report.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public async Task<Explanation> ExplainAsync(AnalysisReport report, ExplanationRequest request, CancellationToken cancellationToken = default)
    {
        long start = _time.GetTimestamp();
        Request prepared = Build(report, request);
        Explanation result = Result(report, request, prepared, start);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        long asked = _time.GetTimestamp();
        ChatResponse response;
        try
        {
            response = await connection.Client
                .GetResponseAsync(prepared.Messages, connection.CreateOptions(prepared.Characters), timeout.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failed(result, start, asked, ErrorCode.AIUnavailable, $"The model did not answer within {Timeout.TotalMinutes:0.#} minutes.", TimeoutHint);
        }
        catch (Exception ex) when (Classify(ex) is var (code, hint))
        {
            return Failed(result, start, asked, code, $"The request to {connection.Model.Endpoint} failed: {connection.Redact(ex.Message)}", hint);
        }

        result = result with
        {
            Usage = response.Usage is { } usage ? new TokenUsage { InputTokens = usage.InputTokenCount, OutputTokens = usage.OutputTokenCount } : null,
        };
        if (response.FinishReason == ChatFinishReason.Length)
        {
            return Failed(
                result,
                start,
                asked,
                ErrorCode.AIAnswerUnusable,
                "The model's answer was cut off before it ended.",
                "A model that thinks before it answers can use up its output. Try a model without thinking, or Ollama's own API instead of its OpenAI-compatible one.");
        }

        if (Parse(response.Text) is not { } statements)
        {
            return Failed(result, start, asked, ErrorCode.AIAnswerUnusable, "The model's answer is not the JSON it was asked for.", "Try a larger model.");
        }

        if (statements.Length == 0)
        {
            return Failed(result, start, asked, ErrorCode.AIAnswerUnusable, "The model made no statements.", "Try a larger model.");
        }

        Statement[] checkedStatements = [.. statements.Select(s => StatementCheck.Check(KindOf(s.Kind), s.Text, s.Citations, prepared.Context))];
        return prepared.Context.Hidden.Show(result with
        {
            Status = ExplanationStatus.Complete,
            Statements = checkedStatements,
            Timing = Timing(start, asked),
        });
    }

    private static Request Build(AnalysisReport report, ExplanationRequest request)
    {
        var context = GroundingContext.Build(report, request);
        ChatMessage[] messages =
        [
            new(ChatRole.System, string.Join("\n- ", [Prompt.Instructions, .. context.OmittedFindings + context.OmittedEvidence > 0 ? [Prompt.LeftOut] : Array.Empty<string>(), .. context.Hidden.Any ? [HiddenNames.Instruction] : Array.Empty<string>()])),
            new(ChatRole.User, Prompt.Request(request, context)),
        ];
        return new Request(context, messages, messages.Sum(m => m.Text.Length));
    }

    private Explanation Result(AnalysisReport report, ExplanationRequest request, Request prepared, long start) => new()
    {
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Tool = ToolInfo.Current,
        Status = ExplanationStatus.Failed,
        Model = connection.Model,
        Request = request,
        Sent = new SentContent
        {
            Messages = [.. prepared.Messages.Select(m => new SentMessage { Role = m.Role == ChatRole.System ? MessageRole.System : MessageRole.User, Text = m.Text })],
            Characters = prepared.Characters,
            WithheldExceptionMessages = prepared.Context.WithheldExceptionMessages,
            OmittedFrames = prepared.Context.OmittedFrames,
            OmittedFindings = prepared.Context.OmittedFindings,
            OmittedEvidence = prepared.Context.OmittedEvidence,
        },
        Statements = [],
        Timing = new ExplanationTiming { TotalMs = _time.GetElapsedTime(start).TotalMilliseconds },
        Report = report,
    };

    private Explanation Failed(Explanation result, long start, long asked, ErrorCode code, string message, string? hint) => result with
    {
        Status = ExplanationStatus.Failed,
        Error = new ErrorDetail { Code = code, Message = message, Hint = hint },
        Timing = Timing(start, asked),
    };

    private ExplanationTiming Timing(long start, long asked) => new()
    {
        ModelMs = _time.GetElapsedTime(asked).TotalMilliseconds,
        TotalMs = _time.GetElapsedTime(start).TotalMilliseconds,
    };

    /// <summary>The hint for a model that did not answer in time.</summary>
    internal const string TimeoutHint = $"Allow more time with --model-timeout or {ModelSettings.TimeoutVariable}, or use a smaller model.";

    /// <summary>The error code and hint for a failed request to a model; null for an exception that is not one.</summary>
    internal static (ErrorCode Code, string? Hint)? Classify(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } or ClientResultException { Status: 404 } =>
            (ErrorCode.AIModelNotFound, "Check the model name. For Ollama, download the model first: ollama pull <model>."),
        HttpRequestException { StatusCode: null } or ClientResultException { Status: 0 } =>
            (ErrorCode.AIUnavailable, "Check that the model server is running and reachable. For Ollama: ollama serve."),
        ClientResultException { Status: 401 or 403 } =>
            (ErrorCode.AIRequestFailed, "Check the API key."),
        HttpRequestException or ClientResultException or OllamaSharp.Models.Exceptions.OllamaException or IOException =>
            (ErrorCode.AIRequestFailed, null),
        JsonException =>
            (ErrorCode.AIRequestFailed, "Check that the endpoint is an Ollama or OpenAI-compatible API."),
        _ => null,
    };

    private static StatementKind KindOf(string? kind) => kind?.ToLowerInvariant() switch
    {
        "inference" => StatementKind.Inference,
        "suggestion" => StatementKind.Suggestion,
        _ => StatementKind.Fact,
    };

    // Structured output is a request, not a guarantee: some servers ignore it, so the answer is validated here.
    private static AnswerStatement[]? Parse(string text)
    {
        ReadOnlySpan<char> json = text.AsSpan().Trim();
        if (json.StartsWith("```", StringComparison.Ordinal))
        {
            json = json[(json.IndexOf('\n') + 1)..].TrimEnd().TrimEnd('`');
        }

        Answer? answer;
        try
        {
            answer = JsonSerializer.Deserialize(json, AnswerJsonContext.Default.Answer);
        }
        catch (JsonException)
        {
            return null;
        }

        return answer?.Statements is { } statements && statements.All(s => s is not null) ? [.. statements.OfType<AnswerStatement>()] : null;
    }

    private sealed record Request(GroundingContext Context, ChatMessage[] Messages, int Characters);

    internal sealed record Answer(IReadOnlyList<AnswerStatement?> Statements);

    internal sealed record AnswerStatement(string? Kind, IReadOnlyList<string?> Citations, string Text);

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true)]
    [JsonSerializable(typeof(Answer))]
    internal sealed partial class AnswerJsonContext : JsonSerializerContext;
}
