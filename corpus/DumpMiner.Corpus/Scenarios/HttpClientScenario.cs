// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Integrations;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Requests that each make an HttpClient handler of their own and drop it, and a trap of handlers that are shared, kept apart on purpose, or dropped for another reason.</summary>
internal sealed class HttpClientScenario : Scenario
{
    private const int AnsweredQuotes = 40;
    private const int HeldQuotes = 5;
    private const int AnsweredEntries = 25;
    private const int HeldEntries = 5;
    private const int AnsweredEvents = 15;
    private const int LongEvents = 10;
    private const int HeldEvents = 5;
    private const int HeldHistory = 5;
    private const int AnsweredRates = 25;
    private const int HeldRates = 25;
    private const int FailedCharges = 25;
    private const int HeldCharges = 5;
    private const int QuoteRoutes = 3;
    private const int AnsweredLevels = 25;
    private const int HeldLevels = 5;
    private const int AnsweredSales = 25;
    private const int HeldSales = 5;
    private const string ProxyUser = "svc-proxy";
    private const int SharedAnswered = 40;
    private const int SharedHeld = 30;
    private const int Rotations = 30;
    private const int GatewayNames = 25;
    private const int Clusters = 25;
    private const int Webhooks = 25;
    private const int Streams = 25;
    private const int Sockets = 25;
    private const int TenantsWithCredentials = 25;
    private const int TenantsWithCertificates = 10;
    private const int TenantsWithContexts = 5;
    private const int TenantsWithSelection = 10;
    private const int Tenants = TenantsWithCredentials + TenantsWithCertificates + TenantsWithContexts + TenantsWithSelection;
    private const int Uploads = 19;

    /// <summary>The requests still waiting for their servers, kept as a server keeps the requests it serves.</summary>
    private static readonly List<Task> InFlight = [];

    /// <summary>The details of the audit events still being sent, which never become known.</summary>
    private static readonly TaskCompletionSource<string> PendingDetails = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static readonly List<object> EarlierLayouts = [];

    private readonly Mode _mode;

    private HttpClientScenario(string name, string title, string description, Mode mode)
    {
        Name = name;
        Title = title;
        Description = description;
        _mode = mode;
    }

    private enum Mode
    {
        PerRequest,
        PlainHttp,
        Shared,
    }

    public static HttpClientScenario PerRequest { get; } = new(
        "http-client-per-request",
        "Each request makes an HttpClient handler of its own and drops it",
        "MarketDataClient.GetQuoteAsync makes a new HttpClient for each request and disposes it after: 40 requests " +
        "completed, so their 40 handlers were dropped, and 5 more requests wait for the service, which sets an " +
        "affinity cookie, as a load balancer does. QuoteHistoryClient.GetHistoryAsync shares one handler across its " +
        "requests to the same service, and 5 of them wait too, as do 3 routes of a reverse proxy, each with a handler " +
        "of its own, which the completed task that started the route returns too. LedgerClient.PostEntryAsync makes a " +
        "new HttpClient for each entry and never disposes it, and AuditClient.SendEventAsync a new SocketsHttpHandler " +
        "for each event, set up as a shared handler should be. 25 entries and 15 events were sent more than 15 " +
        "seconds before two full garbage collections, so each pool had started to check its idle connection, which " +
        "keeps the pool live. The collections promoted the ledger's dropped handlers, which HttpClientHandler's own " +
        "certificate callback leads back to from the pool, to generation 2, and freed the events' handlers. 10 more " +
        "events waited for the service through the collections, which promoted their handlers to generation 2, and " +
        "completed more than 10 seconds before the dump, so their handlers stay, dead, in generation 2, and their " +
        "pools check their connections too. 5 more entries and 5 more events wait, the events' content still " +
        "streaming details that never come. RatesClient.GetRatesAsync makes a new handler of the program's own for " +
        "each request, which connects as the program's service account, with new credentials of the same user and the " +
        "service's client certificate, through the company's proxy, whose address carries the proxy's user and " +
        "password: 25 requests completed and 25 wait. PaymentsClient.ChargeAsync makes a new HttpClient for each " +
        "charge over HTTPS, with a handler that picks a client certificate from the user's store if asked: 25 charges " +
        "failed, since the service refused their connections, and 5 wait for its TLS handshake. No garbage collection " +
        "ran after the two, so the handlers dropped since wait for one, each with a connection pool that no other " +
        "request reused: each origin should have one handler, shared.",
        Mode.PerRequest);

