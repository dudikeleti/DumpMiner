// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Corpus.Scenarios.PhotoLab;

/// <summary>The thumbnails of the lab's pictures in one pixel format, which it keeps to show them again.</summary>
internal static class Thumbnails<TPixel>
    where TPixel : struct
{
    public static readonly TPixel[][] Kept = new TPixel[Lab.Pictures][];
}

/// <summary>What the lab knows of its pictures, by their number. The defect: nothing is ever taken out.</summary>
internal static class Details<TDetail>
{
    public static readonly Dictionary<int, TDetail> Known = [];
}

/// <summary>A photo lab that develops pictures, in color and in gray.</summary>
internal static class Lab
{
    public const int Pictures = 72;
    public const int ThumbnailBytes = 256 * 1024;
    public const int Profiles = 2_304;
    public const int ProfileBytes = 8 * 1024;

    public static void Develop()
    {
        for (int i = 0; i < Pictures; i++)
        {
            var color = new ColorPixel[ThumbnailBytes / sizeof(uint)];
            color[0] = new ColorPixel((uint)i);
            Thumbnails<ColorPixel>.Kept[i] = color;
            var gray = new GrayPixel[ThumbnailBytes / sizeof(ushort)];
            gray[0] = new GrayPixel((ushort)i);
            Thumbnails<GrayPixel>.Kept[i] = gray;
        }

        for (int i = 0; i < Profiles; i++)
        {
            Details<byte[]>.Known.Add(i, new byte[ProfileBytes]);
        }
    }
}

internal readonly struct ColorPixel(uint rgba)
{
    public uint Rgba { get; } = rgba;
}

internal readonly struct GrayPixel(ushort light)
{
    public ushort Light { get; } = light;
}
