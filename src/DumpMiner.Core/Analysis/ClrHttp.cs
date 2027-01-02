// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>A connection pool of an HTTP handler: the connections one handler keeps to one origin.</summary>
/// <param name="Pool">The <c>HttpConnectionPool</c>.</param>
/// <param name="Manager">The handler's <c>HttpConnectionPoolManager</c>, which keeps one pool per origin.</param>
/// <param name="Origin">Where the pool connects, such as <c>https://api.example.com:443</c>.</param>
internal readonly record struct HttpPool(ClrObject Pool, ClrObject Manager, string Origin);

/// <summary>The connection pools in the heap, and how many pool objects could not be read.</summary>
internal sealed record HttpPools(IReadOnlyList<HttpPool> Pools, int Unreadable);

/// <summary>The last stage of each handler, by the address of its pool manager, and how many stages could not be read.</summary>
internal sealed record HttpStages(IReadOnlyDictionary<ulong, List<ClrObject>> ByManager, int Unreadable);

/// <summary>The pool managers of the handlers that IHttpClientFactory rotated out, and how many of its records could not be read.</summary>
internal sealed record RotatedHandlers(IReadOnlySet<ulong> Managers, int Unreadable);

/// <summary>What the connections of a pool, or of all the pools of a handler, do; a later member wins over an earlier one.</summary>
internal enum ConnectionUse
{
    /// <summary>No connection.</summary>
    None,

    /// <summary>Connections that wait in the pool for the next request, until they have been idle for its idle timeout.</summary>
    Idle,

    /// <summary>HTTP/3 connections, or HTTP/2 connections that do not say how many requests they serve.</summary>
    Unknown,

    /// <summary>A connection that serves a request, or one being opened for a request.</summary>
    Serving,
}

/// <summary>
/// Reads the connection pools of <c>SocketsHttpHandler</c>, the handler under every <c>HttpClient</c> on .NET. A handler
/// keeps a <c>HttpConnectionPoolManager</c>, and the manager one <c>HttpConnectionPool</c> for each origin it connects to,
/// so the pools of one origin in different managers are connections that different handlers do not share.
/// </summary>
internal static class ClrHttp
{
    public const string Namespace = "System.Net.Http.";

    public const string HttpClientType = "System.Net.Http.HttpClient";

    /// <summary>A gRPC client's channel, which makes a handler of its own unless it is given one.</summary>
    public const string GrpcChannelType = "Grpc.Net.Client.GrpcChannel";

    /// <summary>The last stage of a <c>SocketsHttpHandler</c>, which holds its pool manager.</summary>
    public const string ConnectionHandlerType = "System.Net.Http.HttpConnectionHandler";

    /// <summary>The last stage of a <c>SocketsHttpHandler</c> that authenticates its connections, before .NET 10.</summary>
    public const string AuthenticatedConnectionHandlerType = "System.Net.Http.HttpAuthenticatedConnectionHandler";

    /// <summary>An HTTP/1.1 connection of a pool.</summary>
    public const string ConnectionType = "System.Net.Http.HttpConnection";

    /// <summary>The connections of one handler to one origin, and the requests that wait for one.</summary>
    public const string PoolType = "System.Net.Http.HttpConnectionPool";

    // What waits in a pool for a connection: an array of requests, each with the completion source of its wait.
    private const string RequestQueueItems = $"System.Net.Http.RequestQueue<{ConnectionType}>+QueueItem[]";
    private const string PoolQueueItems = $"{PoolType}+RequestQueue<{ConnectionType}>+QueueItem[]";
    private const string WaitForConnection = $"System.Threading.Tasks.Task<{ConnectionType}>";

    private const string ManagerType = "System.Net.Http.HttpConnectionPoolManager";
    private const string ClientHandlerType = "System.Net.Http.HttpClientHandler";
    private const string ExpiredInnerHandler = "<InnerHandler>k__BackingField";

    // HttpConnectionKind.Proxy: plain HTTP through a proxy, one pool for every origin.
    private const byte Proxy = 2;

    // HttpConnectionKind.ProxyConnect: the pool that sends CONNECT to a proxy, for a tunnel whose own pool names the origin.
    private const byte ProxyConnect = 5;

