// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Net.Sockets;

namespace DumpMiner.Corpus.Scenarios.Weighbridges;

/// <summary>Receives the weights that the weighbridges of a depot send, each over a connection of its own.</summary>
internal sealed class WeightReceiver
{
    // More reads than a bridge that sends one weight can cause.
    private const int ReadsOfALoop = 1_000;

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly int[] _reads;
    private int _connected;
    private long _bytes;

    public WeightReceiver(int bridges)
    {
        _reads = new int[bridges];
        _listener.Start();
    }

    /// <summary>The bridges whose loop reads again and again although nothing comes.</summary>
    public int Spinning => Enumerable.Range(0, _reads.Length).Count(i => Volatile.Read(ref _reads[i]) > ReadsOfALoop);

    /// <summary>The bytes that the bridges sent.</summary>
    public long Bytes => Interlocked.Read(ref _bytes);

    public EndPoint Address => _listener.LocalEndpoint;

    public async Task AcceptAsync()
    {
        while (_connected < _reads.Length)
        {
            TcpClient bridge = await _listener.AcceptTcpClientAsync();
            int number = _connected++;
            _ = Task.Run(() => ReceiveAsync(bridge, number));
        }
    }

    // The defect: a read of 0 bytes means that the other side has closed the connection, and Connected stays true.
    private async Task ReceiveAsync(TcpClient bridge, int number)
    {
        byte[] buffer = new byte[256];
        NetworkStream stream = bridge.GetStream();
        while (bridge.Connected)
        {
            int length = await stream.ReadAsync(buffer);
            Interlocked.Add(ref _bytes, length);
            Volatile.Write(ref _reads[number], _reads[number] + 1);
        }
    }
}
