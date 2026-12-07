// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Printing;

/// <summary>A print spooler thread that keeps the pages it renders, in a field of its own thread.</summary>
internal sealed class PrintSpooler
{
    public const int PagePixels = 256 * 256;

    public static readonly int PageBytes = PagePixels * Unsafe.SizeOf<Rgba32>();

    // Each spooler thread keeps the pages of its largest job, to render the next one into them.
    [ThreadStatic]
    private static Rgba32[][]? t_pages;

    // What the thread printed last, for a status query.
    [ThreadStatic]
    private static (string Title, int Pages) t_lastJob;

    private readonly ManualResetEventSlim _shutdown = new();
    private readonly PageRenderer<Rgba32> _renderer = new(new Rgba32[256]);
    private int _printed;

    /// <param name="name">The spooler thread's name.</param>
    /// <param name="pages">How many pages the first job prints.</param>
    /// <param name="waitForNextJob">Whether the thread waits for another job after the first, or exits.</param>
    public PrintSpooler(string name, int pages, bool waitForNextJob)
    {
        Thread = new Thread(() => Run(pages, waitForNextJob)) { Name = name, IsBackground = true };
        Thread.Start();
    }

    public Thread Thread { get; }

    public int Printed => Volatile.Read(ref _printed);

    /// <summary>The title and page count of the last job the calling thread printed.</summary>
    public static (string Title, int Pages) LastJob => t_lastJob;

    private void Run(int pages, bool waitForNextJob)
    {
        _renderer.Prepare();
        Print(pages);

        // A spooler that waits for the next job holds the buffers of the last ones; one that exits leaves them to
        // the GC.
        if (waitForNextJob)
        {
            _shutdown.Wait();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Print(int pages)
    {
        PrintJob<Rgba32> job = PrintJob<Rgba32>.Rent();
        Rgba32[][] rendered = t_pages is { } kept && kept.Length >= pages ? kept : t_pages = new Rgba32[pages][];
        for (int i = 0; i < pages; i++)
        {
            Rgba32[] page = rendered[i] ??= new Rgba32[PagePixels];
            page[0] = new Rgba32((byte)i, 0, 0, byte.MaxValue);
            page[1] = GlyphCache<Rgba32>.Glyph((char)('A' + (i % 26)))[0];
            Interlocked.Increment(ref _printed);
        }

        job.Return();
        t_lastJob = (string.Concat(Thread.CurrentThread.Name, " job"), pages);
    }
}

/// <summary>A print job of one pixel format, which each thread that prints reuses for its next job.</summary>
internal sealed class PrintJob<TPixel>
    where TPixel : unmanaged
{
    // Between jobs the thread's value is the only reference to the job, as with a pooled async state machine box.
    [ThreadStatic]
    private static PrintJob<TPixel>? t_reusable;

    public TPixel[] Margins { get; } = new TPixel[64];

    public static PrintJob<TPixel> Rent()
    {
        PrintJob<TPixel> job = t_reusable ?? new();
        t_reusable = null;
        return job;
    }

    public void Return() => t_reusable = this;
}

/// <summary>The glyphs each thread has rendered in one pixel format.</summary>
internal static class GlyphCache<TPixel>
    where TPixel : unmanaged
{
    // No object of this static class exists, so a dump does not tell which type the thread's value belongs to.
    [ThreadStatic]
    private static Dictionary<char, TPixel[]>? t_glyphs;

    public static TPixel[] Glyph(char character)
    {
        Dictionary<char, TPixel[]> glyphs = t_glyphs ??= [];
        if (!glyphs.TryGetValue(character, out TPixel[]? glyph))
        {
            glyph = new TPixel[16 * 16];
            glyphs.Add(character, glyph);
        }

        return glyph;
    }
}

/// <summary>Renders pages of one pixel format with a palette, which each thread that renders keeps at hand.</summary>
internal sealed class PageRenderer<TPixel>(TPixel[] palette)
    where TPixel : unmanaged
{
    // The renderer references the palette too, so a thread's value is not the only reference to it.
    [ThreadStatic]
    private static TPixel[]? t_palette;

    public TPixel[] Palette { get; } = palette;

    /// <summary>Gets the calling thread ready to render.</summary>
    public void Prepare() => t_palette = Palette;
}

/// <summary>A pixel of a rendered page.</summary>
internal readonly record struct Rgba32(byte R, byte G, byte B, byte A);