    // The chain guards only against a cycle: IHttpClientFactory adds its own handlers around the program's.
    private const int MaxHandlerChain = 64;

    // Handlers wrap one another: HttpClient (HttpMessageInvoker) and SocketsHttpHandler hold the next in _handler,
    // HttpClientHandler in _underlyingHandler, a DelegatingHandler or a handler stage in _innerHandler (RedirectHandler in
    // _initialInnerHandler before .NET 10), and the last stage holds the pool manager. A GrpcChannel holds its client in
    // HttpInvoker.
    private static readonly string[] NextHandler = ["_poolManager", "_underlyingHandler", "_handler", "_innerHandler", "_initialInnerHandler", "<HttpInvoker>k__BackingField"];

    private const string AvailableHttp2Connections = "_availableHttp2Connections";

    // The pool's lists of connections that can take another request. .NET 9 put the HTTP/1.1 ones in the stack
    // _http11Connections instead.
    private static readonly string[] AvailableConnections = ["_availableHttp11Connections", AvailableHttp2Connections, "_availableHttp3Connections"];

    // The streams a connection reads through, one around the other, such as TLS around a socket's: the limit guards only
    // against a program's own stream that references many others.
    private const int MaxStreams = 16;

    /// <summary>
    /// The pools found in the heap, with what each one connects to. A pool that sends CONNECT to a proxy is left out:
    /// the tunnel it opens has a pool of its own, which names the origin.
    /// </summary>
    public static HttpPools Pools(HeapInstances instances)
    {
        List<HttpPool> pools = [];
        int unreadable = 0;
        foreach (ClrObject pool in instances.Of(InstanceKind.HttpConnectionPool))
        {
            // HttpConnectionKind is a byte enum: a wider read takes in the fields after it.
            if (!pool.TryReadObjectField("_poolManager", out ClrObject manager) || !manager.IsValid || !pool.TryReadField("_kind", out byte kind))
            {
                unreadable++;
            }
            else if (kind != ProxyConnect)
            {
                if (Origin(pool, kind) is { } origin)
                {
                    pools.Add(new HttpPool(pool, manager, origin));
                }
                else
                {
                    unreadable++;
                }
            }
        }

        return new HttpPools(pools, unreadable);
    }

    /// <summary>The settings a handler's pool manager connects with; null when they cannot be read.</summary>
    public static ClrObject? Settings(ClrObject manager) =>
        manager.TryReadObjectField("_settings", out ClrObject settings) && settings.IsValid ? settings : null;

    /// <summary>
    /// Who a handler connects as, from its settings, when it was set up to connect as someone: an empty string for a
    /// handler without credentials or a client certificate, otherwise text that is equal for handlers that connect as the
    /// same user or with the same certificate; null when a field it needs is not there. Handlers that connect as different
    /// users are kept apart on purpose: connections that NTLM, Negotiate or a client certificate authenticated belong to
    /// one user, so another user's requests must not reuse them. Cookies are not an identity of the connection, since they
    /// travel with each request.
    /// </summary>
    public static string? Identity(ClrObject settings)
    {
        // A field that is not there is a layout this version does not know, which would merge different users.
        if (!ClrMapping.TryReadReference(settings, "_credentials", out ClrObject credentials) || !ClrMapping.TryReadReference(settings, "_sslOptions", out ClrObject ssl))
        {
            return null;
        }

        List<string> parts = [];
        if (credentials.IsValid)
        {
            // A NetworkCredential is the user it names, and the process's own credentials name no user; a credential
            // cache, or another ICredentials, is told apart by the object itself.
            parts.Add(credentials.Type is { } type && ClrMapping.IsOrDerivesFrom(type, "System.Net.NetworkCredential")
                ? $"user {Text(credentials, "_domain")}\\{Text(credentials, "_userName")}"
                : $"credentials {credentials.Address:x}");
        }

        if (!ssl.IsValid)
        {
            return string.Join("; ", parts);
        }

        if (!ClrMapping.TryReadReference(ssl, "<LocalCertificateSelectionCallback>k__BackingField", out ClrObject selector) ||
            !ClrMapping.TryReadReference(ssl, "<ClientCertificates>k__BackingField", out ClrObject certificates))
        {
            return null;
        }

        // .NET 8 added the certificate context and _allowTlsResume, so options with neither are of an earlier runtime.
        if (!ClrMapping.TryReadReference(ssl, "<ClientCertificateContext>k__BackingField", out ClrObject context) &&
            ssl.Type?.GetFieldByName("_allowTlsResume") is not null)
        {
            return null;
        }

        // HttpClientHandler sets a callback of its own, which picks from its client certificates or the user's store: a
        // lambda that captures the handler, also when the handler is a class of the program's that derives from it, or a
        // lambda of HttpClientHandler's compiler-generated class.
        if (selector.IsValid && ClrDelegates.Target(selector) is var target && !IsClientHandlerCallback(target?.Type))
        {
            parts.Add($"selector {target?.Address ?? 0:x} {Pointer(selector, "_methodPtr"):x} {Pointer(selector, "_methodPtrAux"):x}");
        }

        if (certificates.IsValid)
        {
            if (Items(certificates) is not { } items)
            {
                return null;
            }

            if (items.Count > 0)
            {
                parts.Add($"certificates {string.Join(' ', items.Select(static c => c.ToString("x", CultureInfo.InvariantCulture)))}");
            }
        }

        if (context.IsValid)
        {
            parts.Add($"certificate context {context.Address:x}");
        }

        return string.Join("; ", parts);
    }

