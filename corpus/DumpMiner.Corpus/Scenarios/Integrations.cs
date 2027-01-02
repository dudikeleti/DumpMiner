// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Extensions.DependencyInjection;

namespace DumpMiner.Corpus.Scenarios.Integrations;

/// <summary>
/// A minimal HTTP/1.1 server on the loopback interface. It answers every request at once with a short JSON object,
/// after its body if it has a length, except requests under <see cref="HoldPath"/>, which it never answers, so the
/// clients that sent them stay in flight, requests under <see cref="SlowPath"/>, which it answers once released, and
/// requests under <see cref="StreamPath"/>, which get an event stream that never ends. As a proxy, it gets the whole
/// address in the request line, and answers it the same way. A silent server answers nothing, not even a TLS handshake
/// or a proxy's CONNECT, and a server can close its first connections at once, as a service that is down does.
/// </summary>
internal sealed class LoopbackHttpServer
{
    public const string HoldPath = "/hold/";

    public const string SlowPath = "/slow/";

    public const string StreamPath = "/stream/";

    // The servers run until the process ends.
    private static readonly List<LoopbackHttpServer> Servers = [];

    private readonly TcpListener _listener;
    private readonly string? _cookie;
    private readonly bool _silent;
    private readonly int _refused;
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _connections;
    private int _held;
    private int _waiting;
    private int _streaming;

