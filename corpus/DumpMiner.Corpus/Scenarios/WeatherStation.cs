// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace DumpMiner.Corpus.Scenarios.Weather;

/// <summary>The live readings of one weather station, which a thread receives and stores for every station.</summary>
internal sealed class StationFeed
{
    private static readonly Lock Gate = new();
    private static readonly Dictionary<int, double> Latest = [];

    private readonly Receiver _receiver = new();

    // The defect: closing the socket waits until its receiver lets go of it, while the lock that the receiver needs
    // next is held.
    ~StationFeed()
    {
        lock (Gate)
        {
            Latest.Clear();
            _receiver.Close();
        }
    }

    public Thread Start()
    {
        Thread thread = ScenarioContext.StartThread("StationReceiver", _receiver.Run);
        _receiver.Running.Wait();
        return thread;
    }

    /// <summary>Uses the socket's handle for as long as it runs, as code that calls a native library with it does.</summary>
    private sealed class Receiver
    {
        private readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);

        public ManualResetEventSlim Running { get; } = new();

        public void Close() => _socket.Dispose();

        public void Run()
        {
            bool held = false;
            _socket.SafeHandle.DangerousAddRef(ref held);
            try
            {
                for (int reading = 0; !_socket.SafeHandle.IsClosed; reading++)
                {
                    lock (Gate)
                    {
                        Latest[reading % 24] = reading;
                    }

                    Running.Set();
                    Thread.Sleep(1);
                }
            }
            finally
            {
                if (held)
                {
                    _socket.SafeHandle.DangerousRelease();
                }
            }
        }
    }
}

/// <summary>The stored readings of every station: one SQLite connection, which lets one thread in at a time.</summary>
internal sealed class ReadingArchive
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public ReadingArchive()
    {
        _connection.Open();
        _connection.CreateFunction("station_name", (long _) =>
        {
            ReportRunning.Set();
            Never.Wait();
            return "";
        });
    }

    public ManualResetEventSlim ReportRunning { get; } = new();

    private ManualResetEventSlim Never { get; } = new();

    public ReadingCursor Open()
    {
        raw.sqlite3_prepare_v2(_connection.Handle!, "SELECT 1", out sqlite3_stmt statement);
        return new ReadingCursor(statement);
    }

    /// <summary>Runs a query that does not end, for all of which SQLite holds the connection's lock.</summary>
    public void WriteReport()
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = "SELECT station_name(1)";
        command.ExecuteScalar();
    }
}

/// <summary>A prepared statement of the archive.</summary>
internal sealed class ReadingCursor(sqlite3_stmt statement)
{
    private readonly sqlite3_stmt _statement = statement;

    public static ManualResetEventSlim FinalizerStarted { get; } = new();

    // The defect: SQLite's clean-up of a statement waits for the connection's lock, which a query holds until it ends.
    ~ReadingCursor()
    {
        FinalizerStarted.Set();
        _statement.Dispose();
    }
}

/// <summary>A device whose finalizer shuts it down through its native driver.</summary>
internal interface IDriverHandle
{
    /// <summary>How many are shut down.</summary>
    static abstract int Closed { get; }

    /// <summary>The innermost method while the finalizer is in the operating system's own sleep, where it spends its time.</summary>
    static abstract string NativeMethod { get; }
}

/// <summary>A sensor on a slow bus, whose native driver sleeps while the sensor shuts down.</summary>
internal sealed partial class SensorHandle : IDriverHandle
{
    private const int ShutdownMilliseconds = 20;

    private static int s_closed;

    public static int Closed => Volatile.Read(ref s_closed);

    public static string NativeMethod => OperatingSystem.IsWindows()
        ? "DumpMiner.Corpus.Scenarios.Weather.SensorHandle.SleepWindows"
        : "DumpMiner.Corpus.Scenarios.Weather.SensorHandle.SleepUnix";

    ~SensorHandle()
    {
        // Slow, not blocked: every sensor takes a while, then is off.
        if (OperatingSystem.IsWindows())
        {
            SleepWindows(ShutdownMilliseconds);
        }
        else
        {
            _ = SleepUnix(ShutdownMilliseconds * 1000);
        }

        Interlocked.Increment(ref s_closed);
    }

    [LibraryImport("libc", EntryPoint = "usleep")]
    private static partial int SleepUnix(uint microseconds);

    [LibraryImport("kernel32", EntryPoint = "Sleep")]
    private static partial void SleepWindows(uint milliseconds);
}

/// <summary>A probe on the bus of the <see cref="SensorHandle"/>, whose driver is called as if it answered at once.</summary>
internal sealed partial class ProbeHandle : IDriverHandle
{
    private const int ShutdownMilliseconds = 20;

    private static int s_closed;

    public static int Closed => Volatile.Read(ref s_closed);

    public static string NativeMethod => OperatingSystem.IsWindows()
        ? "DumpMiner.Corpus.Scenarios.Weather.ProbeHandle.ShutDownWindows"
        : "DumpMiner.Corpus.Scenarios.Weather.ProbeHandle.ShutDownUnix";

    ~ProbeHandle()
    {
        if (OperatingSystem.IsWindows())
        {
            ShutDownWindows();
        }
        else
        {
            ShutDownUnix();
        }

        Interlocked.Increment(ref s_closed);
    }

    // The runtime loads the library of such a call when it compiles the method that makes it, so each has its own.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ShutDownUnix() => _ = SleepUnix(ShutdownMilliseconds * 1000);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ShutDownWindows() => SleepWindows(ShutdownMilliseconds);

    // The defect: the attribute is for calls that take less than a microsecond. A garbage collection waits for this one.
    [SuppressGCTransition]
    [LibraryImport("libc", EntryPoint = "usleep")]
    private static partial int SleepUnix(uint microseconds);

    [SuppressGCTransition]
    [LibraryImport("kernel32", EntryPoint = "Sleep")]
    private static partial void SleepWindows(uint milliseconds);
}

/// <summary>A rain gauge that is reached over the network and is told when nobody needs it any more.</summary>
internal sealed class RainGauge
{
    private static readonly Lazy<TcpListener> Gauges = new(static () =>
    {
        var gauges = new TcpListener(IPAddress.Loopback, 0);
        gauges.Start();
        return gauges;
    });

    private static readonly List<Socket> Accepted = [];
    private readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };

    public RainGauge()
    {
        _socket.Connect((IPEndPoint)Gauges.Value.LocalEndpoint);
        Accepted.Add(Gauges.Value.AcceptSocket());

        // The socket's own finalizer must not run before this object's.
        GC.SuppressFinalize(_socket);
        GC.SuppressFinalize(_socket.SafeHandle);
    }

    // The defect: a gauge that went out of order never answers, and nothing limits the wait.
    ~RainGauge()
    {
        _socket.Send("OFF\n"u8);
        Goodbye.Set();
        var answer = new byte[16];
        _socket.Receive(answer);
        _socket.Dispose();
    }

    /// <summary>A finalizer told its gauge, and is about to wait for the answer.</summary>
    public static ManualResetEventSlim Goodbye { get; } = new();
}

/// <summary>A chart of readings; it has a finalizer, so it waits for the finalizer thread.</summary>
internal sealed class ReadingChart
{
    private static int s_freed;

    ~ReadingChart() => Interlocked.Increment(ref s_freed);
}
