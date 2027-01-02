// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace DumpMiner.Corpus.Scenarios.ParcelTracking;

/// <summary>
/// A server that speaks HTTP/2 without TLS on the loopback interface: a gRPC service that finds parcels, and a plain
/// address that prints labels. A request for a held parcel is never answered, and a watched one sends an event and stays
/// open.
/// </summary>
internal sealed class TrackingServer
{
    public const string Held = "held";

    // What the held requests wait for, which the running server keeps.
    private readonly TaskCompletionSource _answers = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private int _held;

    private TrackingServer(Uri address) => Address = address;

    public Uri Address { get; private set; }

    public string Origin => Address.GetLeftPart(UriPartial.Authority);

    /// <summary>The requests that wait for an answer that never comes.</summary>
    public int HeldRequests => Volatile.Read(ref _held);

    public static TrackingServer Start()
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();

        // The scenario's standard output is the generator's channel.
        builder.Logging.Services.RemoveAll<ILoggerProvider>();
        builder.WebHost.UseKestrel(static kestrel => kestrel.Listen(IPAddress.Loopback, 0, static listen => listen.Protocols = HttpProtocols.Http2));
        WebApplication app = builder.Build();
        var server = new TrackingServer(new Uri("http://127.0.0.1/"));
        app.MapPost("/tracking.Parcels/Find", server.FindAsync);
        app.MapGet("/labels/{parcel}", static (string parcel) => $"label of {parcel}");
        app.MapGet("/watch/{parcel}", server.WatchAsync);
        app.StartAsync().GetAwaiter().GetResult();
        server.Address = new Uri(app.Urls.Single());
        return server;
    }

    private async Task FindAsync(HttpContext context)
    {
        byte[] request = await GrpcFrame.ReadAsync(context.Request.Body);
        if (Encoding.UTF8.GetString(request) == Held)
        {
            await HoldAsync();
        }

        context.Response.ContentType = "application/grpc";
        context.Response.DeclareTrailer("grpc-status");
        await context.Response.Body.WriteAsync(GrpcFrame.Of(Encoding.UTF8.GetBytes("in transit")));
        context.Response.AppendTrailer("grpc-status", "0");
    }

    private async Task WatchAsync(HttpContext context, string parcel)
    {
        context.Response.ContentType = "text/event-stream";
        await context.Response.WriteAsync($"data: {parcel} left the depot\n\n");
        await context.Response.Body.FlushAsync();
        await HoldAsync();
    }

    private Task HoldAsync()
    {
        Interlocked.Increment(ref _held);
        return _answers.Task;
    }
}

/// <summary>A message of the gRPC protocol: a byte that says whether it is compressed, its length, and its bytes.</summary>
internal static class GrpcFrame
{
    private const int HeaderBytes = 5;

    public static byte[] Of(byte[] message)
    {
        byte[] frame = new byte[HeaderBytes + message.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1), message.Length);
        message.CopyTo(frame, HeaderBytes);
        return frame;
    }

    public static async Task<byte[]> ReadAsync(Stream body)
    {
        using var frame = new MemoryStream();
        await body.CopyToAsync(frame);
        return frame.ToArray()[HeaderBytes..];
    }
}

/// <summary>The client of the parcel service, as the gRPC tools generate it from a contract.</summary>
internal sealed class ParcelsClient : ClientBase<ParcelsClient>
{
    private static readonly Marshaller<string> Text = Marshallers.Create(Encoding.UTF8.GetBytes, Encoding.UTF8.GetString);

    private static readonly Method<string, string> Find = new(MethodType.Unary, "tracking.Parcels", "Find", Text, Text);

    public ParcelsClient(ChannelBase channel)
        : base(channel)
    {
    }

    private ParcelsClient(ClientBaseConfiguration configuration)
        : base(configuration)
    {
    }

    public AsyncUnaryCall<string> FindAsync(string parcel) => CallInvoker.AsyncUnaryCall(Find, null, default, parcel);

    protected override ParcelsClient NewInstance(ClientBaseConfiguration configuration) => new(configuration);
}

/// <summary>Finds a parcel with a channel of its own each time, which nothing disposes.</summary>
internal sealed class TrackingDesk(Uri service)
{
    public async Task<string> WhereIsAsync(string parcel)
    {
        var client = new ParcelsClient(GrpcChannel.ForAddress(service));
        return await client.FindAsync(parcel).ConfigureAwait(false);
    }
}

/// <summary>Finds a parcel with a channel of its own each time, and disposes it, as an introduction to gRPC shows.</summary>
internal sealed class CustomsDesk(Uri service)
{
    public async Task<string> ClearAsync(string parcel)
    {
        using GrpcChannel channel = GrpcChannel.ForAddress(service);
        return $"{parcel}: {await new ParcelsClient(channel).FindAsync(parcel).ConfigureAwait(false)}";
    }
}

/// <summary>
/// Prints a label over HTTP/2 with a handler of its own, whose connections it opens itself, so the handler's settings
/// lead back to the printer and its client.
/// </summary>
internal sealed class LabelPrinter
{
    private readonly HttpClient _client;

    public LabelPrinter(Uri service) =>
        _client = new HttpClient(new SocketsHttpHandler { ConnectCallback = ConnectAsync })
        {
            BaseAddress = service,
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
        };

    public int Connections { get; private set; }

    public Task<string> PrintAsync(string parcel) => _client.GetStringAsync($"labels/{parcel}");

    public async Task<Stream> WatchAsync(string parcel) => await _client.GetStreamAsync($"watch/{parcel}").ConfigureAwait(false);

    private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        await socket.ConnectAsync(context.DnsEndPoint, cancellationToken).ConfigureAwait(false);
        Connections++;
        return new NetworkStream(socket, ownsSocket: true);
    }
}

/// <summary>The depots of a parcel carrier, each with a channel of its own, all to one service.</summary>
internal sealed class ParcelDepot(string name, Uri service)
{
    /// <summary>The depots, opened when the program starts.</summary>
    public static readonly List<ParcelDepot> All = [];

    private readonly GrpcChannel _channel = GrpcChannel.ForAddress(service);

    public string Name => name;

    public async Task<string> FindAsync(string parcel) => await new ParcelsClient(_channel).FindAsync(parcel).ConfigureAwait(false);
}
