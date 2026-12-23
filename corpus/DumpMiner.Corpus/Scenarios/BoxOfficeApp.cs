// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DumpMiner.Corpus.Scenarios.BoxOffice;

/// <summary>What the box office itself knows of a request that it has not answered in full.</summary>
/// <param name="Method">The request's method, as the client sent it.</param>
/// <param name="Path">Its path.</param>
/// <param name="Query">Its query string, with the question mark; empty for none.</param>
/// <param name="Endpoint">The display name of the endpoint that routing chose; null when no route has the path.</param>
/// <param name="ClientGone">Cancelled once the client has gone.</param>
internal sealed record ServedRequest(string Method, string Path, string Query, string? Endpoint, CancellationToken ClientGone)
{
    /// <summary>Whether a part of the answer was sent.</summary>
    public bool Streams { get; set; }
}

/// <summary>
/// The box office of a theatre, a minimal API on Kestrel: it asks the seating plan, which does not answer, takes orders
/// whose clients send them slowly, and streams price updates.
/// </summary>
internal sealed class BoxOfficeApp
{
    private readonly ConcurrentDictionary<ServedRequest, bool> _serving = new(ReferenceEqualityComparer.Instance);

    // The seating plan never answers.
    private readonly TaskCompletionSource<int> _seatingPlan = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _answered;

    private BoxOfficeApp()
    {
    }

    /// <summary>The requests that are not answered in full.</summary>
    public ServedRequest[] Serving => [.. _serving.Keys];

    /// <summary>How many requests were answered in full.</summary>
    public int Answered => Volatile.Read(ref _answered);

    /// <summary>Where the app takes HTTP/1.1 requests.</summary>
    public Uri Address { get; private set; } = null!;

    /// <summary>Where the app takes HTTP/2 requests, without TLS.</summary>
    public Uri Http2Address { get; private set; } = null!;

    public static BoxOfficeApp Start()
    {
        var office = new BoxOfficeApp();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });

        // The scenario's standard output is the generator's channel.
        builder.Logging.Services.RemoveAll<ILoggerProvider>();
        builder.WebHost.UseKestrel(static kestrel =>
        {
            kestrel.Listen(IPAddress.Loopback, 0, static listen => listen.Protocols = HttpProtocols.Http1);
            kestrel.Listen(IPAddress.Loopback, 0, static listen => listen.Protocols = HttpProtocols.Http2);

            // The clients that send slowly and the connections that ask for nothing stay as they are until the dump.
            kestrel.Limits.MinRequestBodyDataRate = null;
            kestrel.Limits.KeepAliveTimeout = TimeSpan.FromHours(1);
            kestrel.Limits.RequestHeadersTimeout = TimeSpan.FromHours(1);
        });

        WebApplication app = builder.Build();
        app.Use(office.CountAsync);
        app.MapGet("/health", static () => "Healthy");
        app.MapGet("/events/{id:int}/seats", office.GetSeatsAsync);
        app.MapGet("/events/{id:int}/prices", StreamPricesAsync);
        app.MapPost("/orders", TakeOrderAsync);
        app.MapMethods("/cache", ["PURGE"], office.PurgeAsync);

        var started = new ManualResetEventSlim();
        app.Lifetime.ApplicationStarted.Register(started.Set);
        ScenarioContext.StartThread("BoxOffice", app.Run);
        if (!started.Wait(TimeSpan.FromSeconds(100)))
        {
            throw new TimeoutException("The box office did not start within 100 s.");
        }

        Uri[] addresses = [.. app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Select(static a => new Uri(a + "/"))];
        (office.Address, office.Http2Address) = (addresses[0], addresses[1]);
        return office;
    }

    // Runs around every request, after routing chose its endpoint.
    private async Task CountAsync(HttpContext context, RequestDelegate next)
    {
        HttpRequest request = context.Request;
        var served = new ServedRequest(request.Method, request.Path.Value!, request.QueryString.Value ?? string.Empty, context.GetEndpoint()?.DisplayName, context.RequestAborted);
        context.Items[typeof(ServedRequest)] = served;
        _serving.TryAdd(served, true);
        try
        {
            // An older part of the site that no route has.
            if (served.Path.StartsWith("/archive", StringComparison.Ordinal))
            {
                await _seatingPlan.Task.ConfigureAwait(false);
            }

            await next(context).ConfigureAwait(false);
        }
        finally
        {
            _serving.TryRemove(served, out _);
            Interlocked.Increment(ref _answered);
        }
    }

    private async Task<int> GetSeatsAsync(int id) => id + await _seatingPlan.Task.ConfigureAwait(false);

    private async Task PurgeAsync() => await _seatingPlan.Task.ConfigureAwait(false);

    private static async Task<long> TakeOrderAsync(HttpRequest request)
    {
        long read = 0;
        while (true)
        {
            System.IO.Pipelines.ReadResult result = await request.BodyReader.ReadAsync(request.HttpContext.RequestAborted).ConfigureAwait(false);
            read += result.Buffer.Length;
            request.BodyReader.AdvanceTo(result.Buffer.End);
            if (result.IsCompleted)
            {
                return read;
            }
        }
    }

    private static async Task StreamPricesAsync(int id, HttpContext context)
    {
        context.Response.ContentType = "text/event-stream";
        await context.Response.WriteAsync($"data: {id}\n\n", context.RequestAborted).ConfigureAwait(false);
        await context.Response.Body.FlushAsync(context.RequestAborted).ConfigureAwait(false);
        ((ServedRequest)context.Items[typeof(ServedRequest)]!).Streams = true;

        // No other price comes.
        await Task.Delay(Timeout.Infinite, context.RequestAborted).ConfigureAwait(false);
    }
}
