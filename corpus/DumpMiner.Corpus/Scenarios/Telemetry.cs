// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;

namespace DumpMiner.Corpus.Scenarios.Telemetry;

internal sealed class RequestSummary(long id, string route, int items)
{
    public long Id { get; } = id;

    public string Route { get; } = route;

    public int Items { get; } = items;
}

/// <summary>Handles requests and keeps a summary of the most recent ones in a ring of fixed size.</summary>
internal static class RequestProcessor
{
    public const int Kept = 1000;

    private static readonly RequestSummary?[] Recent = new RequestSummary?[Kept];
    private static long _handled;

    public static long Handled => _handled;

    public static void Handle()
    {
        long id = _handled++;
        // Work that only lives while the request is handled.
        List<string> items = [.. Enumerable.Range(0, 8).Select(i => string.Create(CultureInfo.InvariantCulture, $"item-{id}-{i}"))];
        string route = string.Create(CultureInfo.InvariantCulture, $"/orders/{id % 97}");
        Recent[id % Kept] = new RequestSummary(id, route, items.Count);
    }
}

/// <summary>Builds and drops work buffers: allocates a lot and keeps none of it.</summary>
internal static class BatchEncoder
{
    public const int SmallObjects = 20_000;
    public const int SmallObjectBytes = 256;
    public const int LargeBuffers = 16;
    public const int LargeBufferBytes = 256 * 1024;

    public static int Checksum { get; private set; }

    public static void EncodeBatch()
    {
        for (int i = 0; i < SmallObjects; i++)
        {
            var chunk = new byte[SmallObjectBytes];
            chunk[0] = (byte)i;
            Checksum += chunk[0];
        }

        for (int i = 0; i < LargeBuffers; i++)
        {
            var buffer = new byte[LargeBufferBytes];
            buffer[^1] = (byte)i;
            Checksum += buffer[^1];
        }
    }
}