    public static HttpClientScenario PlainHttp { get; } = new(
        "http-client-per-request-plain",
        "A service that speaks only plain HTTP makes an HttpClient handler for each request",
        "StockClient.GetLevelAsync, on a new StockClient for each request, with an HttpClient of its own that is " +
        "never disposed, reads the warehouse's stock levels over plain HTTP with GetFromJsonAsync: 25 requests " +
        "completed, so their 25 handlers were dropped, and 5 more wait, each in an async method of .NET's that holds " +
        "the client too. SalesClient.SellAsync makes a new SalesClient for each sale, never disposed either, and awaits its " +
        "RecordAsync, which is not async: it returns the task of HttpClient.GetStringAsync. 25 sales were recorded and 5 " +
        "wait for the service. The process never uses a certificate, so the runtime never loaded the type of a handler's " +
        "client certificates, and the dump cannot type that field. No garbage collection ran, so the dropped handlers " +
        "wait for one: each service should have one handler, shared.",
        Mode.PlainHttp);

    public static HttpClientScenario Shared { get; } = new(
        "http-clients-shared",
        "Trap: many HttpClient handlers, in use, kept apart on purpose, or dropped for a reason other than per-use creation",
        "ShippingClient replaced its handler 30 times, and disposed the old ones after they lived through two garbage " +
        "collections. 25 named clients of IHttpClientFactory got a second handler after their one-second lifetime, " +
        "which ended too, so the factory rotated all 50 out; it disposed the first 25 once a collection freed their " +
        "clients, and keeps the others until theirs are freed. 25 ClusterRoutes, made as a reverse proxy makes one " +
        "handler per cluster, forward to one load balancer and stay in use. CatalogClient shares one HttpClient " +
        "across 70 requests, and InventoryClient one handler across 70 light HttpClients; 30 requests of each wait. " +
        "PriceStreams makes a new HttpClient for each of 25 instruments' event streams, keeps the streams open to " +
        "read, and drops the clients: each stream's connection still serves its response. WebhookSender makes a new " +
        "HttpClient for each of 25 subscribers over HTTPS, through a proxy that refuses the tunnels: each subscriber " +
        "is an origin of its own, and only the proxy's CONNECT pools share an origin. 25 ClientWebSockets with the " +
        "session's cookies each made a handler that never reuses a connection, and failed to connect. TenantBilling " +
        "makes a new handler for each of 50 tenants' requests to the billing service over HTTPS, each connecting as " +
        "its tenant, with credentials, a client certificate, a certificate context or a certificate selection of its " +
        "own, and ReportUploader a new HttpClient for each of 19 uploads there, fewer than a finding needs; the " +
        "service is down and refuses them all. No origin has 20 dropped handlers that connect the same way and could " +
        "have shared connections, so an http-client-misuse finding is a false positive. A list also keeps objects " +
        "with the fields of the connection pools of .NET 6 to 8 and of the handler settings of .NET 6 and 7.",
        Mode.Shared);

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override bool HasAsyncMethods => true;

    public override string Problem => _mode == Mode.Shared ? "none" : "http-client-misuse";

    public override IReadOnlyList<string> TrapFor => Problem == "none" ? ["http-client-misuse"] : [];

    // No garbage collection may free the dropped handlers before the dump, other than the scenario's own.
    public override IReadOnlyDictionary<string, string> ProcessEnvironment { get; } = new Dictionary<string, string>
    {
        ["DOTNET_GCgen0size"] = "0x10000000",
    };

    // One finding per origin, named by the method whose running calls hold handlers of their own.
    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
    [
        .. facts.Select(static fact => fact.Key)
            .Where(static key => key.EndsWith("Method", StringComparison.Ordinal))
            .Select(key => new ExpectedFinding(Problem, [Subject.Type("System.Net.Http.HttpClient"), Subject.Method(facts[key]!.GetValue<string>())])),
    ];

    public override JsonObject Arrange(ScenarioContext context)
    {
        // Loopback requests must not go to a proxy that the machine's environment names.
        HttpClient.DefaultProxy = new WebProxy();
        return _mode switch
        {
            Mode.PerRequest => ArrangePerRequest(),
            Mode.PlainHttp => ArrangePlainHttp(),
            Mode.Shared => ArrangeShared(),
            _ => throw new InvalidOperationException($"No arrangement for {_mode}."),
        };
    }

