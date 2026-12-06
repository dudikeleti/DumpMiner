// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Connections;

/// <summary>A server that gives every client connection a thread of its own, which waits for the client's next message.</summary>
internal sealed class ConnectionServer
{
    /// <summary>Each connection thread's stack: smaller than the default, as servers with a thread per connection set it.</summary>
    public const int StackBytes = 512 * 1024;

    private readonly ManualResetEventSlim _shutdown = new();
    private readonly List<Thread> _threads = [];
    private int _waiting;

    public IReadOnlyList<Thread> Threads => _threads;

    public int Waiting => Volatile.Read(ref _waiting);

    public void Accept(int clients)
    {
        for (int i = 0; i < clients; i++)
        {
            var connection = new ClientConnection(i + 1);
            var thread = new Thread(() => Serve(connection), StackBytes) { Name = $"Client {connection.Id}", IsBackground = true };
            _threads.Add(thread);
            thread.Start();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Serve(ClientConnection connection)
    {
        Interlocked.Increment(ref _waiting);

        // The clients are idle: none sends a message before the server shuts down.
        _shutdown.Wait();
        GC.KeepAlive(connection);
    }
}

internal sealed class ClientConnection(int id)
{
    public int Id { get; } = id;
}
