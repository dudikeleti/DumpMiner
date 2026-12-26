// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using DumpMiner.Memory;
using static DumpMiner.Tests.TestSupport.DumpFiles;

namespace DumpMiner.Tests.Memory;

public sealed class MemoryCompositionTests
{
    private const ulong Page = 0x1000;

    [Fact]
    public void Only_pages_that_hold_a_non_zero_byte_are_written()
    {
        ReadMemory read = Pages(new() { [0x10] = 1, [0x11] = 0, [0x12] = 2 });

        NativeBlock block = MemoryComposition.Scan(read, Range(0x10, 0x13), Held(0x10, 0x13), Page, CancellationToken.None);

        Assert.Equal((2 * Page, 0UL), (block.WrittenBytes, block.MissingBytes));
    }

    [Fact]
    public void Pages_the_index_does_not_hold_are_missing_and_never_read()
    {
        ReadMemory pages = Pages(new() { [0x10] = 1 });
        ReadMemory read = (address, buffer) => address >= 0x11 * Page ? throw new InvalidOperationException("Read outside the held ranges.") : pages(address, buffer);

        NativeBlock block = MemoryComposition.Scan(read, Range(0x10, 0x13), Held(0x10, 0x11), Page, CancellationToken.None);

        Assert.Equal((Page, 2 * Page), (block.WrittenBytes, block.MissingBytes));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_held_part_the_file_lacks_the_rest_of_is_missing(bool allOrNothing)
    {
        // A truncated file: the index holds 0x10-0x14, but the file ends after 0x11.
        ReadMemory read = Pages(new() { [0x10] = 1, [0x11] = 1, [0x13] = 1 }, allOrNothing);

        NativeBlock block = MemoryComposition.Scan(read, Range(0x10, 0x14), Held(0x10, 0x14), Page, CancellationToken.None);

        Assert.Equal((2 * Page, 2 * Page), (block.WrittenBytes, block.MissingBytes));
    }

    [Fact]
    public void A_page_of_the_systems_size_is_written_whole_when_any_byte_of_it_holds_data()
    {
        const ulong LargePage = 0x4000;
        ReadMemory read = (address, buffer) =>
        {
            buffer.Clear();
            if (address <= 0x10005 && address + (ulong)buffer.Length > 0x10005)
            {
                buffer[(int)(0x10005 - address)] = 1;
            }

            return buffer.Length;
        };

        NativeBlock block = MemoryComposition.Scan(read, new(0x10000, 0x18000), AddressRanges.From([new(0x10000, 0x18000)]), LargePage, CancellationToken.None);

        Assert.Equal((LargePage, 0UL), (block.WrittenBytes, block.MissingBytes));
    }

    [Theory]
    [InlineData("__TEXT", 0x2000UL)]
    [InlineData("", 0UL)]
    public void A_mach_o_image_slides_by_how_far_its_header_lies_from_where_its_text_was_linked(string textName, ulong textFileOffset)
    {
        const ulong Base = 0x1_9000_0000, Linked = 0x1_8000_0000;
        byte[] image = MachO(MachOArm64, fileType: 6, flags: 0x8000_0000,
            Segment(address: 0, vmSize: 0x1_0000_0000, fileSize: 0, name: "__PAGEZERO", maxProtection: 0),
            Segment(address: Linked, vmSize: 0x8000, fileSize: 0x8000, name: textName, fileOffset: textFileOffset),
            Segment(address: 0x1_A000_0000, vmSize: 0x4000, fileSize: 0x4000, name: "__DATA", fileOffset: 0x9000));

        MemoryComposition.MachOImage? loaded = MemoryComposition.LoadedSegments(At(Base, image), Base);

        Assert.NotNull(loaded);
        Assert.True(loaded.Value.InSharedCache);
        Assert.Equal([new AddressRange(Base, Base + 0x8000), new AddressRange(0x1_B000_0000, 0x1_B000_4000)], loaded.Value.Segments);
    }

    [Fact]
    public void An_image_with_neither_text_nor_a_segment_at_the_start_of_its_file_is_not_placed()
    {
        byte[] image = MachO(MachOArm64, fileType: 6, flags: 0, Segment(address: 0x1_8000_0000, vmSize: 0x8000, fileSize: 0x8000, name: "__DATA", fileOffset: 0x2000));

        Assert.Null(MemoryComposition.LoadedSegments(At(0x1_9000_0000, image), 0x1_9000_0000));
    }

    [Fact]
    public void The_shared_cache_spans_its_loaded_images_and_no_wider_than_a_shared_region()
    {
        MemoryComposition.MachOImage first = new(0x1_8000_0000, [new(0x1_8000_0000, 0x1_8000_8000), new(0x1_F000_0000, 0x1_F000_1000)], InSharedCache: true, Managed: false);
        MemoryComposition.MachOImage second = new(0x1_9000_0000, [new(0x1_9000_0000, 0x1_9000_4000)], InSharedCache: true, Managed: false);
        MemoryComposition.MachOImage own = new(0x1_0000_0000, [new(0x1_0000_0000, 0x1_0000_4000)], InSharedCache: false, Managed: false);
        MemoryComposition.MachOImage damaged = new(0x1_9000_0000, [new(0x9_0000_0000, 0x9_0000_1000)], InSharedCache: true, Managed: false);

        Assert.Equal(new AddressRange(0x1_8000_0000, 0x1_F000_1000), MemoryComposition.SharedCache([first, second, own]));
        Assert.Null(MemoryComposition.SharedCache([own]));
        Assert.Null(MemoryComposition.SharedCache([first, damaged]));
    }

    private static AddressRange Range(ulong firstPage, ulong endPage) => new(firstPage * Page, endPage * Page);

    private static AddressRanges Held(ulong firstPage, ulong endPage) => AddressRanges.From([Range(firstPage, endPage)]);

    // A core can merge a stack with writable memory above it, such as a file that the program maps.
    [Fact]
    public void A_stack_ends_at_the_threads_control_block_or_where_the_runtime_recorded_its_end()
    {
        AddressRange region = Range(0x10, 0x40);
        ulong stackPointer = (0x15 * Page) + 0x80;

        Assert.Equal(Range(0x10, 0x20), MemoryComposition.StackOf(region, stackPointer, controlBlock: (0x1F * Page) + 0x700, stackBase: null, Page));
        Assert.Equal(Range(0x10, 0x20), MemoryComposition.StackOf(region, stackPointer, controlBlock: null, stackBase: 0x20 * Page, Page));

        // On macOS the control block starts where the stack ends.
        Assert.Equal(Range(0x10, 0x21), MemoryComposition.StackOf(region, stackPointer, controlBlock: 0x20 * Page, stackBase: 0x20 * Page, Page));
    }

    [Fact]
    public void A_region_whose_stack_has_no_known_end_in_it_is_the_stack()
    {
        AddressRange region = Range(0x10, 0x20);
        ulong stackPointer = 0x15 * Page;

        Assert.Equal(region, MemoryComposition.StackOf(region, stackPointer, controlBlock: null, stackBase: null, Page));
        Assert.Equal(region, MemoryComposition.StackOf(region, stackPointer, controlBlock: null, stackBase: 0x20 * Page, Page));

        // The thread runs on another stack, such as the one for signals.
        Assert.Equal(region, MemoryComposition.StackOf(region, stackPointer, controlBlock: 0x90 * Page, stackBase: 0x12 * Page, Page));
    }

    /// <summary>
    /// Memory that holds the given pages, each filled with its byte. A read stops at the first page it lacks, or, when
    /// <paramref name="allOrNothing"/>, returns nothing unless it holds every page the read covers.
    /// </summary>
    private static ReadMemory Pages(Dictionary<ulong, byte> pages, bool allOrNothing = false) => (address, buffer) =>
    {
        int count = 0;
        while (count < buffer.Length && pages.TryGetValue((address + (ulong)count) / Page, out byte fill))
        {
            int length = (int)Math.Min(Page - ((address + (ulong)count) % Page), (ulong)(buffer.Length - count));
            buffer.Slice(count, length).Fill(fill);
            count += length;
        }

        return allOrNothing && count < buffer.Length ? 0 : count;
    };

    private static ReadMemory At(ulong address, byte[] bytes) => (start, buffer) =>
    {
        if (start < address || start - address >= (ulong)bytes.Length)
        {
            return 0;
        }

        int count = Math.Min(buffer.Length, bytes.Length - (int)(start - address));
        bytes.AsSpan((int)(start - address), count).CopyTo(buffer);
        return count;
    };
}