    private static JsonObject ArrangePerRequest()
    {
        int collections = GC.CollectionCount(0);

        // The handlers that are never disposed first, so that their pools check their idle connections before the dump. A
        // pool does so every quarter of its idle timeout from its first request on, and a connection it checked keeps the
        // pool live until the idle timeout closes it. The first events wait for the service until two full collections
        // have promoted their handlers to generation 2; a collection of generation 1 alone can run as a full one, which
        // would free them once dropped.
        var ledger = LoopbackHttpServer.Start();
        var audit = LoopbackHttpServer.Start();
        var started = Stopwatch.StartNew();
        Task<string>[] longEvents = [.. Enumerable.Range(0, LongEvents).Select(i => AuditClient.SendEventAsync(audit.SlowAddress, AuditEvent(i), Task.FromResult("export")))];
        Task.WaitAll(
        [
            .. Enumerable.Range(0, AnsweredEntries).Select(i => LedgerClient.PostEntryAsync(ledger.Address, Entry(i))),
            .. Enumerable.Range(0, AnsweredEvents).Select(i => AuditClient.SendEventAsync(audit.Address, AuditEvent(i), Task.FromResult("sign-in"))),
        ]);
        InFlight.AddRange(Enumerable.Range(0, HeldEntries).Select(i => LedgerClient.PostEntryAsync(ledger.HeldAddress, Entry(i))));
        InFlight.AddRange(Enumerable.Range(0, HeldEvents).Select(i => AuditClient.SendEventAsync(audit.HeldAddress, AuditEvent(i), PendingDetails.Task)));
        ScenarioContext.WaitUntil(
            () => ledger.Held == HeldEntries && audit.Held == HeldEvents && audit.Waiting == LongEvents,
            "every held and long entry and event reached its server");

        // Once the pools of the dropped handlers check their idle connections, the collections free the dropped events'
        // handlers, whose pools their connections keep, and promote the ledger's, which HttpClientHandler's own
        // certificate callback leads back to from their pools, and the long events', still in flight, to generation 2.
        SleepUntil(started, LedgerClient.CheckPeriod + TimeSpan.FromSeconds(5));
        GC.Collect();
        GC.Collect();

        // The long events complete, and their pools check their connections at the next quarter, before the first idle
        // connections are closed a minute after their requests.
        audit.Release();
        Task.WaitAll(longEvents);
        SleepUntil(started, (2 * LedgerClient.CheckPeriod) + TimeSpan.FromSeconds(10));

        var quotes = LoopbackHttpServer.Start(cookie: "affinity=node-3");
        var proxy = LoopbackHttpServer.Start();
        var payments = LoopbackHttpServer.StartSilent(refused: FailedCharges);
        RatesClient.Certificate = TenantBilling.Certificate("rates-service");
        RatesClient.Proxy = new Uri(string.Create(CultureInfo.InvariantCulture, $"http://{ProxyUser}:{Guid.NewGuid():N}@127.0.0.1:{proxy.Port}/"));
        var rates = new Uri("http://rates.intranet.example/");

        // The shared handler's first request makes its pool before the others start.
        _ = QuoteHistoryClient.GetHistoryAsync(quotes.Address, Symbol(0)).GetAwaiter().GetResult();
        Task.WaitAll(
        [
            .. Enumerable.Range(0, AnsweredQuotes).Select(i => MarketDataClient.GetQuoteAsync(quotes.Address, Symbol(i))),
            .. Enumerable.Range(0, AnsweredRates).Select(i => RatesClient.GetRatesAsync(rates, Currency(i))),
        ]);
        string?[] charges = Task.WhenAll(Enumerable.Range(0, FailedCharges).Select(i => PaymentsClient.ChargeAsync(Charge(payments, i)))).GetAwaiter().GetResult();

        InFlight.AddRange(Enumerable.Range(0, HeldQuotes).Select(i => MarketDataClient.GetQuoteAsync(quotes.HeldAddress, Symbol(i))));
        InFlight.AddRange(Enumerable.Range(0, HeldHistory).Select(i => QuoteHistoryClient.GetHistoryAsync(quotes.HeldAddress, Symbol(i))));
        InFlight.AddRange(Enumerable.Range(0, HeldRates).Select(i => RatesClient.GetRatesAsync(new Uri(rates, LoopbackHttpServer.HoldPath), Currency(i))));
        InFlight.AddRange(Enumerable.Range(FailedCharges, HeldCharges).Select(i => PaymentsClient.ChargeAsync(Charge(payments, i))));

        // Routes of a reverse proxy that each hold a handler of their own forward to the same service, and wait too.
        ClusterRoute.Routes.AddRange(Enumerable.Range(0, QuoteRoutes).Select(static i => new ClusterRoute(Cluster(i))));
        Task.WaitAll([.. ClusterRoute.Routes.Select(static route => route.Ready)]);
        InFlight.AddRange(ClusterRoute.Routes.Select(route => route.ForwardAsync(quotes.HeldAddress)));
        ScenarioContext.WaitUntil(
            () => quotes.Held == HeldQuotes + HeldHistory + QuoteRoutes && proxy.Held == HeldRates && payments.Connections == FailedCharges + HeldCharges,
            "every held request reached its server");
        ExpectCollections(collections, 2);
        return new JsonObject
        {
            ["ledgerOrigin"] = ledger.Origin,
            ["ledgerMethod"] = $"{typeof(LedgerClient).FullName}.{nameof(LedgerClient.PostEntryAsync)}",
            ["ledgerDropped"] = AnsweredEntries,
            ["ledgerInUse"] = HeldEntries,
            ["ledgerHeld"] = HeldEntries,
            ["auditOrigin"] = audit.Origin,
            ["auditMethod"] = $"{typeof(AuditClient).FullName}.{nameof(AuditClient.SendEventAsync)}",
            ["auditDropped"] = LongEvents + AnsweredEvents,
            ["auditLongLived"] = LongEvents,
            ["auditInUse"] = HeldEvents,
            ["auditHeld"] = HeldEvents,
            ["quotesOrigin"] = quotes.Origin,
            ["quotesMethod"] = $"{typeof(MarketDataClient).FullName}.{nameof(MarketDataClient.GetQuoteAsync)}",
            ["quotesDropped"] = AnsweredQuotes,
            ["quotesInUse"] = HeldQuotes + 1 + QuoteRoutes,
            ["quotesHeld"] = HeldQuotes,
            ["ratesProxyOrigin"] = proxy.Origin,
            ["ratesProxyUser"] = ProxyUser,
            ["ratesMethod"] = $"{typeof(RatesClient).FullName}.{nameof(RatesClient.GetRatesAsync)}",
            ["ratesDropped"] = AnsweredRates,
            ["ratesInUse"] = HeldRates,
            ["ratesHeld"] = HeldRates,
            ["ratesAccount"] = RatesClient.ServiceAccount,
            ["paymentsOrigin"] = payments.SecureAddress(string.Empty).GetLeftPart(UriPartial.Authority),
            ["paymentsMethod"] = $"{typeof(PaymentsClient).FullName}.{nameof(PaymentsClient.ChargeAsync)}",
            ["paymentsDropped"] = charges.Count(static c => c is null),
            ["paymentsInUse"] = HeldCharges,
            ["paymentsHeld"] = HeldCharges,
        };
    }

