// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Threading.Channels;
using System.Threading.Tasks.Dataflow;

namespace DumpMiner.Corpus.Scenarios.Kitchen;

/// <summary>An order as the till sends it, with a picture of the ticket.</summary>
internal sealed class Ticket(int number)
{
    public const int PictureSize = 8 * 1024;

    private readonly byte[] _picture = new byte[PictureSize];

    public int Number { get; } = number;

    public int Read() => _picture[0];
}

/// <summary>Where tickets wait for the cooks, without a limit in <see cref="WithoutLimit"/>.</summary>
internal sealed class Pass(Channel<Ticket> hot, BlockingCollection<Ticket> cold, BufferBlock<Ticket> desserts)
{
    public static Pass? Open { get; set; }

    private readonly Channel<Ticket> _hot = hot;
    private readonly BlockingCollection<Ticket> _cold = cold;
    private readonly BufferBlock<Ticket> _desserts = desserts;

    public static Pass WithoutLimit() => new(Channel.CreateUnbounded<Ticket>(), [], new BufferBlock<Ticket>());

    public static Pass WithLimit(int limit) =>
        new(Channel.CreateBounded<Ticket>(limit), new BlockingCollection<Ticket>(limit), new BufferBlock<Ticket>(new DataflowBlockOptions { BoundedCapacity = limit }));

    /// <summary>Puts a ticket in each queue; false when one has no room for it.</summary>
    public bool Order(int number) =>
        _hot.Writer.TryWrite(new Ticket(number)) & _cold.TryAdd(new Ticket(number)) & _desserts.Post(new Ticket(number));

    /// <summary>Cooks one ticket of each queue.</summary>
    public int Cook() =>
        (_hot.Reader.TryRead(out Ticket? hot) ? hot.Read() : 0) + (_cold.TryTake(out Ticket? cold) ? cold.Read() : 0) + (_desserts.TryReceive(out Ticket? dessert) ? dessert.Read() : 0);
}
