// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Net.Sockets;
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

/// <summary>A sensor on a slow bus, whose native driver sleeps while the sensor shuts down.</summary>
internal sealed partial class SensorHandle
{
    private const int ShutdownMilliseconds = 20;

    private static int s_closed;

    public static int Closed => Volatile.Read(ref s_closed);

    /// <summary>The operating system's own sleep, in which the finalizer spends its time.</summary>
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

/// <summary>A chart of readings; it has a finalizer, so it waits for the finalizer thread.</summary>
internal sealed class ReadingChart
{
    private static int s_freed;

    ~ReadingChart() => Interlocked.Increment(ref s_freed);
}