    private LoopbackHttpServer(string? cookie, bool silent, int refused)
    {
        _cookie = cookie;
        _silent = silent;
        _refused = refused;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        Address = new Uri(string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{Port}/"));
        HeldAddress = new Uri(Address, HoldPath);
        SlowAddress = new Uri(Address, SlowPath);
    }

    public int Port { get; }

    /// <summary>The server's root, such as <c>http://127.0.0.1:41234/</c>.</summary>
    public Uri Address { get; }

    /// <summary>A path the server never answers under.</summary>
    public Uri HeldAddress { get; }

    /// <summary>A path the server answers under only once <see cref="Release"/> was called.</summary>
    public Uri SlowAddress { get; }

    /// <summary>The origin a connection pool to this server names: scheme, host and port.</summary>
    public string Origin => Address.GetLeftPart(UriPartial.Authority);

    public int Connections => Volatile.Read(ref _connections);

    public int Held => Volatile.Read(ref _held);

    /// <summary>The requests under <see cref="SlowPath"/> that wait for <see cref="Release"/>.</summary>
    public int Waiting => Volatile.Read(ref _waiting);

    /// <summary>The event streams the server sends.</summary>
    public int Streaming => Volatile.Read(ref _streaming);

    /// <summary>Starts a server; with <paramref name="cookie"/>, every answer sets that cookie, as a load balancer's affinity cookie.</summary>
    public static LoopbackHttpServer Start(string? cookie = null) => Start(cookie, silent: false, refused: 0);

    /// <summary>Starts a server that closes its first <paramref name="refused"/> connections at once, and sends nothing on the others.</summary>
    public static LoopbackHttpServer StartSilent(int refused = 0) => Start(cookie: null, silent: true, refused);

    /// <summary>Answers the requests under <see cref="SlowPath"/>, the waiting ones and the ones to come.</summary>
    public void Release() => _released.TrySetResult();

    /// <summary>The same port as <c>https://</c>, an origin of its own: requests to it wait for a TLS handshake that a silent server never answers.</summary>
    public Uri SecureAddress(string path) => new(string.Create(CultureInfo.InvariantCulture, $"https://127.0.0.1:{Port}/{path}"));

    private static LoopbackHttpServer Start(string? cookie, bool silent, int refused)
    {
        var server = new LoopbackHttpServer(cookie, silent, refused);
        lock (Servers)
        {
            Servers.Add(server);
        }

        _ = server.AcceptAsync();
        return server;
    }

    private async Task AcceptAsync()
    {
        while (true)
        {
            Socket socket;
            try
            {
                socket = await _listener.AcceptSocketAsync().ConfigureAwait(false);
            }
            catch (SocketException)
            {
                // A client that resets its connection before it is accepted fails the accept on some systems.
                continue;
            }

            if (Interlocked.Increment(ref _connections) <= _refused)
            {
                socket.Close();
                continue;
            }

            _ = ServeAsync(socket);
        }
    }

    // A client that goes away ends its connection; nothing else would observe the exception.
    private async Task ServeAsync(Socket socket)
    {
        try
        {
            using var stream = new NetworkStream(socket, ownsSocket: true);
            var buffer = new byte[4096];
            if (_silent)
            {
                await DrainAsync(stream, buffer).ConfigureAwait(false);
                return;
            }

            var request = new StringBuilder();
            while (true)
            {
                int read = await stream.ReadAsync(buffer).ConfigureAwait(false);
                if (read == 0)
                {
                    return;
                }

                request.Append(Encoding.ASCII.GetString(buffer, 0, read));
                int end = request.ToString().IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (end < 0)
                {
                    continue;
                }

                string target = request.ToString().Split(' ')[1];
                if (target.Contains(HoldPath, StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref _held);
                    await DrainAsync(stream, buffer).ConfigureAwait(false);
                    return;
                }

                // A request to answer has no body or one of a known length.
                int length = ContentLength(request.ToString(0, end));
                while (request.Length < end + 4 + length)
                {
                    read = await stream.ReadAsync(buffer).ConfigureAwait(false);
                    if (read == 0)
                    {
                        return;
                    }

                    request.Append(Encoding.ASCII.GetString(buffer, 0, read));
                }

                request.Remove(0, end + 4 + length);
                if (target.Contains(StreamPath, StringComparison.Ordinal))
                {
                    // The headers and a first event, in a chunk of 12 bytes.
                    await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nTransfer-Encoding: chunked\r\n\r\nc\r\ndata: open\n\n\r\n"u8.ToArray()).ConfigureAwait(false);
                    Interlocked.Increment(ref _streaming);
                    await DrainAsync(stream, buffer).ConfigureAwait(false);
                    return;
                }

                if (target.Contains(SlowPath, StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref _waiting);
                    await _released.Task.ConfigureAwait(false);
                }

                // The clients' paths need no escaping in JSON.
                string body = string.Create(CultureInfo.InvariantCulture, $"{{\"path\":\"{target}\",\"value\":42.00}}");
                string cookie = _cookie is null ? string.Empty : $"Set-Cookie: {_cookie}; Path=/\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(
                    string.Create(CultureInfo.InvariantCulture, $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\n{cookie}\r\n{body}"))).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException)
        {
        }
    }

    private static int ContentLength(string headers) =>
        headers.Split("\r\n").FirstOrDefault(static h => h.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) is { } header
            ? int.Parse(header["Content-Length:".Length..], CultureInfo.InvariantCulture)
            : 0;

    // Reads until the client goes away, without answering.
    private static async Task DrainAsync(NetworkStream stream, byte[] buffer)
    {
        while (await stream.ReadAsync(buffer).ConfigureAwait(false) > 0)
        {
        }
    }
}

/// <summary>
/// Stock levels from a warehouse service over plain HTTP, read with .NET's JSON extension, whose own async method holds the
/// client too. The defect: a new StockClient, with an HttpClient of its own, for each request, and never disposed.
/// </summary>
internal sealed class StockClient(Uri service)
{
    private readonly HttpClient _client = new() { Timeout = Timeout.InfiniteTimeSpan };

    public async Task<StockLevel?> GetLevelAsync(string sku) =>
        await _client.GetFromJsonAsync<StockLevel>(new Uri(service, $"levels/{sku}")).ConfigureAwait(false);
}

internal sealed record StockLevel(string Path, decimal Value);

/// <summary>
/// Reports sales to a service over plain HTTP. RecordAsync is not async: it returns the task of its HttpClient's request,
/// whose own async methods hold the client. The defect: a new SalesClient, with an HttpClient of its own, for each sale.
/// </summary>
internal sealed class SalesClient(Uri service)
{
    private readonly HttpClient _client = new() { Timeout = Timeout.InfiniteTimeSpan };

    public Task RecordAsync(string sku) => _client.GetStringAsync(new Uri(service, $"sold/{sku}"));

    public static async Task SellAsync(Uri service, string sku) => await new SalesClient(service).RecordAsync(sku).ConfigureAwait(false);
}

/// <summary>Quotes from a market-data service. The defect: a new HttpClient, so a new handler, for each request.</summary>
internal static class MarketDataClient
{
    public static async Task<string> GetQuoteAsync(Uri service, string symbol)
    {
        using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        return await client.GetStringAsync(new Uri(service, $"quotes/{symbol}")).ConfigureAwait(false);
    }
}

/// <summary>
/// Posts entries to the ledger service. The defect: a new HttpClient for each entry, never disposed. Its idle connection
/// stays open until the pool's idle timeout, a minute, closes it, and the pool checks it every quarter of that with a read
/// that keeps the pool live after the program dropped the client.
/// </summary>
internal static class LedgerClient
{
    /// <summary>How often a pool checks its idle connections: a quarter of the default idle timeout of a minute.</summary>
    public static TimeSpan CheckPeriod { get; } = TimeSpan.FromSeconds(15);

    public static async Task<string> PostEntryAsync(Uri service, string entry)
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        return await client.GetStringAsync(new Uri(service, $"entries/{entry}")).ConfigureAwait(false);
    }
}

/// <summary>
/// The audit service: a new HttpClient for each event, over a new SocketsHttpHandler set up as the guidance for a
/// shared handler says, and never disposed. An event's details are streamed to the service as they become known.
/// </summary>
internal static class AuditClient
{
    public static async Task<string> SendEventAsync(Uri service, string auditEvent, Task<string> details)
    {
        var client = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) }) { Timeout = Timeout.InfiniteTimeSpan };
        using HttpResponseMessage response = await client.PostAsync(new Uri(service, $"events/{auditEvent}"), new EventContent(auditEvent, details)).ConfigureAwait(false);
        return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
    }

