// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;

namespace DumpMiner.Corpus.Scenarios.Forecasts;

/// <summary>A station did not answer, or answered with something that is no forecast.</summary>
internal sealed class StationException(string message, bool transient) : Exception(message)
{
    public bool Transient { get; } = transient;
}

/// <summary>Asks a weather station for its forecast, and asks again later when it does not answer.</summary>
internal static class StationLink
{
    public static void Follow(string station, CountdownEvent waiting, ManualResetEventSlim next)
    {
        while (true)
        {
            try
            {
                Ask(station);
            }
            catch (StationException e) when (e.Transient)
            {
                waiting.Signal();
                next.Wait();
            }
        }
    }

    private static void Ask(string station) => throw new StationException($"{station} does not answer.", transient: true);
}

/// <summary>Sends a forecast to the printer of a newspaper, which needs the end of a page before it takes another job.</summary>
internal sealed class PrintJob(ManualResetEventSlim ending, ManualResetEventSlim ended) : IDisposable
{
    public static void Print(string forecast, ManualResetEventSlim ending, ManualResetEventSlim ended)
    {
        try
        {
            using var job = new PrintJob(ending, ended);
            job.Write(forecast);
        }
        catch (StationException)
        {
            Interlocked.Increment(ref s_failed);
        }
    }

    private static int s_failed;
    private int _written;

    public void Write(string forecast)
    {
        if (forecast.Length == 0)
        {
            throw new StationException("The forecast is empty.", transient: false);
        }

        _written += forecast.Length;
    }

    public void Dispose()
    {
        ending.Set();
        ended.Wait();
    }
}

/// <summary>Downloads the map of a forecast from the first mirror that has it.</summary>
internal static class MapDownload
{
    public static void Run(string[] mirrors, ManualResetEventSlim reporting, ManualResetEventSlim reported)
    {
        try
        {
            Fetch(mirrors, 0);
        }
        catch (StationException e) when (Report(e, reporting, reported))
        {
            // Every mirror failed, and the report says so.
        }
    }

    // The catch block of one mirror's failure tries the next mirror; the last one's failure is for the caller.
    private static byte[] Fetch(string[] mirrors, int index)
    {
        try
        {
            return Download(mirrors[index]);
        }
        catch (StationException) when (index + 1 < mirrors.Length)
        {
            return Fetch(mirrors, index + 1);
        }
    }

    private static byte[] Download(string mirror) => throw new StationException($"{mirror} has no map.", transient: false);

    // Runs while the runtime still looks for a catch block that takes the exception.
    private static bool Report(StationException failure, ManualResetEventSlim reporting, ManualResetEventSlim reported)
    {
        GC.KeepAlive(failure);
        reporting.Set();
        reported.Wait();
        return true;
    }
}

/// <summary>Publishes forecasts, one after the other.</summary>
internal sealed class ForecastPublisher
{
    private readonly BlockingCollection<string> _forecasts = [];
    private int _published;

    public void Add(string forecast) => _forecasts.Add(forecast);

    // Notes how far it came and throws the exception again, which nothing further out catches.
    public void Run()
    {
        try
        {
            foreach (string forecast in _forecasts.GetConsumingEnumerable())
            {
                Publish(forecast);
                _published++;
            }
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"The publisher stops after {_published} forecasts: {e.Message}");
            throw;
        }
    }

    private static void Publish(string forecast)
    {
        if (!forecast.Contains(':', StringComparison.Ordinal))
        {
            throw new StationException($"'{forecast}' names no station.", transient: false);
        }
    }
}
