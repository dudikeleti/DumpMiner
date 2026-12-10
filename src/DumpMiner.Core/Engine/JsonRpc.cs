// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using DumpMiner.Analysis;

namespace DumpMiner.Engine;

/// <summary>
/// JSON-RPC 2.0 as DumpMiner's processes speak it: one UTF-8 JSON object per line, on standard input and output. The
/// engine and the desktop host serve requests this way.
/// </summary>
public static class JsonRpc
{
    /// <summary>The line is not JSON.</summary>
    public const int ParseError = -32700;

    /// <summary>The line is JSON, but not a request.</summary>
    public const int InvalidRequest = -32600;

    /// <summary>The method is not served.</summary>
    public const int MethodNotFound = -32601;

    /// <summary>The parameters are not valid; the error's <c>data</c> is an <see cref="ErrorDetail"/>.</summary>
    public const int InvalidParams = -32602;

    /// <summary>The ID of <paramref name="message"/>: a number or a string, or null for a notification.</summary>
    public static JsonElement? IdOf(JsonElement message) =>
        message.ValueKind == JsonValueKind.Object && message.TryGetProperty("id", out JsonElement id) && id.ValueKind is JsonValueKind.Number or JsonValueKind.String ? id : null;

    /// <summary>Whether two IDs are the same: 1 and "1" are not.</summary>
    public static bool IdEquals(JsonElement a, JsonElement b) => a.ValueKind == b.ValueKind && a.GetRawText() == b.GetRawText();

    /// <summary>Reads a request's parameters; missing or null parameters read as an empty object.</summary>
    /// <exception cref="JsonRpcParamsException">The parameters do not fit <paramref name="type"/>.</exception>
    public static T ReadParams<T>(JsonElement parameters, JsonTypeInfo<T> type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (parameters.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            parameters = JsonElement.Parse("{}");
        }

        try
        {
            return parameters.Deserialize(type) ?? throw new JsonRpcParamsException("The parameters are null.");
        }
        catch (JsonException ex)
        {
            throw new JsonRpcParamsException($"The parameters are not valid: {ex.Message}");
        }
    }
}

/// <summary>A request's parameters are not valid; it is answered with <see cref="JsonRpc.InvalidParams"/>.</summary>
public sealed class JsonRpcParamsException : Exception
{
    /// <summary>Creates the exception with the text of the error.</summary>
    public JsonRpcParamsException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with no text.</summary>
    public JsonRpcParamsException()
    {
    }

    /// <summary>Creates the exception with the text of the error and its cause.</summary>
    public JsonRpcParamsException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Writes JSON-RPC messages to a stream on which several requests may answer at once, one whole line at a time.</summary>
public sealed class JsonRpcWriter : IDisposable
{
    private readonly Stream _output;
    private readonly SemaphoreSlim _lock = new(1, 1);

    /// <summary>Creates a writer to <paramref name="output"/>, such as standard output.</summary>
    public JsonRpcWriter(Stream output)
    {
        ArgumentNullException.ThrowIfNull(output);
        _output = output;
    }

    /// <summary>Answers the request <paramref name="id"/> with <paramref name="result"/>.</summary>
    public Task WriteResultAsync<T>(JsonElement id, T result, JsonTypeInfo<T> type) =>
        WriteAsync(writer =>
        {
            writer.WritePropertyName("id");
            id.WriteTo(writer);
            writer.WritePropertyName("result");
            JsonSerializer.Serialize(writer, result, type);
        });

    /// <summary>Sends the notification <paramref name="method"/>.</summary>
    public Task WriteNotificationAsync<T>(string method, T parameters, JsonTypeInfo<T> type) =>
        WriteAsync(writer =>
        {
            writer.WriteString("method", method);
            writer.WritePropertyName("params");
            JsonSerializer.Serialize(writer, parameters, type);
        });

    /// <summary>Answers the request <paramref name="id"/>, or a line without one when it is null, with an error.</summary>
    public Task WriteErrorAsync(JsonElement? id, int code, string message, ErrorDetail? data) =>
        WriteAsync(writer =>
        {
            writer.WritePropertyName("id");
            if (id is { } value)
            {
                value.WriteTo(writer);
            }
            else
            {
                writer.WriteNullValue();
            }

            writer.WriteStartObject("error");
            writer.WriteNumber("code", code);
            writer.WriteString("message", message);
            if (data is not null)
            {
                writer.WritePropertyName("data");
                JsonSerializer.Serialize(writer, data, EngineJsonContext.Default.ErrorDetail);
            }

            writer.WriteEndObject();
        });

    /// <inheritdoc/>
    public void Dispose() => _lock.Dispose();

    private async Task WriteAsync(Action<Utf8JsonWriter> body)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("jsonrpc", "2.0");
            body(writer);
            writer.WriteEndObject();
        }

        buffer.WriteByte((byte)'\n');
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            await _output.WriteAsync(buffer.GetBuffer().AsMemory(0, (int)buffer.Length), CancellationToken.None).ConfigureAwait(false);
            await _output.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }
}
