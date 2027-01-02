// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using DumpMiner.Analysis;

namespace DumpMiner.Engine;

/// <summary>How to start an engine process: <c>dumpminer engine</c>, or a test double.</summary>
/// <param name="FileName">The executable.</param>
/// <param name="Arguments">Its arguments.</param>
public sealed record EngineLaunch(string FileName, IReadOnlyList<string> Arguments)
{
    /// <summary>Environment variables to set or, with a null value, remove for the engine.</summary>
    public IReadOnlyDictionary<string, string?> Environment { get; init; } = new Dictionary<string, string?>();

    /// <summary>How long a cancelled request may take to end before the engine process is ended.</summary>
    public TimeSpan CancelGracePeriod { get; init; } = TimeSpan.FromSeconds(10);
}

/// <summary>A request to an engine failed; <see cref="Error"/> says why.</summary>
public class EngineException : Exception
{
    /// <summary>Creates the exception for <paramref name="error"/>.</summary>
    public EngineException(ErrorDetail error)
        : base(error?.Message)
    {
        ArgumentNullException.ThrowIfNull(error);
        Error = error;
    }

    /// <summary>The error the engine returned.</summary>
    public ErrorDetail Error { get; }
}

/// <summary>The engine process ended while a request was waiting for its answer, or before the request was sent.</summary>
public sealed class EngineCrashedException : EngineException
{
    /// <summary>Creates the exception for an engine that ended with <paramref name="exitCode"/>.</summary>
    public EngineCrashedException(string method, int exitCode, IReadOnlyList<string> lastErrorLines)
        : base(new ErrorDetail
        {
            Code = ErrorCode.EngineCrashed,
            Message = string.Create(CultureInfo.InvariantCulture, $"The analysis engine for this dump stopped (exit code {exitCode}) during {method}."),
            Hint = "The runtime's DAC may have crashed on this dump, or the engine was stopped because it did not end a cancelled request.",
        })
    {
        ExitCode = exitCode;
        LastErrorLines = lastErrorLines;
    }

    /// <summary>The engine's exit code; on Linux and macOS, 128 plus the signal number when a signal ended it.</summary>
    public int ExitCode { get; }

    /// <summary>The last lines the engine wrote to standard error. They can quote text from the dump.</summary>
    public IReadOnlyList<string> LastErrorLines { get; }
}

/// <summary>
/// The host side of <see cref="EngineProtocol"/>: starts an engine process, sends it requests and matches answers to
/// them by ID. A crash of the engine fails the waiting requests with <see cref="EngineCrashedException"/>; the host
/// keeps running and can start a new engine.
/// </summary>
public sealed class EngineClient : IAsyncDisposable
{
    private const int KeptErrorLines = 20;
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Process _process;
    private readonly Action<string> _log;
    private readonly ConcurrentDictionary<long, Pending> _pending = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly Queue<string> _errorLines = new();
    private readonly TimeSpan _cancelGracePeriod;
    private readonly Task _exit;
    private readonly Task _readOutput;
    private readonly Task _readErrors;
    private long _nextId;
    private volatile bool _ended;
    private volatile bool _stopping;
    private int _exitCode = -1;

    private EngineClient(Process process, Action<string> log, TimeSpan cancelGracePeriod)
    {
        _process = process;
        _log = log;
        _cancelGracePeriod = cancelGracePeriod;

        // The only wait for the exit: each one adds a handler to the process's event, and .NET can lose one of two that
        // are added at the same time, whose wait then never ends.
        _exit = process.WaitForExitAsync();
        _readErrors = Task.Run(ReadErrorsAsync);
        _readOutput = Task.Run(ReadOutputAsync);
    }

    /// <summary>Whether the engine process has ended, or is being ended; every request then fails.</summary>
    public bool HasEnded => _ended || _stopping;

    /// <summary>Starts an engine and checks that it speaks this protocol version.</summary>
    /// <param name="launch">How to start it.</param>
    /// <param name="log">Receives the engine's standard error, line by line.</param>
    /// <param name="cancellationToken">Cancels the handshake.</param>
    /// <exception cref="EngineException">The engine could not be started, or it speaks another protocol version.</exception>
    public static async Task<EngineClient> StartAsync(EngineLaunch launch, Action<string> log, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(launch);
        ArgumentNullException.ThrowIfNull(log);
        var start = new ProcessStartInfo(launch.FileName)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in launch.Arguments)
        {
            start.ArgumentList.Add(argument);
        }

        foreach ((string name, string? value) in launch.Environment)
        {
            if (value is null)
            {
                start.Environment.Remove(name);
            }
            else
            {
                start.Environment[name] = value;
            }
        }

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new InvalidOperationException("No process was started.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new EngineException(new ErrorDetail { Code = ErrorCode.InternalError, Message = $"The analysis engine could not be started: {ex.Message}" });
        }