    /// <summary>
    /// The objects through which a pool's idle connections lead to the program's handler: the pool and its manager, whose
    /// settings hold the program's callbacks, such as a <c>ConnectCallback</c> or the certificate callback that
    /// <c>HttpClientHandler</c> sets, and the connections with the streams they read, one of which can be the program's,
    /// as the stream that a <c>GrpcChannel</c> connects through references its channel. The socket engine keeps the read
    /// that waits on each idle connection, and with it all of these.
    /// </summary>
    public static IEnumerable<ClrObject> ConnectionSide(HttpPool pool)
    {
        yield return pool.Manager;
        yield return pool.Pool;
        foreach (ClrObject connection in IdleConnections(pool.Pool))
        {
            yield return connection;
            HashSet<ulong> seen = [];
            Queue<ClrObject> streams = new(Streams(connection));
            while (seen.Count < MaxStreams && streams.TryDequeue(out ClrObject stream))
            {
                if (seen.Add(stream.Address))
                {
                    yield return stream;
                    foreach (ClrObject inner in Streams(stream))
                    {
                        streams.Enqueue(inner);
                    }
                }
            }
        }

        static IEnumerable<ClrObject> Streams(ClrObject obj) =>
            obj.EnumerateReferences(carefully: true).Where(static r => r.Type is { } type && ClrMapping.DerivesFrom(type, "System.IO.Stream"));
    }

    /// <summary>
    /// What a pool's connections do. A pool counts its HTTP/1.1 connections, and keeps the idle ones apart: the others
    /// serve a request, which they do until its response has been read. An HTTP/2 connection counts the requests it
    /// serves, and leaves the pool's list while it has no room for another. Null when the pool does not have the counts
    /// of .NET 5 and later.
    /// </summary>
    public static ConnectionUse? Use(ClrObject pool)
    {
        if (pool.TryReadField("_associatedConnectionCount", out int associated))
        {
            // .NET 5 counts HTTP/1.1 connections from before they are open, and keeps the HTTP/2 ones in an array without a count.
            if (ListCount(pool, "_idleConnections") is not { } waiting || !ClrMapping.TryReadReference(pool, "_http2Connections", out ClrObject others) ||
                UsesHttp3(pool) is not { } quic || EarlierHttp2Use(others) is not { } othersUse)
            {
                return null;
            }

            return associated > waiting || othersUse == ConnectionUse.Serving ? ConnectionUse.Serving
                : quic ? ConnectionUse.Unknown
                : associated > 0 ? ConnectionUse.Idle
                : othersUse;
        }

        if (!pool.TryReadField("_associatedHttp11ConnectionCount", out int connections) || !pool.TryReadField("_pendingHttp11ConnectionCount", out int pending) ||
            !pool.TryReadField("_associatedHttp2ConnectionCount", out int http2) || !pool.TryReadField("_pendingHttp2Connection", out bool pendingHttp2) ||
            UsesHttp3(pool) is not { } http3 || IdleCount(pool, connections) is not { } idle)
        {
            return null;
        }

        ConnectionUse http2Use = http2 > 0 ? Http2Use(pool, http2) : ConnectionUse.None;
        return pending > 0 || connections > idle || pendingHttp2 || http2Use == ConnectionUse.Serving ? ConnectionUse.Serving
            : http2Use == ConnectionUse.Unknown || http3 ? ConnectionUse.Unknown
            : connections > 0 || http2 > 0 ? ConnectionUse.Idle
            : ConnectionUse.None;
    }

