// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Dispatch;

/// <summary>Fetches the day's sales of each store over HTTP, with calls that block.</summary>
internal sealed class SalesImport(IPEndPoint server) : IDisposable
{
    private readonly HttpClient _client = new() { BaseAddress = new Uri($"http://{server}/"), Timeout = Timeout.InfiniteTimeSpan };
    private int _downloads;

    /// <summary>The downloads that started.</summary>
    public int Downloads => Volatile.Read(ref _downloads);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void ImportAll(int stores) =>
        // The defect: the loop has no MaxDegreeOfParallelism, and the pool may start a thread for every store.
        Parallel.ForEach(Enumerable.Range(1, stores), store => GC.KeepAlive(Download(store)));

    [MethodImpl(MethodImplOptions.NoInlining)]
    private string Download(int store)
    {
        Interlocked.Increment(ref _downloads);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"stores/{store}/sales", UriKind.Relative));
        using HttpResponseMessage response = _client.Send(request);
        using var body = new StreamReader(response.Content.ReadAsStream());
        return body.ReadToEnd();
    }

    public void Dispose() => _client.Dispose();
}

/// <summary>
/// The stores' sales service on the loopback interface: it takes requests and answers none of them, as a service does whose
/// database is slow. A thread of its own serves, so no pool thread does.
/// </summary>
internal sealed class SalesServer
{
    // The connections stay open until the process ends.
    private readonly List<Socket> _connections = [];
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private int _requests;

    public SalesServer()
    {
        _listener.Start(backlog: 512);
        ScenarioContext.StartThread("Sales service", Serve);
    }

    public IPEndPoint EndPoint => (IPEndPoint)_listener.LocalEndpoint;

    /// <summary>The requests that arrived.</summary>
    public int Requests => Volatile.Read(ref _requests);

    private void Serve()
    {
        Span<byte> request = stackalloc byte[256];
        while (true)
        {
            Socket connection = _listener.AcceptSocket();
            _connections.Add(connection);
            if (connection.Receive(request) > 0)
            {
                Interlocked.Increment(ref _requests);
            }
        }
    }
}

/// <summary>Adds up the sales of each store, which only takes a moment.</summary>
internal static class SalesTotals
{
    private static int s_added;

    /// <summary>The totals that are done.</summary>
    public static int Added => Volatile.Read(ref s_added);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Add(object? allStarted)
    {
        // Each waits until all have started, so the pool needs a thread for each.
        ((Barrier)allStarted!).SignalAndWait();
        Interlocked.Increment(ref s_added);
    }
}