        EngineLifetime.TieToThisProcess(process, log);

        var client = new EngineClient(process, log, launch.CancelGracePeriod);
        try
        {
            EngineInfo info = await client.RequestAsync(EngineProtocol.Initialize, new Empty(), EngineJsonContext.Default.Empty, EngineJsonContext.Default.EngineInfo, null, cancellationToken).ConfigureAwait(false);
            // Hosts and engines exchange documents of one build, such as analysis progress, that have no published schema.
            if (info.ProtocolVersion != EngineProtocol.Version || info.EngineVersion != ToolInfo.Current.Version)
            {
                throw new EngineException(new ErrorDetail
                {
                    Code = ErrorCode.InternalError,
                    Message = $"The analysis engine is DumpMiner {info.EngineVersion} with protocol version {info.ProtocolVersion}, not {ToolInfo.Current.Version} with {EngineProtocol.Version}.",
                    Hint = "Use the engine of the same DumpMiner build.",
                });
            }

            return client;
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Sends a request and waits for its answer. Cancelling <paramref name="cancellationToken"/> asks the engine to
    /// cancel, and the request then ends with the engine's answer: an error, or for an analysis a partial report. An
    /// engine that does not answer within <see cref="EngineLaunch.CancelGracePeriod"/> is ended, and the request fails
    /// with <see cref="EngineCrashedException"/>.
    /// </summary>
    /// <param name="method">One of <see cref="EngineProtocol.Methods"/>.</param>
    /// <param name="parameters">The request's parameters.</param>
    /// <param name="parametersType">Serializes <paramref name="parameters"/>.</param>
    /// <param name="resultType">Deserializes the result.</param>
    /// <param name="notification">Receives the method and parameters of each notification sent for this request.</param>
    /// <param name="cancellationToken">Asks the engine to cancel the request.</param>
    /// <exception cref="EngineException">The engine answered with an error.</exception>
    /// <exception cref="EngineCrashedException">The engine ended before it answered.</exception>
    public async Task<TResult> RequestAsync<TParameters, TResult>(
        string method,
        TParameters parameters,
        JsonTypeInfo<TParameters> parametersType,
        JsonTypeInfo<TResult> resultType,
        Action<string, JsonElement>? notification,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(method);
        ArgumentNullException.ThrowIfNull(parametersType);
        ArgumentNullException.ThrowIfNull(resultType);
        long id = Interlocked.Increment(ref _nextId);
        var pending = new Pending(method, notification);
        _pending[id] = pending;
        if (_ended)
        {
            _pending.TryRemove(id, out _);
            throw Crashed(method);
        }

        try
        {
            await WriteAsync(writer =>
            {
                writer.WriteNumber("id", id);
                writer.WriteString("method", method);
                writer.WritePropertyName("params");
                JsonSerializer.Serialize(writer, parameters, parametersType);
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The engine ended while the request was written; the output reader fails the request.
        }

        JsonElement result;
        using (cancellationToken.Register(() => _ = CancelAsync(id)))
        {
            result = await pending.Answer.Task.ConfigureAwait(false);
        }

        return result.Deserialize(resultType) ?? throw new EngineException(new ErrorDetail { Code = ErrorCode.InternalError, Message = $"The engine returned no result for {method}." });
    }

    /// <summary>Closes the engine's input so that it stops, and ends the process if it does not stop in time.</summary>
    public async ValueTask DisposeAsync()
    {
        try
        {
            _process.StandardInput.Close();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Already gone.
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await _exit.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _process.Kill(entireProcessTree: true);
            await _exit.ConfigureAwait(false);
        }

        await Task.WhenAll(_readOutput, _readErrors).ConfigureAwait(false);
        _process.Dispose();
        _writeLock.Dispose();
    }

    // Native code in the DAC can loop on a damaged dump without ever checking for cancellation: an engine that does not
    // answer a cancelled request in time is ended, which fails the request as a crash.
    private async Task CancelAsync(long id)
    {
        try
        {
            await WriteAsync(writer =>
            {
                writer.WriteString("method", EngineProtocol.CancelRequest);
                writer.WriteStartObject("params");
                writer.WriteNumber("id", id);
                writer.WriteEndObject();
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The engine has ended; the waiting request fails with that.
            return;
        }

        if (!_pending.TryGetValue(id, out Pending? pending))
        {
            return;
        }

        try
        {
            await pending.Answer.Task.WaitAsync(_cancelGracePeriod).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Set before the kill: an answer that arrives meanwhile must not make the engine look usable to the next request.
            _stopping = true;
            _log(string.Create(CultureInfo.InvariantCulture, $"The engine did not end the cancelled {pending.Method} request within {_cancelGracePeriod.TotalSeconds:0.#} s; stopping it."));
            Kill();
        }
        catch (Exception)
        {
            // The request ended, with whatever error; RequestAsync reports it.
        }
    }

    private void Kill()
    {
        try
        {
            _process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // Already gone.
        }
    }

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
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            Stream input = _process.StandardInput.BaseStream;
            await input.WriteAsync(buffer.GetBuffer().AsMemory(0, (int)buffer.Length)).ConfigureAwait(false);
            await input.FlushAsync().ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadOutputAsync()
    {
        try
        {
            while (await _process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                try
                {
                    Receive(line);
                }
                catch (Exception ex) when (ex is not IOException)
                {
                    // Reading must go on, or the engine blocks on a full pipe while a request waits for it.
                    _log($"Handling a line from the engine failed: {ex}");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The engine ended.
        }
        finally
        {
            await _exit.ConfigureAwait(false);
            await _readErrors.ConfigureAwait(false);
            _exitCode = _process.ExitCode;
            _ended = true;
            foreach (long id in _pending.Keys)
            {
                if (_pending.TryRemove(id, out Pending? pending))
                {
                    pending.Answer.TrySetException(Crashed(pending.Method));
                }
            }
        }
    }

    // A line the engine should not have written, such as native code printing to standard output, is logged and skipped.
    private void Receive(string line)
    {
        JsonElement message;
        try
        {
            message = JsonElement.Parse(line);
        }
        catch (JsonException)
        {
            _log($"The engine wrote a line that is not JSON: {line}");
            return;
        }

        if (message.ValueKind != JsonValueKind.Object)
        {
            _log($"The engine wrote a line that is not a JSON-RPC message: {line}");
            return;
        }

        if (message.TryGetProperty("method", out JsonElement method))
        {
            if (method.ValueKind == JsonValueKind.String
                && message.TryGetProperty("params", out JsonElement parameters)
                && parameters.ValueKind == JsonValueKind.Object
                && parameters.TryGetProperty("requestId", out JsonElement requestId)
                && requestId.ValueKind == JsonValueKind.Number
                && requestId.TryGetInt64(out long target)
                && _pending.TryGetValue(target, out Pending? owner))
            {
                try
                {
                    owner.Notification?.Invoke(method.GetString()!, parameters);
                }
                catch (Exception ex)
                {
                    _log($"Handling the engine's {method.GetString()} notification failed: {ex}");
                }
            }

            return;
        }

        if (!message.TryGetProperty("id", out JsonElement idElement)
            || idElement.ValueKind != JsonValueKind.Number
            || !idElement.TryGetInt64(out long id)
            || !_pending.TryRemove(id, out Pending? pending))
        {
            _log($"The engine answered a request that is not waiting: {line}");
            return;
        }

        if (message.TryGetProperty("result", out JsonElement result))
        {
            pending.Answer.TrySetResult(result);
        }
        else
        {
            pending.Answer.TrySetException(new EngineException(ErrorOf(message, pending.Method)));
        }
    }

    private static ErrorDetail ErrorOf(JsonElement message, string method)
    {
        if (message.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.Object)
        {
            if (error.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Object)
            {
                try
                {
                    if (data.Deserialize(EngineJsonContext.Default.ErrorDetail) is { } detail)
                    {
                        return detail;
                    }
                }
                catch (JsonException)
                {
                    // Not an ErrorDetail: fall back to the JSON-RPC message.
                }
            }

            if (error.TryGetProperty("message", out JsonElement text) && text.ValueKind == JsonValueKind.String)
            {
                return new ErrorDetail { Code = ErrorCode.InternalError, Message = text.GetString()! };
            }
        }

        return new ErrorDetail { Code = ErrorCode.InternalError, Message = $"The engine's answer to {method} is not valid." };
    }

    private async Task ReadErrorsAsync()
    {
        try
        {
            while (await _process.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                lock (_errorLines)
                {
                    _errorLines.Enqueue(line);
                    if (_errorLines.Count > KeptErrorLines)
                    {
                        _errorLines.Dequeue();
                    }
                }

                _log(line);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The engine ended.
        }
    }

    private EngineCrashedException Crashed(string method)
    {
        string[] lines;
        lock (_errorLines)
        {
            lines = [.. _errorLines];
        }

        return new EngineCrashedException(method, _exitCode, lines);
    }

    private sealed class Pending(string method, Action<string, JsonElement>? notification)
    {
        public string Method { get; } = method;

        public Action<string, JsonElement>? Notification { get; } = notification;

        public TaskCompletionSource<JsonElement> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
