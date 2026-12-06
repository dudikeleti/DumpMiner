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
        Rgba32[][] rendered = t_pages is { } kept && kept.Length >= pages ? kept : t_pages = new Rgba32[pages][];
        for (int i = 0; i < pages; i++)
        {
            Rgba32[] page = rendered[i] ??= new Rgba32[PagePixels];
            page[0] = new Rgba32((byte)i, 0, 0, byte.MaxValue);
            Interlocked.Increment(ref _printed);
        }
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
