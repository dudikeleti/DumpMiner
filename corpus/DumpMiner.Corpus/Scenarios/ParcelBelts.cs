// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Threading.Tasks.Dataflow;

namespace DumpMiner.Corpus.Scenarios.Belts;

/// <summary>A parcel on its way through the sorting hall.</summary>
internal sealed record Parcel(int Number, string Zone);

/// <summary>A belt that hands parcels to the chutes of their zones, in order.</summary>
internal sealed class Belt
{
    private readonly BufferBlock<Parcel> _parcels = new(new DataflowBlockOptions { BoundedCapacity = 20 });
    private readonly ActionBlock<Parcel> _north;
    private readonly ActionBlock<Parcel> _south;

    /// <param name="load">How long a chute takes to load a parcel.</param>
    /// <param name="chuteCapacity">The parcels that fit into a chute.</param>
    public Belt(TimeSpan load, int chuteCapacity)
    {
        var chute = new ExecutionDataflowBlockOptions { BoundedCapacity = chuteCapacity };
        _north = new ActionBlock<Parcel>(_ => Task.Delay(load), chute);
        _south = new ActionBlock<Parcel>(_ => Task.Delay(load), chute);

        // The defect: a parcel for a zone without a chute is taken by neither, and every parcel after it waits behind it.
        _parcels.LinkTo(_north, new DataflowLinkOptions { PropagateCompletion = true }, static p => p.Zone == "north");
        _parcels.LinkTo(_south, new DataflowLinkOptions { PropagateCompletion = true }, static p => p.Zone == "south");
    }

    /// <summary>The belts of the hall.</summary>
    public static List<Belt> All { get; } = [];

    /// <summary>The deliveries that are put on a belt.</summary>
    public static List<Task> InFlight { get; } = [];

    public int Waiting => _parcels.Count;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public async Task PutAsync(int delivery, IReadOnlyList<string> zones)
    {
        for (int i = 0; i < zones.Count; i++)
        {
            await _parcels.SendAsync(new Parcel((delivery * 1000) + i, zones[i])).ConfigureAwait(false);
        }
    }
}

/// <summary>A scale that answers a line of text with another one.</summary>
internal sealed class ScaleLink
{
    // The scales' ends of the links. They get a line, and are slow to answer it.
    private static readonly List<Socket> Scales = [];
    private static TcpListener? s_scales;

    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;

    private ScaleLink(TcpClient client, bool autoFlush)
    {
        _reader = new StreamReader(client.GetStream());
        _writer = new StreamWriter(client.GetStream()) { AutoFlush = autoFlush };
    }

    /// <summary>The links that are open.</summary>
    public static List<ScaleLink> All { get; } = [];

    /// <summary>The weighings that wait for their scale.</summary>
    public static List<Task> InFlight { get; } = [];

    public static ScaleLink Open(bool autoFlush)
    {
        if (s_scales is null)
        {
            s_scales = new TcpListener(IPAddress.Loopback, 0);
            s_scales.Start();
        }

        var client = new TcpClient();
        client.Connect((IPEndPoint)s_scales.LocalEndpoint);
        Scales.Add(s_scales.AcceptSocket());
        var link = new ScaleLink(client, autoFlush);
        All.Add(link);
        return link;
    }

    // The defect, unless the writer flushes by itself: the question never leaves the writer, so no answer comes.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public async Task<string?> WeighAsync(int parcel)
    {
        await _writer.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"WEIGH {parcel}")).ConfigureAwait(false);
        return await _reader.ReadLineAsync().ConfigureAwait(false);
    }
}
