// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DumpMiner.Tests.AI;

/// <summary>
/// A local HTTP server that speaks the Ollama and OpenAI chat APIs, answers with fixed text and records each request,
/// so a test can see the bytes a real provider would receive. It lists <see cref="Listed"/> as its models, and a
/// download adds the model to them.
/// </summary>
internal sealed class FakeModelServer : IAsyncDisposable
{
    private readonly WebApplication _app;

    private FakeModelServer(WebApplication app, Uri address)
    {
        _app = app;
        Address = address;
    }

    public Uri Address { get; }

    public ConcurrentQueue<(string Path, string? Authorization, JsonNode Body)> Requests { get; } = new();

    /// <summary>The models the server lists, with the capabilities Ollama names for each; null names none, as Ollama before 0.6.</summary>
    public List<(string Name, string[]? Capabilities)> Listed { get; } = [("fake-model", ["completion"])];

    /// <summary>The error a download ends with; null for a download that succeeds.</summary>
    public string? PullError { get; set; }

    /// <summary>Starts a server whose model answers <paramref name="answer"/>, or fails with <paramref name="status"/> when it is not 200.</summary>
    public static async Task<FakeModelServer> StartAsync(string answer, int status = StatusCodes.Status200OK)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        WebApplication app = builder.Build();
        FakeModelServer? server = null;

        app.MapPost("/api/chat", async (HttpContext context) =>
        {
            JsonNode body = await server!.Record(context);
            return status != StatusCodes.Status200OK
                ? Results.Json(new { error = "model 'x' not found" }, statusCode: status)
                : Results.Json(new
                {
                    model = body["model"]?.GetValue<string>(),
                    created_at = "2026-12-05T00:00:00Z",
                    message = new { role = "assistant", content = answer },
                    done = true,
                    done_reason = "stop",
                    prompt_eval_count = 120,
                    eval_count = 30,
                });
        });
        app.MapPost("/v1/chat/completions", async (HttpContext context) =>
        {
            JsonNode body = await server!.Record(context);
            // Like some real services, the error repeats the credentials it was given.
            return status != StatusCodes.Status200OK
                ? Results.Json(new { error = new { message = $"Rejected: {context.Request.Headers.Authorization}", type = "invalid_request_error" } }, statusCode: status)
                : Results.Json(new
                {
                    id = "chatcmpl-1",
                    @object = "chat.completion",
                    created = 1,
                    model = body["model"]?.GetValue<string>(),
                    choices = new[] { new { index = 0, message = new { role = "assistant", content = answer }, finish_reason = "stop" } },
                    usage = new { prompt_tokens = 120, completion_tokens = 30, total_tokens = 150 },
                });
        });

        app.MapGet("/v1/models", (HttpContext context) =>
        {
            server!.Requests.Enqueue((context.Request.Path, context.Request.Headers.Authorization.ToString() is { Length: > 0 } auth ? auth : null, new JsonObject()));
            return status != StatusCodes.Status200OK
                ? Results.Json(new { error = new { message = $"Rejected: {context.Request.Headers.Authorization}", type = "invalid_request_error" } }, statusCode: status)
                : Results.Json(new { @object = "list", data = server.Listed.Select(m => new { id = m.Name, @object = "model", created = 1, owned_by = "fake" }) });
        });
        app.MapGet("/api/tags", () => Results.Json(new
        {
            models = server!.Listed.Select(m => new { name = m.Name, model = m.Name, modified_at = "2026-12-05T00:00:00Z", size = 6_600_000_000L, digest = "abc" }),
        }));
        app.MapPost("/api/show", async (HttpContext context) =>
        {
            JsonNode body = await server!.Record(context);
            string? name = body["model"]?.GetValue<string>() ?? body["name"]?.GetValue<string>();
            (string Name, string[]? Capabilities) model = server.Listed.FirstOrDefault(m => m.Name == name);
            return model.Name is null
                ? Results.Json(new { error = $"model '{name}' not found" }, statusCode: StatusCodes.Status404NotFound)
                : Results.Json(new { modelfile = "", parameters = "", template = "", capabilities = model.Capabilities });
        });
        app.MapPost("/api/pull", async (HttpContext context) =>
        {
            JsonNode body = await server!.Record(context);
            context.Response.ContentType = "application/x-ndjson";
            string[] lines = server.PullError is { } error
                ? [JsonSerializer.Serialize(new { status = "pulling manifest" }), JsonSerializer.Serialize(new { error })]
                :
                [
                    JsonSerializer.Serialize(new { status = "pulling manifest" }),
                    JsonSerializer.Serialize(new { status = "pulling abc", digest = "sha256:abc", total = 1000, completed = 400 }),
                    JsonSerializer.Serialize(new { status = "pulling abc", digest = "sha256:abc", total = 1000, completed = 1000 }),
                    JsonSerializer.Serialize(new { status = "verifying sha256 digest" }),
                    JsonSerializer.Serialize(new { status = "success" }),
                ];
            foreach (string line in lines)
            {
                await context.Response.WriteAsync(line + "\n");
                await context.Response.Body.FlushAsync();
            }

            if (server.PullError is null)
            {
                server.Listed.Add((body["model"]!.GetValue<string>(), ["completion"]));
            }
        });

        await app.StartAsync();
        string address = app.Services.GetRequiredService<IServer>().Features.GetRequiredFeature<IServerAddressesFeature>().Addresses.Single();
        server = new FakeModelServer(app, new Uri(address));
        return server;
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    private async Task<JsonNode> Record(HttpContext context)
    {
        JsonNode body = (await JsonNode.ParseAsync(context.Request.Body))!;
        Requests.Enqueue((context.Request.Path, context.Request.Headers.Authorization.ToString() is { Length: > 0 } auth ? auth : null, body));
        return body;
    }
}