    /// <summary>
    /// When the first of a pool's idle connections was opened and when one of them last ended a request, in milliseconds
    /// of the clock that <c>Environment.TickCount64</c> reads; null when it has none, or they don't say.
    /// </summary>
    public static (long Opened, long LastUsed)? IdleTimes(ClrObject pool)
    {
        (long Opened, long LastUsed)? times = null;
        foreach (ClrObject connection in IdleConnections(pool))
        {
            if (!connection.TryReadField("_creationTickCount", out long opened) || IdleSince(connection) is not { } lastUsed)
            {
                return null;
            }

            times = times is var (first, last) ? (Math.Min(first, opened), Math.Max(last, lastUsed)) : (opened, lastUsed);
        }

        return times;

        // A long? since .NET 9, a long before.
        static long? IdleSince(ClrObject connection)
        {
            if (connection.Type?.GetFieldByName("_idleSinceTickCount") is not { } field)
            {
                return null;
            }

            if (field.ElementType == ClrElementType.Int64)
            {
                return connection.TryReadField("_idleSinceTickCount", out long ticks) ? ticks : null;
            }

            return field.IsValueType && connection.ReadValueTypeField(field) is var value && value.Type?.GetFieldByName("value") is not null && value.ReadField<bool>("hasValue")
                ? value.ReadField<long>("value")
                : null;
        }
    }

    /// <summary>
    /// How many HTTP/1.1 connections a pool has when that is as many as its handler allows and each of them serves a
    /// request, so that the next request waits for one; null when it is not so, or the counts cannot be read.
    /// </summary>
    public static int? AllTaken(ClrObject pool) =>
        pool.TryReadField("_associatedHttp11ConnectionCount", out int connections) && pool.TryReadField("_maxHttp11Connections", out int most) && connections > 0 && connections >= most &&
        pool.TryReadField("_pendingHttp11ConnectionCount", out int pending) && pending == 0 && IdleCount(pool, connections) == 0
            ? connections
            : null;

    /// <summary>The tasks of the requests that wait in a pool for an HTTP/1.1 connection.</summary>
    public static IEnumerable<ulong> WaitsForConnection(ClrObject pool)
    {
        foreach (ClrObject queue in pool.EnumerateReferences(carefully: true).Where(static r => r.Type?.DisplayName is RequestQueueItems or PoolQueueItems))
        {
            foreach (ClrObject waiter in queue.EnumerateReferences(carefully: true))
            {
                if (waiter.TryReadObjectField("_task", out ClrObject task) && task.IsValid && IsWaitForConnection(task))
                {
                    yield return task.Address;
                }
            }
        }
    }

    /// <summary>Whether a task ends when a request gets an HTTP/1.1 connection.</summary>
    public static bool IsWaitForConnection(ClrObject task) => task.Type?.DisplayName == WaitForConnection;

    /// <summary>
    /// Whether one of the calls at <paramref name="waiting"/>, which wait for a response, is an <c>HttpClient</c>'s own that
    /// gives the request up after a time, <c>HttpClient.Timeout</c> or that of the token it got: the source of the token
    /// that it cancels the request with has a timer.
    /// </summary>
    public static bool TimesOut(ClrHeap heap, IEnumerable<ulong> waiting) =>
        waiting.Select(heap.GetObject)
            .Where(static o => o.Type?.DisplayName is { } name && ClrTasks.AsyncMethod(name)?.StartsWith(HttpClientType + ".", StringComparison.Ordinal) == true)
            .SelectMany(static o => o.EnumerateReferences(carefully: true))
            .Any(static r => r.Type is { } type && ClrMapping.IsOrDerivesFrom(type, "System.Threading.CancellationTokenSource") && r.TryReadObjectField("_timer", out ClrObject timer) && timer.IsValid);