    private static JsonObject ArrangePlainHttp()
    {
        int collections = GC.CollectionCount(0);
        var stock = LoopbackHttpServer.Start();
        Task.WaitAll([.. Enumerable.Range(0, AnsweredLevels).Select(i => new StockClient(stock.Address).GetLevelAsync(Sku(i)))]);
        InFlight.AddRange(Enumerable.Range(0, HeldLevels).Select(i => new StockClient(stock.HeldAddress).GetLevelAsync(Sku(i))));
        var sales = LoopbackHttpServer.Start();
        Task.WaitAll([.. Enumerable.Range(0, AnsweredSales).Select(i => SalesClient.SellAsync(sales.Address, Sku(i)))]);
        InFlight.AddRange(Enumerable.Range(0, HeldSales).Select(i => SalesClient.SellAsync(sales.HeldAddress, Sku(i))));
        ScenarioContext.WaitUntil(() => stock.Held == HeldLevels && sales.Held == HeldSales, "every held request reached its server");
        ExpectCollections(collections, 0);
        return new JsonObject
        {
            ["stockOrigin"] = stock.Origin,
            ["stockMethod"] = $"{typeof(StockClient).FullName}.{nameof(StockClient.GetLevelAsync)}",
            ["stockDropped"] = AnsweredLevels,
            ["stockInUse"] = HeldLevels,
            ["stockHeld"] = HeldLevels,
            ["salesOrigin"] = sales.Origin,
            ["salesMethod"] = $"{typeof(SalesClient).FullName}.{nameof(SalesClient.SellAsync)}",
            ["salesDropped"] = AnsweredSales,
            ["salesInUse"] = HeldSales,
            ["salesHeld"] = HeldSales,
        };
    }

