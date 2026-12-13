// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace DumpMiner.Mcp;

/// <summary>
/// The user's own observability servers, reached over MCP, that an investigation may ask what they recorded about a
/// trace the dump shows. Only the user's call templates leave this machine, filled in with a trace's IDs and times.
/// </summary>
/// <remarks>
/// A settings file names each source, how to reach it (a URL with headers, or a command), and the tool calls that ask it
/// about one trace:
/// <code>
/// {
///   "sources": {
///     "datadog": {
///       "url": "https://mcp.datadoghq.eu/v1/mcp",
///       "headers": { "Authorization": "Bearer ${DD_ACCESS_TOKEN}" },
///       "calls": [ { "tool": "get_datadog_trace", "arguments": { "trace_id": "{traceId}" } } ]
///     }
///   }
/// }
/// </code>
/// <c>${NAME}</c> in a URL, header, command, argument or environment value is read from the environment, so that
/// secrets stay out of the file. A call's argument texts may hold the placeholders <c>{traceId}</c>, <c>{spanId}</c>,
/// <c>{start}</c>, <c>{from}</c> and <c>{to}</c>, and nothing else from the dump.
/// </remarks>
public sealed partial class TraceSources : IAsyncDisposable
{
    /// <summary>How far before a trace's start <c>{from}</c> is.</summary>
    public static readonly TimeSpan Before = TimeSpan.FromMinutes(15);

    /// <summary>How far after a trace's start <c>{to}</c> is.</summary>
    public static readonly TimeSpan After = TimeSpan.FromHours(1);

    /// <summary>The longest text of a result that is kept; the rest is cut.</summary>
    public const int MaxTextLength = 6000;

    private static readonly string[] Placeholders = ["traceId", "spanId", "start", "from", "to"];
    private static readonly string[] SourceProperties = ["url", "headers", "command", "args", "env", "calls"];
    /// <summary>How long one call may take.</summary>
    internal static readonly TimeSpan CallTimeout = TimeSpan.FromMinutes(2);

    private readonly TraceSource[] _sources;

    internal TraceSources(IEnumerable<TraceSource> sources) => _sources = [.. sources];

    /// <summary>The sources' names, in the order the file lists them.</summary>
    public IReadOnlyList<string> Names => [.. _sources.Select(s => s.Name)];

    /// <summary>Reads the sources in the settings file at <paramref name="path"/>.</summary>
    /// <param name="path">The settings file.</param>
    /// <param name="environment">Reads an environment variable, for <c>${NAME}</c>.</param>
    /// <param name="log">Where to say what a source could not do, for the user; null says nothing.</param>
    /// <exception cref="TraceSourceException">The file cannot be read, or does not describe sources as above.</exception>
    public static TraceSources Load(string path, Func<string, string?> environment, Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new TraceSourceException($"Cannot read {path}: {ex.Message}");
        }

