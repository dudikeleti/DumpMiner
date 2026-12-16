// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Networking;

/// <summary>A relay that accepts its clients on dedicated threads, each blocked in the operating system until one connects.</summary>
internal sealed class RelayServer : IDisposable
{
    private readonly Socket _listener = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
    private readonly List<Thread> _threads = [];
    private int _accepting;

    public IReadOnlyList<Thread> Threads => _threads;

    /// <summary>The threads that reached their call to accept a client.</summary>
    public int Accepting => Volatile.Read(ref _accepting);

    public void Start(int acceptors)
    {
        _listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        _listener.Listen();
        for (int i = 0; i < acceptors; i++)
        {
            var thread = new Thread(AcceptClients) { Name = $"Relay acceptor {i + 1}", IsBackground = true };
            _threads.Add(thread);
            thread.Start();
        }
    }

    public void Dispose() => _listener.Dispose();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AcceptClients()
    {
        Interlocked.Increment(ref _accepting);
        while (true)
        {
            using Socket client = _listener.Accept();
            client.Shutdown(SocketShutdown.Both);
        }
    }
}