    private static JsonObject ArrangeShared()
    {
        int collections = GC.CollectionCount(0);

        // The handlers that the shipping client replaced live through two collections while in use. They go after the
        // gateway's collection below: the runtime may run a collection asked for one generation as a full one, as when
        // the large object heap used up its budget, and that would free them.
        var shipping = LoopbackHttpServer.Start();
        for (int i = 0; i < Rotations; i++)
        {
            _ = ShippingClient.GetRateAsync(shipping.Address, Parcel(i)).GetAwaiter().GetResult();
            ShippingClient.Rotate();
        }

        _ = ShippingClient.GetRateAsync(shipping.Address, Parcel(Rotations)).GetAwaiter().GetResult();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        // Each name gets a second handler when its first expires; a collection frees the clients of the first handlers,
        // so the factory disposes those handlers and drops them. No collection runs after this one.
        var gateway = LoopbackHttpServer.Start();
        IReadOnlyList<string> names = GatewayClients.Register(gateway.Address, GatewayNames);
        Task.WaitAll([.. names.Select(GatewayClients.GetStatusAsync)]);
        List<Task<string>> rotated = [];
        ScenarioContext.WaitUntil(
            () =>
            {
                rotated.AddRange(names.Where(static name => GatewayClients.MadeFor(name) < 2).Select(GatewayClients.GetStatusAsync));
                return names.All(static name => GatewayClients.MadeFor(name) == 2);
            },
            "the factory replaced the handler of every name");
        Task.WaitAll([.. rotated]);
        GC.Collect(0);
        ScenarioContext.WaitUntil(() => GatewayClients.Disposed >= GatewayNames, "the factory disposed the replaced handlers");
        ShippingClient.DisposeExpired();

        var balancer = LoopbackHttpServer.Start();
        ClusterRoute.Routes.AddRange(Enumerable.Range(0, Clusters).Select(static i => new ClusterRoute(Cluster(i))));
        Task.WaitAll([.. ClusterRoute.Routes.Select(r => r.ForwardAsync(balancer.Address))]);

        var catalog = LoopbackHttpServer.Start();
        var inventory = LoopbackHttpServer.Start();
        Task.WaitAll(
        [
            .. Enumerable.Range(0, SharedAnswered).Select(i => CatalogClient.GetProductAsync(catalog.Address, Sku(i))),
            .. Enumerable.Range(0, SharedAnswered).Select(i => InventoryClient.GetStockAsync(inventory.Address, Sku(i))),
        ]);
        InFlight.AddRange(Enumerable.Range(0, SharedHeld).Select(i => CatalogClient.GetProductAsync(catalog.HeldAddress, Sku(i))));
        InFlight.AddRange(Enumerable.Range(0, SharedHeld).Select(i => InventoryClient.GetStockAsync(inventory.HeldAddress, Sku(i))));

        var prices = LoopbackHttpServer.Start();
        Task.WaitAll([.. Enumerable.Range(0, Streams).Select(i => PriceStreams.SubscribeAsync(prices.Address, Symbol(i)))]);
        ScenarioContext.WaitUntil(() => prices.Streaming == Streams, "every price stream started");

        var proxy = LoopbackHttpServer.StartSilent(refused: int.MaxValue);
        bool[] delivered = Task.WhenAll(Enumerable.Range(0, Webhooks).Select(i => WebhookSender.NotifyAsync(
            new Uri(string.Create(CultureInfo.InvariantCulture, $"https://hooks-{i:D2}.partner.example/orders")), proxy.Address))).GetAwaiter().GetResult();

        var feed = LoopbackHttpServer.StartSilent(refused: int.MaxValue);
        var session = new CookieContainer();
        bool[] connected = Task.WhenAll(Enumerable.Range(0, Sockets).Select(i => FeedSockets.TryConnectAsync(
            new Uri(string.Create(CultureInfo.InvariantCulture, $"ws://127.0.0.1:{feed.Port}/feeds/{i}")), session))).GetAwaiter().GetResult();

        var billing = LoopbackHttpServer.StartSilent(refused: int.MaxValue);
        Uri invoices = billing.SecureAddress(string.Empty);
        List<SocketsHttpHandler> tenants =
        [
            .. Enumerable.Range(0, TenantsWithCredentials).Select(static i => TenantBilling.WithCredentials(Tenant(i))),
            .. Enumerable.Range(0, TenantsWithCertificates).Select(static i => TenantBilling.WithCertificate(TenantBilling.Certificate(Tenant(i)))),
            .. Enumerable.Range(0, TenantsWithContexts).Select(static i => TenantBilling.WithCertificateContext(TenantBilling.Certificate(Tenant(i)))),
            .. Enumerable.Range(0, TenantsWithSelection).Select(static i => TenantBilling.WithCertificateSelection(Tenant(i))),
        ];
        string?[] billed = Task.WhenAll(tenants.Select(tenant => TenantBilling.GetInvoicesAsync(invoices, tenant))).GetAwaiter().GetResult();
        bool[] uploaded = Task.WhenAll(Enumerable.Range(0, Uploads).Select(i => ReportUploader.UploadAsync(invoices, string.Create(CultureInfo.InvariantCulture, $"daily-{i}")))).GetAwaiter().GetResult();
        ScenarioContext.WaitUntil(() => catalog.Held == SharedHeld && inventory.Held == SharedHeld, "every held request reached its server");
        EarlierLayouts.AddRange(
        [
            new EarlierPool("Serving", connections: 2, idle: 1),
            new EarlierPool("Idle", connections: 1, idle: 1),
            new EarlierPool("Unknown", http3: new object()),
            new EarlierSettings(TenantBilling.Certificate("earlier")),
        ]);

        // The shipping client's two collections and the factory's one.
        ExpectCollections(collections, 3);

        return new JsonObject
        {
            ["shippingOrigin"] = shipping.Origin,
            ["rotations"] = Rotations,
            ["gatewayOrigin"] = gateway.Origin,
            ["gatewayNames"] = GatewayNames,
            ["balancerOrigin"] = balancer.Origin,
            ["clusters"] = Clusters,
            ["catalogOrigin"] = catalog.Origin,
            ["inventoryOrigin"] = inventory.Origin,
            ["sharedRequests"] = SharedAnswered + SharedHeld,
            ["pricesOrigin"] = prices.Origin,
            ["streams"] = Streams,
            ["webhookProxyOrigin"] = proxy.Origin,
            ["webhooks"] = Webhooks,
            ["webhooksDelivered"] = delivered.Count(static d => d),
            ["feedOrigin"] = feed.Origin,
            ["sockets"] = Sockets,
            ["socketsConnected"] = connected.Count(static c => c),
            ["billingOrigin"] = invoices.GetLeftPart(UriPartial.Authority),
            ["tenants"] = Tenants,
            ["tenantsBilled"] = billed.Count(static b => b is not null),
            ["uploads"] = Uploads,
            ["uploadsDone"] = uploaded.Count(static u => u),
        };
    }