    /// <summary>An event's name at once, then its details once they are known; their length only when they already are.</summary>
    private sealed class EventContent(string auditEvent, Task<string> details) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync(Encoding.UTF8.GetBytes($"{auditEvent}\n")).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
            await stream.WriteAsync(Encoding.UTF8.GetBytes(await details.ConfigureAwait(false))).ConfigureAwait(false);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = details.IsCompletedSuccessfully ? Encoding.UTF8.GetByteCount($"{auditEvent}\n") + Encoding.UTF8.GetByteCount(details.Result) : 0;
            return details.IsCompletedSuccessfully;
        }
    }
}

/// <summary>The market-data service's price history: one handler that every request shares, with a light HttpClient over it for each request.</summary>
internal static class QuoteHistoryClient
{
    private static readonly SocketsHttpHandler Handler = new() { PooledConnectionLifetime = TimeSpan.FromMinutes(5) };

    public static async Task<string> GetHistoryAsync(Uri service, string symbol)
    {
        using var client = new HttpClient(Handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        return await client.GetStringAsync(new Uri(service, $"history/{symbol}")).ConfigureAwait(false);
    }
}

/// <summary>
/// Exchange rates from an intranet service, through the company's proxy, whose address carries the proxy's own user
/// and password. The service wants the program's service account and client certificate. The defect: a new handler
/// for each request, although every handler connects the same way.
/// </summary>
internal static class RatesClient
{
    public const string ServiceAccount = "svc-rates";

    // As a vault would hand it out; the corpus has no real secret.
    private static readonly string Password = Guid.NewGuid().ToString();

    /// <summary>The service's certificate, loaded once.</summary>
    public static X509Certificate2? Certificate { get; set; }

    /// <summary>The proxy, with its user and password in the address, as <c>HTTP_PROXY</c> often has them.</summary>
    public static Uri? Proxy { get; set; }