    /// <summary>
    /// Whether a handler never reuses a connection: its <c>PooledConnectionLifetime</c> is zero, as for the handler that
    /// <c>ClientWebSocket</c> makes for each connection when it has options of its own, such as cookies. Null when the
    /// settings do not have the field.
    /// </summary>
    public static bool? NeverReuses(ClrObject settings) =>
        settings.Type?.GetFieldByName("_pooledConnectionLifetime") is { IsValueType: true } lifetime &&
        settings.ReadValueTypeField(lifetime) is var value && value.Type?.GetFieldByName("_ticks") is not null
            ? value.ReadField<long>("_ticks") == 0
            : null;

    /// <summary>
    /// The last stage of each <c>SocketsHttpHandler</c>, by the pool manager it holds: <c>HttpConnectionHandler</c>, or
    /// before .NET 10 also <c>HttpAuthenticatedConnectionHandler</c>, which sends requests to the pools. Nothing on the
    /// side of the connections references a stage, so a stage is live only while the program's handler is, whereas the
    /// manager can outlive it: a connection holds its pool, and the pool the manager, and the pool reads ahead on an idle
    /// connection to notice when the server closes it, a read the socket engine keeps live.
    /// </summary>
    public static HttpStages Stages(HeapInstances instances)
    {
        Dictionary<ulong, List<ClrObject>> stages = [];
        int unreadable = 0;
        foreach (ClrObject stage in instances.Of(InstanceKind.HttpConnectionHandler))
        {
            if (stage.TryReadObjectField("_poolManager", out ClrObject manager) && manager.IsValid)
            {
                (CollectionsMarshal.GetValueRefOrAddDefault(stages, manager.Address, out _) ??= []).Add(stage);
            }
            else
            {
                unreadable++;
            }
        }

        return new HttpStages(stages, unreadable);
    }

    /// <summary>
    /// Whether the runtime has loaded a type of handler stage this version reads. A process with connection pools made the
    /// stages of their handlers, so a runtime without the type names its stages differently.
    /// </summary>
    public static bool StageTypeLoaded(ClrRuntime runtime) =>
        runtime.EnumerateModules().Any(static module => module.GetTypeByName(ConnectionHandlerType) is not null || module.GetTypeByName(AuthenticatedConnectionHandlerType) is not null);

    /// <summary>
    /// The pool managers of the handlers that <c>IHttpClientFactory</c> rotated out, whether it disposed them yet or not.
    /// The factory replaces each named client's handler every two minutes, by default, and drops the old one once no
    /// client uses it: a rotated handler is dropped on schedule, not made per use.
    /// </summary>
    public static RotatedHandlers RotatedFactoryManagers(HeapInstances instances)
    {
        HashSet<ulong> managers = [];
        int unreadable = 0;
        foreach (ClrObject entry in instances.Of(InstanceKind.ExpiredHttpClientFactoryHandler))
        {
            if (!entry.TryReadObjectField(ExpiredInnerHandler, out ClrObject inner))
            {
                unreadable++;
            }
            else if (inner.IsValid && Manager(inner) is { } manager)
            {
                managers.Add(manager.Address);
            }
        }

        return new RotatedHandlers(managers, unreadable);
    }

    /// <summary>
    /// Whether a table is the one in which <c>IHttpClientFactory</c> keeps the handler of each named client: a program
    /// that asks for a new name each time gets a new handler each time.
    /// </summary>
    public static bool IsOfClientFactory(ClrObject table) => table.Type?.DisplayName?.Contains("ActiveHandlerTrackingEntry", StringComparison.Ordinal) == true;

    /// <summary>
    /// The pool manager under an <c>HttpClient</c> or a handler, following the handlers each wraps; null when the chain
    /// ends elsewhere, as for a handler that has not sent a request yet.
    /// </summary>
    public static ClrObject? Manager(ClrObject handler)
    {
        ClrObject current = handler;
        for (int i = 0; i < MaxHandlerChain && current.IsValid; i++)
        {
            if (current.Type?.DisplayName == ManagerType)
            {
                return current;
            }

            ClrObject next = default;
            foreach (string field in NextHandler)
            {
                if (current.TryReadObjectField(field, out next) && next.IsValid)
                {
                    break;
                }
            }

            current = next;
        }

        return null;
    }