        return Parse(json, environment, log);
    }

    /// <summary>Reads the sources in <paramref name="json"/>, as <see cref="Load"/> does.</summary>
    /// <exception cref="TraceSourceException"><paramref name="json"/> does not describe sources.</exception>
    public static TraceSources Parse(string json, Func<string, string?> environment, Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(environment);
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, AllowDuplicateProperties = false });
        }
        catch (JsonException ex)
        {
            throw new TraceSourceException($"The trace sources are not JSON: {ex.Message}");
        }

        if (root is not JsonObject { Count: 1 } top || top["sources"] is not JsonObject { Count: > 0 } sources)
        {
            throw new TraceSourceException("The trace sources need one property, \"sources\", that names at least one source.");
        }

        return new TraceSources(sources.Select(source => ParseSource(source.Key, source.Value, environment, log)));
    }

    /// <summary>
    /// Makes each call of <paramref name="source"/> about <paramref name="trace"/>, and returns what they gave: a result
    /// or an error each. Failures are returned, not thrown.
    /// </summary>
    internal async Task<JsonArray> QueryAsync(string source, TraceContext trace, CancellationToken cancellationToken) =>
        await _sources.Single(s => s.Name == source).QueryAsync(trace, cancellationToken).ConfigureAwait(false);

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        foreach (TraceSource source in _sources)
        {
            await source.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Fills the placeholders in a call's arguments; null when the trace has no value for one of them.</summary>
    internal static JsonObject? Fill(JsonObject arguments, TraceContext trace) =>
        Fill((JsonNode)arguments, trace, out bool missing) is JsonObject filled && !missing ? filled : null;

    private static JsonNode? Fill(JsonNode? node, TraceContext trace, out bool missing)
    {
        missing = false;
        switch (node)
        {
            case JsonObject obj:
                var filled = new JsonObject();
                foreach (var (name, child) in obj)
                {
                    filled[name] = Fill(child, trace, out bool childMissing);
                    missing |= childMissing;
                }

                return filled;
            case JsonArray array:
                var items = new JsonArray();
                foreach (JsonNode? child in array)
                {
                    items.Add(Fill(child, trace, out bool childMissing));
                    missing |= childMissing;
                }

                return items;
            case JsonValue value when value.TryGetValue(out string? text):
                bool unknown = false;
                string result = Placeholder().Replace(text, match =>
                {
                    string? filledIn = ValueOf(match.Groups[1].Value, trace);
                    unknown |= filledIn is null;
                    return filledIn ?? match.Value;
                });
                missing = unknown;
                return JsonValue.Create(result);
            default:
                return node?.DeepClone();
        }
    }

    private static string? ValueOf(string placeholder, TraceContext trace) => placeholder switch
    {
        "traceId" => trace.TraceId,
        "spanId" => trace.SpanId,
        "start" => Time(trace.Start),
        "from" => Time(trace.Start - Before),
        "to" => Time(trace.Start + After),
        _ => null,
    };

    private static string? Time(DateTimeOffset? time) => time?.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static TraceSource ParseSource(string name, JsonNode? node, Func<string, string?> environment, Action<string>? log)
    {
        if (string.IsNullOrWhiteSpace(name) || node is not JsonObject source)
        {
            throw new TraceSourceException($"Trace source \"{name}\" must be an object.");
        }

        if (source.FirstOrDefault(p => !SourceProperties.Contains(p.Key, StringComparer.Ordinal)) is { Key: { } unknown })
        {
            throw new TraceSourceException($"Trace source \"{name}\" has an unknown property \"{unknown}\"; it takes {string.Join(", ", SourceProperties)}.");
        }

        string? url = Text(source, "url", name, environment);
        string? command = Text(source, "command", name, environment);
        if ((url is null) == (command is null))
        {
            throw new TraceSourceException($"Trace source \"{name}\" needs either \"url\" or \"command\", not both.");
        }

        if (url is not null && (source["args"] is not null || source["env"] is not null))
        {
            throw new TraceSourceException($"Trace source \"{name}\" has a URL, so it takes \"headers\", not \"args\" or \"env\".");
        }

        if (command is not null && source["headers"] is not null)
        {
            throw new TraceSourceException($"Trace source \"{name}\" runs a command, so it takes \"args\" and \"env\", not \"headers\".");
        }

        if (source["calls"] is not JsonArray { Count: > 0 } calls)
        {
            throw new TraceSourceException($"Trace source \"{name}\" needs \"calls\": at least one {{\"tool\", \"arguments\"}} that asks it about a trace.");
        }

        TraceCall[] parsed = [.. calls.Select((call, i) => ParseCall(name, i, call))];
        Func<CancellationToken, Task<McpClient>> connect;
        if (url is not null)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? endpoint) || endpoint.Scheme is not ("https" or "http"))
            {
                throw new TraceSourceException($"Trace source \"{name}\" has a URL that is not an http or https address.");
            }

            Dictionary<string, string> headers = Strings(source, "headers", name, environment);
            connect = token => McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = endpoint, AdditionalHeaders = headers, Name = name }), Options, cancellationToken: token);
        }
        else
        {
            string[] args = source["args"] switch
            {
                null => [],
                JsonArray list when list.All(a => a is JsonValue v && v.TryGetValue(out string? _)) => [.. list.Select(a => Expand(a!.GetValue<string>(), name, environment))],
                _ => throw new TraceSourceException($"Trace source \"{name}\" has \"args\" that are not a list of texts."),
            };
            Dictionary<string, string?> env = Strings(source, "env", name, environment).ToDictionary(p => p.Key, p => (string?)p.Value, StringComparer.Ordinal);
            connect = token => McpClient.CreateAsync(
                new StdioClientTransport(new StdioClientTransportOptions { Command = command!, Arguments = args, EnvironmentVariables = env, Name = name, StandardErrorLines = line => log?.Invoke($"{name}: {line}") }),
                Options,
                cancellationToken: token);
        }

        return new TraceSource(name, parsed, connect, log);
    }

    private static McpClientOptions Options => new() { ClientInfo = new Implementation { Name = "dumpminer", Version = ToolInfo.Current.Version } };

    private static TraceCall ParseCall(string source, int index, JsonNode? node)
    {
        if (node is not JsonObject call || call["tool"] is not JsonValue toolValue || !toolValue.TryGetValue(out string? tool) || string.IsNullOrWhiteSpace(tool)
            || call.Any(p => p.Key is not ("tool" or "arguments")))
        {
            throw new TraceSourceException($"Call {index + 1} of trace source \"{source}\" must be {{\"tool\": \"<name>\", \"arguments\": {{...}}}}.");
        }

        JsonObject arguments = call["arguments"] switch
        {
            null => [],
            JsonObject given => given,
            _ => throw new TraceSourceException($"Call {index + 1} of trace source \"{source}\" has \"arguments\" that are not an object."),
        };
        foreach (string placeholder in PlaceholdersIn(arguments))
        {
            if (!Placeholders.Contains(placeholder, StringComparer.Ordinal))
            {
                throw new TraceSourceException($"Call {index + 1} of trace source \"{source}\" has {{{placeholder}}}; the placeholders are {string.Join(", ", Placeholders.Select(p => $"{{{p}}}"))}.");
            }
        }

        if (!PlaceholdersIn(arguments).Any())
        {
            throw new TraceSourceException($"Call {index + 1} of trace source \"{source}\" asks nothing about the trace: its arguments need {{traceId}}, {{spanId}} or a time.");
        }

        return new TraceCall(tool, (JsonObject)arguments.DeepClone());
    }

    private static IEnumerable<string> PlaceholdersIn(JsonNode? node) => node switch
    {
        JsonObject obj => obj.SelectMany(p => PlaceholdersIn(p.Value)),
        JsonArray array => array.SelectMany(PlaceholdersIn),
        JsonValue value when value.TryGetValue(out string? text) => Placeholder().Matches(text).Select(m => m.Groups[1].Value),
        _ => [],
    };

    private static string? Text(JsonObject source, string property, string name, Func<string, string?> environment) => source[property] switch
    {
        null => null,
        JsonValue value when value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) => Expand(text, name, environment),
        _ => throw new TraceSourceException($"Trace source \"{name}\" has a \"{property}\" that is not a text."),
    };

    private static Dictionary<string, string> Strings(JsonObject source, string property, string name, Func<string, string?> environment)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        switch (source[property])
        {
            case null:
                break;
            case JsonObject obj:
                foreach (var (key, value) in obj)
                {
                    values[key] = value is JsonValue v && v.TryGetValue(out string? text)
                        ? Expand(text, name, environment)
                        : throw new TraceSourceException($"Trace source \"{name}\" has a \"{property}\" value for \"{key}\" that is not a text.");
                }

                break;
            default:
                throw new TraceSourceException($"Trace source \"{name}\" has \"{property}\" that are not an object of texts.");
        }

        return values;
    }

    private static string Expand(string text, string name, Func<string, string?> environment) => Variable().Replace(text, match =>
        environment(match.Groups[1].Value) ?? throw new TraceSourceException($"Trace source \"{name}\" reads the environment variable {match.Groups[1].Value}, which is not set."));

    [GeneratedRegex(@"\{(\w+)\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"\$\{(\w+)\}")]
    private static partial Regex Variable();
}

/// <summary>The trace sources' settings could not be read.</summary>
/// <param name="message">What is wrong, for the user.</param>
public sealed class TraceSourceException(string message) : Exception(message);

/// <summary>What the dump shows about one trace, which is all that a source's calls may send.</summary>
/// <param name="TraceId">The W3C trace ID: 32 lowercase hexadecimal digits.</param>
/// <param name="SpanId">The span ID of the dump's activity in the trace, when a result showed one.</param>
/// <param name="Start">When that activity started, when a result showed it.</param>
internal sealed record TraceContext(string TraceId, string? SpanId, DateTimeOffset? Start);

/// <summary>One call that asks a source about a trace.</summary>
/// <param name="Tool">The source's tool.</param>
/// <param name="Arguments">Its arguments, with placeholders.</param>
internal sealed record TraceCall(string Tool, JsonObject Arguments);

/// <summary>One observability server, connected the first time it is asked.</summary>
internal sealed class TraceSource(string name, IReadOnlyList<TraceCall> calls, Func<CancellationToken, Task<McpClient>> connect, Action<string>? log) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private McpClient? _client;
    private HashSet<string>? _tools;
    private bool _unreachable;

    public string Name { get; } = name;

    public IReadOnlyList<TraceCall> Calls { get; } = calls;

    public async Task<JsonArray> QueryAsync(TraceContext trace, CancellationToken cancellationToken)
    {
        var results = new JsonArray();
        McpClient? client = await ConnectAsync(cancellationToken).ConfigureAwait(false);
        foreach (TraceCall call in Calls)
        {
            var entry = new JsonObject { ["tool"] = call.Tool };
            results.Add(entry);
            if (client is null)
            {
                entry["error"] = $"{Name} could not be reached.";
                continue;
            }

            if (!_tools!.Contains(call.Tool))
            {
                entry["error"] = $"{Name} has no tool {call.Tool}.";
                continue;
            }

            if (TraceSources.Fill(call.Arguments, trace) is not { } arguments)
            {
                entry["error"] = "Not asked: the dump does not show what this call needs, such as the time the trace's activity started.";
                continue;
            }

            entry["arguments"] = arguments.DeepClone();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TraceSources.CallTimeout);
            try
            {
                Dictionary<string, object?> values = arguments.ToDictionary(p => p.Key, p => p.Value is null ? null : (object)JsonSerializer.SerializeToElement(p.Value), StringComparer.Ordinal);
                CallToolResult result = await client.CallToolAsync(call.Tool, values, cancellationToken: timeout.Token).ConfigureAwait(false);
                if (result.IsError == true)
                {
                    entry["error"] = Cut(TextOf(result));
                }
                else
                {
                    entry["result"] = ResultOf(result);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                entry["error"] = string.Create(CultureInfo.InvariantCulture, $"{Name} did not answer within {TraceSources.CallTimeout.TotalMinutes} minutes.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log?.Invoke($"Trace source {Name}: {call.Tool} failed: {ex.Message}");
                entry["error"] = $"The call failed ({ex.GetType().Name}).";
            }
        }

        return results;
    }

    public async ValueTask DisposeAsync()
    {
        if (_client is not null)
        {
            await _client.DisposeAsync().ConfigureAwait(false);
        }

        _gate.Dispose();
    }

    private async Task<McpClient?> ConnectAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_client is not null || _unreachable)
            {
                return _client;
            }

            try
            {
                McpClient client = await connect(cancellationToken).ConfigureAwait(false);
                IList<McpClientTool> tools = await client.ListToolsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
                _tools = [.. tools.Select(t => t.Name)];
                foreach (TraceCall call in Calls.Where(c => !_tools.Contains(c.Tool)))
                {
                    log?.Invoke($"Trace source {Name} has no tool {call.Tool}; it has {string.Join(", ", _tools.Order(StringComparer.Ordinal))}.");
                }

                return _client = client;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _unreachable = true;
                log?.Invoke($"Trace source {Name} could not be reached: {ex.Message}");
                return null;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private static JsonNode? ResultOf(CallToolResult result)
    {
        if (result.StructuredContent is { } structured)
        {
            return JsonNode.Parse(structured.GetRawText());
        }

        string text = TextOf(result);
        if (text.TrimStart() is ['{' or '[', ..])
        {
            try
            {
                return JsonNode.Parse(text);
            }
            catch (JsonException)
            {
            }
        }

        return Cut(text);
    }

    private static string TextOf(CallToolResult result) => string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    private static string Cut(string text) => text.Length <= TraceSources.MaxTextLength
        ? text
        : string.Create(CultureInfo.InvariantCulture, $"{text[..TraceSources.MaxTextLength]} [{text.Length - TraceSources.MaxTextLength} more characters cut]");
}
