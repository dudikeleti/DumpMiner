// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Corpus.Scenarios.Prices;

/// <summary>What a shop shows of a product.</summary>
internal sealed class Offer(int product)
{
    public const int PictureSize = 8 * 1024;

    private readonly byte[] _picture = new byte[PictureSize];

    public int Product { get; } = product;

    public int Read() => _picture[0];
}

/// <summary>All offers as they were at the last refresh. A refresh fills new tables and puts them in place of the old ones.</summary>
internal sealed class OfferBoard
{
    private Dictionary<int, Offer> _offers = [];
    private List<Offer> _newest = [];

    public static OfferBoard Current { get; } = new();

    public int Count => _offers.Count;

    public int Newest => _newest.Count;

    public Offer? Find(int product) => _offers.GetValueOrDefault(product);

    public void Refresh(int products)
    {
        var offers = new Dictionary<int, Offer>(products);
        for (int i = 0; i < products; i++)
        {
            offers.Add(i, new Offer(i));
        }

        _offers = offers;
    }

    public void RefreshNewest(int products) =>
        _ = Interlocked.Exchange(ref _newest, [.. Enumerable.Range(0, products).Select(static i => new Offer(i))]);
}

/// <summary>A cache of two generations: when the young one is full, it becomes the old one, and the old one is dropped.</summary>
internal sealed class RecentOffers(int limit)
{
    private Dictionary<int, Offer> _young = [];
    private Dictionary<int, Offer> _old = [];

    public static RecentOffers? Current { get; set; }

    public int Young => _young.Count;

    public int Old => _old.Count;

    public Offer Get(int product)
    {
        if (_young.TryGetValue(product, out Offer? offer))
        {
            return offer;
        }

        if (!_old.TryGetValue(product, out offer))
        {
            offer = new Offer(product);
        }

        if (_young.Count == limit)
        {
            _old = _young;
            _young = [];
        }

        _young.Add(product, offer);
        return offer;
    }
}