    /// <summary>
    /// The pool managers of the handlers that gRPC channels send their calls through, whether anything references the
    /// channel or not.
    /// </summary>
    public static HashSet<ulong> ChannelManagers(HeapInstances instances) =>
        [.. instances.Of(InstanceKind.GrpcChannel).Select(Manager).OfType<ClrObject>().Select(static m => m.Address)];

    /// <summary>
    /// Whether an object is an <c>HttpClient</c>, another <c>HttpMessageInvoker</c>, a handler, or a <c>GrpcChannel</c>,
    /// whose chain leads to a pool manager.
    /// </summary>
    public static bool IsInvokerOrHandler(ClrType type) =>
        type.DisplayName == GrpcChannelType || ClrMapping.IsOrDerivesFrom(type, "System.Net.Http.HttpMessageInvoker") || ClrMapping.DerivesFrom(type, "System.Net.Http.HttpMessageHandler");

    /// <summary>
    /// The origin a pool connects to: scheme, host and port, and the proxy it goes through; null when an address cannot be
    /// read. The kinds follow
    /// <c>HttpConnectionKind</c>: 1 (Https), 4 (SslProxyTunnel) and 7 (SslSocksTunnel) use TLS to the origin, and 2
    /// (Proxy) sends plain HTTP requests to every origin through one proxy, so the proxy is all it connects to.
    /// </summary>
    private static string? Origin(ClrObject pool, byte kind)
    {
        string scheme = kind is 1 or 4 or 7 ? "https" : "http";
        string? proxy = null;
        if (pool.TryReadObjectField("_proxyUri", out ClrObject proxyUri) && proxyUri.IsValid)
        {
            // A proxy's address often carries its user and password, as in HTTP_PROXY: only scheme, host and port leave the dump.
            if (!proxyUri.TryReadObjectField("_string", out ClrObject text) || !text.IsValid ||
                !Uri.TryCreate(text.AsString(), UriKind.Absolute, out Uri? address))
            {
                return null;
            }

            proxy = address.GetComponents(UriComponents.Scheme | UriComponents.Host | UriComponents.StrongPort, UriFormat.UriEscaped);
        }

        string? authority = kind != Proxy && pool.TryReadObjectField("_originAuthority", out ClrObject origin) && origin.IsValid &&
            origin.TryReadObjectField("<IdnHost>k__BackingField", out ClrObject host) && host.IsValid && host.AsString() is { } hostName &&
            origin.TryReadField("<Port>k__BackingField", out int port)
            ? $"{scheme}://{hostName}:{port}"
            : null;
        return (authority, proxy) switch
        {
            (null, null) => null,
            (null, _) => $"the proxy {proxy}",
            (_, null) => authority,
            _ => $"{authority} through the proxy {proxy}",
        };
    }

    private static bool IsClientHandlerCallback(ClrType? target) =>
        target is not null && (ClrMapping.IsOrDerivesFrom(target, ClientHandlerType) || target.DisplayName?.StartsWith(ClientHandlerType + "+", StringComparison.Ordinal) == true);

    private static string Text(ClrObject obj, string field) =>
        obj.TryReadObjectField(field, out ClrObject text) && text.IsValid ? text.AsString() ?? string.Empty : string.Empty;

    private static ulong Pointer(ClrObject obj, string field) =>
        obj.Type?.GetFieldByName(field) is { } pointer ? obj.Type.Heap.Runtime.DataTarget.DataReader.ReadPointer(pointer.GetAddress(obj.Address)) : 0;

    // An HTTP/2 connection of .NET 5 has no count of its requests, only the table of their streams.
    private static ConnectionUse? EarlierHttp2Use(ClrObject connections)
    {
        if (!connections.IsValid)
        {
            return ConnectionUse.None;
        }

        if (!connections.IsArray)
        {
            return null;
        }

        ClrArray array = connections.AsArray();
        for (int i = 0; i < array.Length; i++)
        {
            if (!array.GetObjectValue(i).TryReadObjectField("_httpStreams", out ClrObject streams) || !streams.IsValid ||
                !streams.TryReadField("_count", out int used) || !streams.TryReadField("_freeCount", out int free))
            {
                return null;
            }

            if (used > free)
            {
                return ConnectionUse.Serving;
            }
        }

        return array.Length > 0 ? ConnectionUse.Idle : ConnectionUse.None;
    }