    public static async Task<string> GetRatesAsync(Uri service, string currency)
    {
        using var client = new HttpClient(new ServiceAccountHandler()) { Timeout = Timeout.InfiniteTimeSpan };
        return await client.GetStringAsync(new Uri(service, $"rates/{currency}")).ConfigureAwait(false);
    }

    /// <summary>A handler of the program's own, which connects as the service account.</summary>
    private sealed class ServiceAccountHandler : HttpClientHandler
    {
        public ServiceAccountHandler()
        {
            Credentials = new NetworkCredential(ServiceAccount, Password, "CORP");
            ClientCertificates.Add(Certificate!);
            Proxy = new WebProxy(RatesClient.Proxy);
        }
    }
}

/// <summary>
/// Charges through a payment service over HTTPS, with a handler that picks a client certificate from the user's store if
/// the service asks for one. The defect: a new HttpClient for each charge.
/// </summary>
internal static class PaymentsClient
{
    /// <summary>Charges, or returns null when the service cannot be reached, for a later retry.</summary>
    public static async Task<string?> ChargeAsync(Uri charge)
    {
        using var client = new HttpClient(new HttpClientHandler { ClientCertificateOptions = ClientCertificateOption.Automatic }) { Timeout = Timeout.InfiniteTimeSpan };
        try
        {
            return await client.GetStringAsync(charge).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }
}

/// <summary>The catalog service's client: one HttpClient that every request shares.</summary>
internal static class CatalogClient
{
    private static readonly HttpClient Client = new() { Timeout = Timeout.InfiniteTimeSpan };

    public static async Task<string> GetProductAsync(Uri service, string sku) =>
        await Client.GetStringAsync(new Uri(service, $"products/{sku}")).ConfigureAwait(false);
}

/// <summary>The inventory service's client: one handler that every request shares, with a light HttpClient over it for each request.</summary>
internal static class InventoryClient
{
    private static readonly SocketsHttpHandler Handler = new() { PooledConnectionLifetime = TimeSpan.FromMinutes(5) };

