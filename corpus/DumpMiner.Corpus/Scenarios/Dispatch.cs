// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Dispatch;

/// <summary>Bookings that wait for a carrier to confirm them by polling the carrier's status.</summary>
internal static class CarrierBookings
{
    // The carrier never confirms.
    private static readonly CancellationTokenSource Confirmed = new();
    private static int s_polling;

    /// <summary>The bookings that started to poll.</summary>
    public static int Polling => Volatile.Read(ref s_polling);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void AwaitConfirmation(object? booking)
    {
        Interlocked.Increment(ref s_polling);

        // The defect: the work item sleeps between polls instead of awaiting Task.Delay, so it holds its pool thread
        // for as long as the carrier takes.
        while (!Confirmed.IsCancellationRequested)
        {
            Thread.Sleep(250);
        }
    }
}

/// <summary>
/// A warehouse service on the loopback interface that accepts connections and reads nothing from them: it never
/// answers, as a service does that hangs on a lock of its own. A dedicated thread accepts, so no pool thread does.
/// </summary>
internal sealed class MuteWarehouse
{
    // The connections stay open until the process ends.
    private readonly List<Socket> _accepted = [];
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    public MuteWarehouse()
    {
        _listener.Start();
        ScenarioContext.StartThread("Warehouse service", Accept);
    }

    public IPEndPoint EndPoint => (IPEndPoint)_listener.LocalEndpoint;

    private void Accept()
    {
        while (true)
        {
            Socket socket = _listener.AcceptSocket();
            lock (_accepted)
            {
                _accepted.Add(socket);
            }
        }
    }
}

/// <summary>Reserves stock over the warehouse's socket protocol, a request and its reply on a new connection.</summary>
internal static class StockReservations
{
    private static int s_waiting;

    /// <summary>The reservations that sent their request and wait for the reply.</summary>
    public static int Waiting => Volatile.Read(ref s_waiting);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Reserve(object? warehouse)
    {
        using var client = new TcpClient();
        client.Connect((IPEndPoint)warehouse!);
        NetworkStream stream = client.GetStream();
        stream.Write("RESERVE SKU-1042 1\n"u8);
        Interlocked.Increment(ref s_waiting);

        // The defect: a synchronous read on a pool thread, which holds the thread until the warehouse answers.
        Span<byte> reply = stackalloc byte[64];
        _ = stream.Read(reply);
    }
}

/// <summary>Reads barcodes from a scanner's driver, which writes them into an anonymous pipe.</summary>
internal static class ScannerFeed
{
    // The driver's ends of the pipes: open, so a read waits for data instead of ending, and never written.
    private static readonly List<AnonymousPipeServerStream> Pipes = [];
    private static int s_waiting;

    /// <summary>The reads that wait for a barcode.</summary>
    public static int Waiting => Volatile.Read(ref s_waiting);

    /// <summary>A pipe whose driver never writes, kept open until the process ends.</summary>
    public static AnonymousPipeClientStream Open()
    {
        var driver = new AnonymousPipeServerStream(PipeDirection.Out);
        lock (Pipes)
        {
            Pipes.Add(driver);
        }

        return new AnonymousPipeClientStream(PipeDirection.In, driver.ClientSafePipeHandle);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ReadScan(object? scanner)
    {
        var pipe = (AnonymousPipeClientStream)scanner!;
        Interlocked.Increment(ref s_waiting);

        // The same defect: a synchronous read of the pipe on a pool thread.
        Span<byte> barcode = stackalloc byte[32];
        _ = pipe.Read(barcode);
    }
}

/// <summary>Plans delivery routes: work that only computes, for as long as the plan takes.</summary>
internal static class RoutePlanner
{
    // The plans never converge.
    private static readonly CancellationTokenSource Converged = new();
    private static int s_planning;

    /// <summary>The plans being computed.</summary>
    public static int Planning => Volatile.Read(ref s_planning);

    // The loop is all in Plan, so a thread that runs it is always caught in Plan.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Plan(object? route)
    {
        Interlocked.Increment(ref s_planning);
        ulong cost = (ulong)(route?.GetHashCode() ?? 1);
        while (!Converged.IsCancellationRequested)
        {
            cost = (cost * 6364136223846793005UL) + 1442695040888963407UL;
        }

        GC.KeepAlive(cost);
    }
}

/// <summary>
/// Consumers of the warehouse's event stream, each started on a pool thread that it keeps for as long as the stream
/// lasts, reading it synchronously.
/// </summary>
internal static class StockEventConsumers
{
    private static int s_reading;

    /// <summary>The consumers that wait for the next event.</summary>
    public static int Reading => Volatile.Read(ref s_reading);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Consume(object? warehouse)
    {
        using var client = new TcpClient();
        client.Connect((IPEndPoint)warehouse!);
        NetworkStream stream = client.GetStream();
        stream.Write("SUBSCRIBE stock-levels\n"u8);
        Interlocked.Increment(ref s_reading);
        Span<byte> message = stackalloc byte[256];
        while (stream.Read(message) > 0)
        {
        }
    }
}

/// <summary>Checks the health of the warehouse link every few seconds, from a pool thread it keeps.</summary>
internal static class LinkHealth
{
    private static int s_polling;

    /// <summary>Whether the poller started.</summary>
    public static int Polling => Volatile.Read(ref s_polling);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Poll(object? state)
    {
        Interlocked.Increment(ref s_polling);
        while (true)
        {
            Thread.Sleep(2000);
        }
    }
}