    private static void SleepUntil(Stopwatch started, TimeSpan elapsed)
    {
        if (started.Elapsed < elapsed)
        {
            Thread.Sleep(elapsed - started.Elapsed);
        }
    }

    /// <summary>
    /// Fails generation when a garbage collection other than the scenario's own ran: it would free the dropped handlers
    /// that the labels count, as when the runtime ignores <c>DOTNET_GCgen0size</c>.
    /// </summary>
    private static void ExpectCollections(int before, int own)
    {
        if (GC.CollectionCount(0) - before != own)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"{GC.CollectionCount(0) - before - own} garbage collections ran that the scenario did not start."));
        }
    }

    private static Uri Charge(LoopbackHttpServer payments, int i) => payments.SecureAddress(string.Create(CultureInfo.InvariantCulture, $"charges/{i}"));

    private static string Cluster(int i) => string.Create(CultureInfo.InvariantCulture, $"cluster-{i:D2}");

    private static string Entry(int i) => string.Create(CultureInfo.InvariantCulture, $"entry-{i:D3}");

    private static string AuditEvent(int i) => string.Create(CultureInfo.InvariantCulture, $"event-{i:D3}");

    private static string Symbol(int i) => string.Create(CultureInfo.InvariantCulture, $"SYM{i:D4}");

    private static string Currency(int i) => string.Create(CultureInfo.InvariantCulture, $"C{i:D2}");

    private static string Sku(int i) => string.Create(CultureInfo.InvariantCulture, $"SKU-{i:D5}");

    private static string Parcel(int i) => string.Create(CultureInfo.InvariantCulture, $"parcel-{i}");

    private static string Tenant(int i) => string.Create(CultureInfo.InvariantCulture, $"tenant-{i:D2}");
}