    public static async Task<string> GetStockAsync(Uri service, string sku)
    {
        using var client = new HttpClient(Handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        return await client.GetStringAsync(new Uri(service, $"stock/{sku}")).ConfigureAwait(false);
    }
}

/// <summary>
/// Notifies subscribers over HTTPS through the company's proxy, with a new HttpClient for each notification: each
/// subscriber is a different origin, so no two notifications could share a connection anyway. Each handler tunnels
/// through the proxy: a pool for the subscriber, and one that sends the proxy CONNECT.
/// </summary>
internal static class WebhookSender
{
    /// <summary>Notifies a subscriber; false when it cannot be reached, for a later retry.</summary>
    public static async Task<bool> NotifyAsync(Uri subscriber, Uri proxy)
    {
        using var client = new HttpClient(new HttpClientHandler { Proxy = new WebProxy(proxy) });
        try
        {
            _ = await client.GetStringAsync(subscriber).ConfigureAwait(false);
            return true;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }
}

/// <summary>
/// Invoices from the billing service over HTTPS for a tenant, with a new handler for each request that connects as the
/// tenant: with its own credentials, client certificate, certificate context or certificate selection. Requests of one
/// tenant must not reuse connections that another tenant authenticated, so handlers of different tenants are kept apart.
/// </summary>
internal static class TenantBilling
{
    /// <summary>The tenant's invoices, or null when the service cannot be reached, for a later retry.</summary>
    public static async Task<string?> GetInvoicesAsync(Uri service, SocketsHttpHandler tenant)
    {
        using var client = new HttpClient(tenant);
        try
        {
            return await client.GetStringAsync(new Uri(service, "invoices")).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    public static SocketsHttpHandler WithCredentials(string tenant) =>
        new() { Credentials = new NetworkCredential(tenant, Guid.NewGuid().ToString(), "TENANTS") };

    public static SocketsHttpHandler WithCertificate(X509Certificate2 certificate) =>
        new() { SslOptions = new SslClientAuthenticationOptions { ClientCertificates = [certificate] } };

    public static SocketsHttpHandler WithCertificateContext(X509Certificate2 certificate) =>
        new() { SslOptions = new SslClientAuthenticationOptions { ClientCertificateContext = SslStreamCertificateContext.Create(certificate, null, offline: true) } };

    /// <summary>A tenant whose certificate is picked when the server asks for one.</summary>
    public static SocketsHttpHandler WithCertificateSelection(string tenant) =>
        new()
        {
            SslOptions = new SslClientAuthenticationOptions
            {
                // Null when the tenant has no certificate: SslStream then sends none.
                LocalCertificateSelectionCallback = (_, _, certificates, _, _) => certificates.Cast<X509Certificate>().FirstOrDefault(c => c.Subject.Contains(tenant, StringComparison.Ordinal))!,
            },
        };

    /// <summary>A self-signed certificate, as a test of the service would make one.</summary>
    public static X509Certificate2 Certificate(string subject)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={subject}", key, HashAlgorithmName.SHA256);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    }
}

#pragma warning disable CS0649 // The fields that stay zero.

/// <summary>The fields of a connection pool of .NET 6 to 8, which the corpus's runtimes lay out in another way.</summary>
internal sealed class EarlierPool(string use, int connections = 0, int idle = 0, object? http3 = null)
{
    public readonly string Use = use;
    public readonly List<object> _availableHttp11Connections = [.. Enumerable.Range(0, idle).Select(static _ => new object())];
    public readonly int _associatedHttp11ConnectionCount = connections;
    public readonly int _pendingHttp11ConnectionCount;
    public readonly int _associatedHttp2ConnectionCount;
    public readonly bool _pendingHttp2Connection;
    public readonly object? _http3Connection = http3;
}

/// <summary>The fields of a handler's settings on .NET 6 and 7, whose TLS options have no certificate context.</summary>
internal sealed class EarlierSettings(X509Certificate2 certificate)
{
    public readonly X509Certificate2 Certificate = certificate;
    public readonly ICredentials? _credentials;
    public readonly EarlierSslOptions _sslOptions = EarlierSslOptions.With(certificate);
}

#pragma warning restore CS0649

internal sealed class EarlierSslOptions
{
    public LocalCertificateSelectionCallback? LocalCertificateSelectionCallback { get; init; }

    public X509CertificateCollection? ClientCertificates { get; init; }

    public static EarlierSslOptions With(X509Certificate2 certificate) => new() { ClientCertificates = new X509CertificateCollection((X509Certificate[])[certificate]) };
}

/// <summary>Uploads a report to the billing service, with a new HttpClient each time: the defect, but done only a few times.</summary>
internal static class ReportUploader
{
    /// <summary>Uploads a report; false when the service cannot be reached, for a later retry.</summary>
    public static async Task<bool> UploadAsync(Uri service, string report)
    {
        using var client = new HttpClient();
        try
        {
            _ = await client.GetStringAsync(new Uri(service, $"reports/{report}")).ConfigureAwait(false);
            return true;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }
}

/// <summary>
/// The shipping service's client, which replaces its handler now and then and disposes the old one once no request
/// uses it, as IHttpClientFactory does every two minutes.
/// </summary>
internal static class ShippingClient
{
    // The clients replaced, until they are disposed.
    private static readonly List<HttpClient> Expired = [];

    public static HttpClient Current { get; private set; } = new();

    public static void Rotate()
    {
        Expired.Add(Current);
        Current = new HttpClient();
    }

    public static void DisposeExpired()
    {
        foreach (HttpClient client in Expired)
        {
            client.Dispose();
        }

        Expired.Clear();
    }

    public static Task<string> GetRateAsync(Uri service, string parcel) => Current.GetStringAsync(new Uri(service, $"rates/{parcel}"));
}

/// <summary>
/// The API gateway's named clients, which IHttpClientFactory makes: each name has a handler that the factory shares,
/// and replaces when its lifetime, one second here, ends.
/// </summary>
internal static class GatewayClients
{
    // The handlers the factory made for each name.
    private static readonly Dictionary<string, int> Made = [];

    private static int s_disposed;

    /// <summary>The factory, as a host's service provider keeps it.</summary>
    public static IHttpClientFactory? Factory { get; private set; }

    /// <summary>How many of the factory's handlers it disposed.</summary>
    public static int Disposed => Volatile.Read(ref s_disposed);

    /// <summary>Registers <paramref name="count"/> named clients to <paramref name="gateway"/>.</summary>
    public static IReadOnlyList<string> Register(Uri gateway, int count)
    {
        var services = new ServiceCollection();
        List<string> names = [];
        for (int i = 0; i < count; i++)
        {
            string name = string.Create(CultureInfo.InvariantCulture, $"gateway-{i:D2}");
            names.Add(name);
            Made[name] = 0;
            services.AddHttpClient(name, client => client.BaseAddress = gateway)
                .ConfigurePrimaryHttpMessageHandler(() =>
                {
                    lock (Made)
                    {
                        Made[name]++;
                    }

                    return new SocketsHttpHandler();
                })
                .AddHttpMessageHandler(static () => new DisposalCounter())
                .SetHandlerLifetime(TimeSpan.FromSeconds(1));
        }

        Factory = services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>();
        return names;
    }

    public static Task<string> GetStatusAsync(string name) => Factory!.CreateClient(name).GetStringAsync(new Uri("status", UriKind.Relative));

    public static int MadeFor(string name)
    {
        lock (Made)
        {
            return Made[name];
        }
    }

    private sealed class DisposalCounter : DelegatingHandler
    {
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                Interlocked.Increment(ref s_disposed);
            }
        }
    }
}

/// <summary>The routes of a reverse proxy: one handler per cluster, made at startup, all to the same load balancer.</summary>
internal sealed class ClusterRoute
{
    /// <summary>The routes, made at startup.</summary>
    public static readonly List<ClusterRoute> Routes = [];

