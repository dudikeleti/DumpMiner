// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DumpMiner.Tests.Desktop;

/// <summary>A running <c>dumpminer host</c>, spoken to over its standard input and output as the app's shell does.</summary>
internal sealed class HostProcess : IAsyncDisposable
{
    private readonly Process _process;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly ConcurrentQueue<JsonElement> _notifications = new();
    private readonly ConcurrentQueue<JsonElement> _unmatched = new();
    private readonly ConcurrentQueue<string> _errors = new();
    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly Task _reader;
    private long _nextId;

    private HostProcess(Process process)
    {
        _process = process;
        _reader = Task.Run(ReadAsync);
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is { } line)
            {
                _errors.Enqueue(line);
            }
        };
        process.BeginErrorReadLine();
    }

    public static string Executable { get; } = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "dumpminer.exe" : "dumpminer");

    /// <summary>Messages the host wrote without an id this test sent, such as the answer to a line that is not JSON.</summary>
    public IReadOnlyCollection<JsonElement> Unmatched => _unmatched;

    /// <summary>What the host and its engines wrote to standard error so far.</summary>
    public IReadOnlyCollection<string> Errors => _errors;

    public Process Process => _process;

    public static HostProcess Start(IReadOnlyDictionary<string, string?>? environment = null, params string[] options) =>
        Start(new ProcessStartInfo(Executable), environment, options);

    /// <summary>
    /// Starts the host through the dotnet launcher rather than its own executable, as a process macOS lets createdump
    /// read: the launcher allows a debugger, and the apphost the SDK signs for the build does not.
    /// </summary>
    public static HostProcess StartWithLauncher()
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet");
        start.ArgumentList.Add(Path.ChangeExtension(Executable, ".dll"));
        return Start(start, null, []);
    }

    private static HostProcess Start(ProcessStartInfo start, IReadOnlyDictionary<string, string?>? environment, string[] options)
    {
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.StandardInputEncoding = new UTF8Encoding(false);
        start.StandardOutputEncoding = Encoding.UTF8;
        start.ArgumentList.Add("host");
        start.ArgumentList.Add("--offline");
        foreach (string option in options)
        {
            start.ArgumentList.Add(option);
        }

        foreach ((string name, string? value) in environment ?? new Dictionary<string, string?>())
        {
            start.Environment[name] = value;
        }

        return new HostProcess(Process.Start(start)!);
    }

    /// <summary>The notifications received so far, in order.</summary>
    public IReadOnlyList<JsonElement> Notifications => [.. _notifications];

    /// <summary>Sends a request and returns its id; <see cref="AnswerAsync"/> waits for the answer.</summary>
    public async Task<long> SendAsync(string method, object? parameters = null)
    {
        long id = Interlocked.Increment(ref _nextId);
        _pending[id] = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method };
        if (parameters is not null)
        {
            message["params"] = JsonSerializer.SerializeToNode(parameters, parameters.GetType(), Json.Options);
        }

        await WriteLineAsync(message.ToJsonString());
        return id;
    }

    /// <summary>Writes one line; tests send from several tasks at once, and a stream takes one write at a time.</summary>
    public async Task WriteLineAsync(string line)
    {
        await _writing.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            await _process.StandardInput.WriteLineAsync(line);
            await _process.StandardInput.FlushAsync();
        }
        finally
        {
            _writing.Release();
        }
    }

    public Task<JsonElement> AnswerAsync(long id) => _pending[id].Task.WaitAsync(TimeSpan.FromMinutes(5), TestContext.Current.CancellationToken);

    /// <summary>Sends a request with an id of the test's choosing, which may be one used before, and waits for its answer.</summary>
    public async Task<JsonElement> RequestWithIdAsync(long id, string method)
    {
        _pending[id] = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        await WriteLineAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method }.ToJsonString());
        return await AnswerAsync(id);
    }

    /// <summary>Sends a request and returns the whole answer: its <c>result</c> or its <c>error</c>.</summary>
    public async Task<JsonElement> RequestAsync(string method, object? parameters = null) => await AnswerAsync(await SendAsync(method, parameters));

    public async Task<JsonElement> ResultAsync(string method, object? parameters = null)
    {
        JsonElement answer = await RequestAsync(method, parameters);
        Assert.False(answer.TryGetProperty("error", out JsonElement error), $"{method} failed: {error}");
        return answer.GetProperty("result");
    }

    /// <summary>Sends a request that must fail and returns its JSON-RPC error.</summary>
    public async Task<JsonElement> ErrorAsync(string method, object? parameters = null)
    {
        JsonElement answer = await RequestAsync(method, parameters);
        Assert.True(answer.TryGetProperty("error", out JsonElement error), $"{method} did not fail: {answer}");
        return error;
    }

    /// <summary>Waits until the host or one of its engines has written a line to standard error that starts with <paramref name="prefix"/>.</summary>
    public async Task<string> ErrorLineAsync(string prefix, TimeSpan wait)
    {
        var timeout = Stopwatch.StartNew();
        while (true)
        {
            if (_errors.FirstOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal)) is { } line)
            {
                return line;
            }

            Assert.True(timeout.Elapsed < wait, $"No line starting with {prefix} on standard error within {wait}: {string.Join(Environment.NewLine, _errors)}");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Closes the host's input, as the shell does when it exits, and waits for the host to end.</summary>
    public async Task<int> CloseInputAsync(TimeSpan wait)
    {
        _process.StandardInput.Close();
        await _process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(wait, TestContext.Current.CancellationToken);
        return _process.ExitCode;
    }

    public async ValueTask DisposeAsync()
    {
        if (!_process.HasExited)
        {
            _process.StandardInput.Close();
            if (!_process.WaitForExit(TimeSpan.FromSeconds(30)))
            {
                _process.Kill(entireProcessTree: true);
            }
        }

        await _reader.WaitAsync(TimeSpan.FromSeconds(30));
        _process.Dispose();
        _writing.Dispose();
    }

    private async Task ReadAsync()
    {
        string reason = "The host ended before it answered.";
        try
        {
            while (await _process.StandardOutput.ReadLineAsync() is { } line)
            {
                JsonElement message;
                try
                {
                    message = JsonElement.Parse(line);
                }
                catch (JsonException ex)
                {
                    reason = $"The host wrote a line that is not JSON ({ex.Message}): {line}";
                    return;
                }

                if (message.TryGetProperty("method", out _))
                {
                    _notifications.Enqueue(message);
                }
                else if (message.TryGetProperty("id", out JsonElement id) && id.ValueKind == JsonValueKind.Number && _pending.TryGetValue(id.GetInt64(), out var pending))
                {
                    pending.TrySetResult(message);
                }
                else
                {
                    _unmatched.Enqueue(message);
                }
            }
        }
        finally
        {
            foreach (var pending in _pending.Values)
            {
                pending.TrySetException(new InvalidOperationException(reason));
            }
        }
    }
}

internal static class Json
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web);
}