    private static ConnectionUse Http2Use(ClrObject pool, int connections)
    {
        int available = 0;
        foreach (ClrObject connection in ListItems(pool, AvailableHttp2Connections))
        {
            if (!connection.TryReadField("_streamsInUse", out uint requests))
            {
                return ConnectionUse.Unknown;
            }

            if (requests > 0)
            {
                return ConnectionUse.Serving;
            }

            available++;
        }

        return available < connections ? ConnectionUse.Serving : ConnectionUse.Idle;
    }

    // The connections that wait in a pool for a request: since .NET 9 HTTP/1.1 ones in a ConcurrentStack, the others in a list.
    private static IEnumerable<ClrObject> IdleConnections(ClrObject pool)
    {
        int count = pool.TryReadField("_associatedHttp11ConnectionCount", out int connections) ? connections : 0;
        ClrObject node = pool.TryReadObjectField("_http11Connections", out ClrObject stack) && stack.IsValid && stack.TryReadObjectField("_head", out ClrObject head) ? head : default;
        for (; count > 0 && node.IsValid; count--)
        {
            if (node.TryReadObjectField("_value", out ClrObject connection) && connection.IsValid)
            {
                yield return connection;
            }

            node = node.TryReadObjectField("_next", out ClrObject next) ? next : default;
        }

        foreach (ClrObject connection in AvailableConnections.SelectMany(list => ListItems(pool, list)))
        {
            yield return connection;
        }
    }

    private static IEnumerable<ClrObject> ListItems(ClrObject obj, string field)
    {
        if (!obj.TryReadObjectField(field, out ClrObject list) || !list.IsValid || !list.TryReadField("_size", out int size) ||
            !list.TryReadObjectField("_items", out ClrObject items) || !items.IsValid || !items.IsArray)
        {
            return [];
        }

        ClrArray array = items.AsArray();
        return Enumerable.Range(0, Math.Min(size, array.Length)).Select(i => array.GetObjectValue(i)).Where(static o => o.IsValid);
    }

    // .NET 9 changed how a pool keeps its HTTP/3 and its idle HTTP/1.1 connections; the second read of each is of an earlier pool.
    private static bool? UsesHttp3(ClrObject pool) =>
        pool.TryReadField("_associatedHttp3ConnectionCount", out int count) && pool.TryReadField("_pendingHttp3Connection", out bool pending) ? count > 0 || pending
            : ClrMapping.TryReadReference(pool, "_http3Connection", out ClrObject connection) ? connection.IsValid
            : null;

    private static int? IdleCount(ClrObject pool, int connections) =>
        pool.TryReadObjectField("_http11Connections", out ClrObject stack) && stack.IsValid ? StackCount(stack, connections) : ListCount(pool, "_availableHttp11Connections");

    private static int? ListCount(ClrObject obj, string field) =>
        obj.TryReadObjectField(field, out ClrObject list) && list.IsValid && list.TryReadField("_size", out int size) ? size : null;

    // A ConcurrentStack is a linked list of nodes; null when it cannot be read or holds more than max items.
    private static int? StackCount(ClrObject stack, int max)
    {
        int count = 0;
        if (!stack.TryReadObjectField("_head", out ClrObject node))
        {
            return null;
        }

        for (; !node.IsNull; count++)
        {
            // A read into the object read from would clear it first.
            if (count == max || !node.IsValid || !node.TryReadObjectField("_next", out ClrObject next))
            {
                return null;
            }

            node = next;
        }

        return count;
    }

    // X509CertificateCollection is a CollectionBase, which keeps its items in an ArrayList; null when it cannot be read.
    private static List<ulong>? Items(ClrObject collection)
    {
        if (!collection.TryReadObjectField("_list", out ClrObject list) || !list.IsValid || !list.TryReadField("_size", out int size) ||
            !list.TryReadObjectField("_items", out ClrObject items) || !items.IsValid || !items.IsArray)
        {
            return null;
        }

        ClrArray array = items.AsArray();
        return [.. Enumerable.Range(0, Math.Min(size, array.Length)).Select(i => array.GetObjectValue(i).Address).Where(static a => a != 0)];
    }
}
