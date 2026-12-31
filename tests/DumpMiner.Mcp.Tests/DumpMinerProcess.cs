// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Text.Json;
using DumpMiner.Engine;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace DumpMiner.Tests.Mcp;

/// <summary>Starts the <c>dumpminer</c> executable that the build put next to the tests, as an agent or a host would.</summary>
internal static class DumpMinerProcess
{
    public static string Executable { get; } = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "dumpminer.exe" : "dumpminer");

    public static EngineLaunch Engine(params (string Name, string? Value)[] environment) =>
        new(Executable, ["engine"]) { Environment = environment.ToDictionary(e => e.Name, e => e.Value) };

    /// <summary>Starts <c>dumpminer mcp</c> with <paramref name="options"/> and connects a client to it.</summary>
    public static async Task<McpServerProcess> StartServerAsync(string[]? options = null, string? protocolVersion = null, IReadOnlyDictionary<string, string?>? environment = null)
    {
        var errors = new ConcurrentQueue<string>();
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "dumpminer",
            Command = Executable,
            Arguments = ["mcp", .. options ?? []],
            EnvironmentVariables = environment is null ? null : new Dictionary<string, string?>(environment),
            StandardErrorLines = errors.Enqueue,
        });

        // On a busy machine the server can take longer to start than the client waits for its versions before it asks for an older one.
        var clientOptions = new McpClientOptions { ProtocolVersion = protocolVersion, DiscoverProbeTimeout = Timeout.InfiniteTimeSpan };
        McpClient client = await McpClient.CreateAsync(transport, clientOptions, cancellationToken: TestContext.Current.CancellationToken);
        return new McpServerProcess(client, errors);
    }
}

/// <summary>A running <c>dumpminer mcp</c> and a client connected to it.</summary>
public sealed class McpServerProcess(McpClient client, ConcurrentQueue<string> errors) : IAsyncDisposable
{
    public McpClient Client { get; } = client;

    /// <summary>What the server wrote to standard error so far.</summary>
    public IReadOnlyCollection<string> Errors => errors;

    public async Task<CallToolResult> CallAsync(string tool, object? arguments = null)
    {
        Dictionary<string, object?>? values = arguments is null
            ? null
            : JsonSerializer.SerializeToElement(arguments, arguments.GetType(), Json.Options).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
        return await Client.CallToolAsync(tool, values, cancellationToken: TestContext.Current.CancellationToken);
    }

    /// <summary>Calls <paramref name="tool"/> and returns its document, failing with the error when the call failed.</summary>
    public async Task<JsonElement> CallOkAsync(string tool, object? arguments = null)
    {
        CallToolResult result = await CallAsync(tool, arguments);
        Assert.False(result.IsError == true, $"{tool} failed: {TextOf(result)}");
        return Assert.NotNull(result.StructuredContent);
    }

    /// <summary>Calls <paramref name="tool"/>, expects it to fail, and returns the error's code.</summary>
    public async Task<string> CallFailingAsync(string tool, object? arguments = null)
    {
        CallToolResult result = await CallAsync(tool, arguments);
        Assert.True(result.IsError, $"{tool} did not fail: {TextOf(result)}");
        return JsonElement.Parse(TextOf(result)).GetProperty("error").GetProperty("code").GetString()!;
    }

    public static string TextOf(CallToolResult result) => Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    public ValueTask DisposeAsync() => Client.DisposeAsync();
}

internal static class Json
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web);
}
