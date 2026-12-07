// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Connections;

/// <summary>A server that gives every client connection a thread of its own, which waits for the client's next message.</summary>
internal sealed class ConnectionServer
{
    /// <summary>Each connection thread's stack: smaller than the default, as servers with a thread per connection set it.</summary>
    public const int StackBytes = 512 * 1024;

    // Request state that a web framework keeps in async locals, such as the culture, the user and a logging scope.
    private static readonly AsyncLocal<int>[] RequestState = [.. Enumerable.Range(0, 20).Select(static _ => new AsyncLocal<int>())];

    private readonly ManualResetEventSlim _shutdown = new();
    private readonly List<Thread> _threads = [];
    private readonly ConcurrentDictionary<int, ConnectionTrace> _traces = new();
    private int _waiting;

    public IReadOnlyList<Thread> Threads => _threads;

    /// <summary>The activity current on each connection thread, by managed thread ID, added before the thread waits.</summary>
    public IReadOnlyDictionary<int, ConnectionTrace> Traces => _traces;

    public int Waiting => Volatile.Read(ref _waiting);

    public void Accept(int clients)
    {
        // A client with an odd ID continues the trace of the request that opened it, and each request opened two
        // connections: clients 1 and 3 work for one trace, 5 and 7 for another, and so on.
        ActivityContext request = default;
        for (int i = 0; i < clients; i++)
        {
            int id = i + 1;
            if (id % 4 == 1)
            {
                request = new ActivityContext(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(), ActivityTraceFlags.None);
            }

            var connection = new ClientConnection(id, id % 2 == 1 ? request : null);
            var thread = new Thread(() => Serve(connection), StackBytes) { Name = $"Client {connection.Id}", IsBackground = true };
            _threads.Add(thread);
            thread.Start();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Serve(ClientConnection connection)
    {
        // The current activity is one of several async locals: 3, 7 or 21 for most clients, which the runtime keeps in
        // fields, an array or a dictionary, and 1 for the others.
        int requestState = (connection.Id % 4) switch { 1 => 2, 2 => 6, 0 => 20, _ => 0 };
        foreach (AsyncLocal<int> state in RequestState.AsSpan(0, requestState))
        {
            state.Value = connection.Id;
        }

        // A client that sent its trace sent it as a traceparent header, which the server passes on as text, as ASP.NET Core
        // does, or as a parsed context: every other request. For a client that sent no trace, the server starts one and
        // reads the message in a child activity. Every tenth client's activities have hierarchical IDs, which an older
        // client library would use: those have no W3C trace ID.
        bool w3c = connection.Id % 10 != 0;
        using var serve = new Activity("Serve connection").SetIdFormat(w3c ? ActivityIdFormat.W3C : ActivityIdFormat.Hierarchical);
        if (connection.Request is { } request && (connection.Id - 1) / 4 % 2 == 0)
        {
            serve.SetParentId($"00-{request.TraceId.ToHexString()}-{request.SpanId.ToHexString()}-00");
        }
        else if (connection.Request is { } context)
        {
            serve.SetParentId(context.TraceId, context.SpanId);
        }

        serve.Start();
        using Activity? read = connection.Request is null ? new Activity("Read message").Start() : null;

        // The parent's span comes from what the server knows, not from Activity.ParentSpanId, which would store it in the
        // activity on first use and so change what the dump shows.
        string? parentSpanId = !w3c ? null : read is not null ? serve.SpanId.ToHexString() : connection.Request?.SpanId.ToHexString();
        _traces[Environment.CurrentManagedThreadId] = new ConnectionTrace(Activity.Current!, parentSpanId, 1 + requestState);
        Interlocked.Increment(ref _waiting);

        // The clients are idle: none sends a message before the server shuts down.
        _shutdown.Wait();
        GC.KeepAlive(connection);
    }
}

/// <summary>The activity current on a connection thread.</summary>
/// <param name="Activity">The current activity.</param>
/// <param name="ParentSpanId">The span ID of its parent, when it has W3C IDs and a parent.</param>
/// <param name="AsyncLocals">How many async locals the thread holds, the activity included.</param>
internal sealed record ConnectionTrace(Activity Activity, string? ParentSpanId, int AsyncLocals);

/// <param name="id">The client's number, from 1.</param>
/// <param name="request">The trace context the client sent, if any.</param>
internal sealed class ClientConnection(int id, ActivityContext? request)
{
    public int Id { get; } = id;

    public ActivityContext? Request { get; } = request;
}