    private readonly HttpMessageInvoker _invoker = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) });
    private readonly string _cluster;

    public ClusterRoute(string cluster)
    {
        _cluster = cluster;
        Ready = StartAsync(_invoker);
    }

    /// <summary>The route's invoker, once the route has started; the proxy waits for it before it forwards.</summary>
    public Task<HttpMessageInvoker> Ready { get; }

    public async Task<string> ForwardAsync(Uri balancer)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(balancer, _cluster));
        using HttpResponseMessage response = await _invoker.SendAsync(request, CancellationToken.None).ConfigureAwait(false);
        return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
    }

    // Starting takes nothing here but a turn on the thread pool.
    private static async Task<HttpMessageInvoker> StartAsync(HttpMessageInvoker invoker)
    {
        await Task.Yield();
        return invoker;
    }
}

/// <summary>
/// A dashboard's price streams: a new HttpClient for each instrument's event stream, which the dashboard keeps open to
/// read, then drops the client. Each stream keeps its connection busy, so a shared handler would need one connection
/// for each stream too.
/// </summary>
internal static class PriceStreams
{
    // The open streams, which the dashboard reads events from.
    private static readonly List<Stream> Open = [];

    public static async Task SubscribeAsync(Uri service, string instrument)
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        HttpResponseMessage response = await client.GetAsync(new Uri(service, $"stream/{instrument}"), HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        Stream events = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        lock (Open)
        {
            Open.Add(events);
        }
    }
}

/// <summary>Live feeds over WebSocket with the session's cookies, which give each connection a handler of its own.</summary>
internal static class FeedSockets
{
    /// <summary>Connects to a feed; false when it cannot be reached, for a later retry.</summary>
    public static async Task<bool> TryConnectAsync(Uri feed, CookieContainer session)
    {
        using var socket = new ClientWebSocket();
        socket.Options.Cookies = session;
        try
        {
            await socket.ConnectAsync(feed, CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        catch (WebSocketException)
        {
            return false;
        }
    }
}
