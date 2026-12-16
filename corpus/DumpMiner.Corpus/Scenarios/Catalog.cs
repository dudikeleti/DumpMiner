// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Catalog;

internal sealed class ProductImage(string sku)
{
    public const int ThumbnailSize = 2048;

    public string Sku { get; } = sku;

    public byte[] Thumbnail { get; } = new byte[ThumbnailSize];
}

internal sealed class CatalogService
{
    public static readonly CatalogService Instance = new();

    // The defect: an image is cached for every product ever shown, and the catalog keeps growing.
    private readonly Dictionary<string, ProductImage> _images = new(StringComparer.Ordinal);

    public int CachedImages => _images.Count;

    public ProductImage Image(string sku)
    {
        if (!_images.TryGetValue(sku, out ProductImage? image))
        {
            image = new ProductImage(sku);
            _images.Add(sku, image);
        }

        return image;
    }
}

internal sealed class Category(string name)
{
    public string Name { get; } = name;

    public Category? Parent { get; set; }
}

/// <summary>Renders the trail of parent categories shown above a product, such as "Outdoor > Camping > Tents".</summary>
internal static class Breadcrumbs
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Trail(Category category) => Prefix(category) + category.Name;

    // The defect: the walk up the tree trusts it to end at a root, but a category moved under its own child makes a cycle.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string Prefix(Category category) => category.Parent is { } parent ? Trail(parent) + " > " : string.Empty;
}
