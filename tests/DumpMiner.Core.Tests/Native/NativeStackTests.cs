// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Native;
using DumpMiner.Tests.TestSupport;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Native;

/// <summary>
/// A thread stopped in code of no module. Windows maps a page of its own right after ntdll's image, which every guarded
/// indirect call goes through: it keeps nothing on the stack, so the caller is known. Of other code nothing is.
/// </summary>
public sealed class NativeStackTests
{
    private const uint Thread = 7;
    private const ulong Caller = 0x7FFE_0000_0000;
    private const ulong Called = 0x7FFF_0000_0000;
    private const ulong Stack = 0x10_0000;

    [Theory]
    [InlineData(0x40)]
    [InlineData(0xFFF)]
    public void A_thread_stopped_in_the_page_after_a_windows_image_is_unwound_to_its_caller(uint offset)
    {
        NativeEntry[] frames = Read(OSPlatform.Windows, imageSize: 0x26_6000, offset);

        Assert.Equal([(Called + 0x26_6000 + offset, Stack), (Caller + 0x1234, Stack + 8)], frames.Select(f => (f.InstructionPointer, f.StackPointer)));
        Assert.Equal((null, null), (frames[0].Module, frames[0].Note));
        Assert.Equal(NativeFrameSource.LeafFunction, frames[1].Source);
    }

    // Where the image ends at a multiple of 64 KiB, another allocation can start right after it: only the dump tells.
    [Theory]
    [InlineData(Called, 2)]
    [InlineData(Called + 0x27_0000, 1)]
    [InlineData(null, 1)]
    public void Where_another_allocation_can_follow_the_image_the_page_must_belong_to_the_images(ulong? allocationBase, int frames) =>
        Assert.Equal(frames, Read(OSPlatform.Windows, imageSize: 0x27_0000, offset: 0x40, allocationBase).Length);

    [Theory]
    [InlineData("WINDOWS", 0x1000)]
    [InlineData("LINUX", 0x40)]
    public void No_caller_is_guessed_for_other_code_in_no_module(string platform, uint offset)
    {
        NativeEntry frame = Assert.Single(Read(OSPlatform.Create(platform), imageSize: 0x26_6000, offset));

        Assert.Equal(UnwindNote.NotInModule, frame.Note);
    }

    // The frames of a thread stopped at the offset past the image of one module, called from another.
    private static NativeEntry[] Read(OSPlatform platform, uint imageSize, uint offset, ulong? allocationBase = null)
    {
        var memory = new RangeMemory(
            new Dictionary<ulong, byte[]>
            {
                [Caller] = Image(0x2000),
                [Called] = Image(imageSize),
                [Stack] = BitConverter.GetBytes(Caller + 0x1234),
            },
            platform,
            (Thread, Called + imageSize + offset, Stack));
        using var modules = new NativeModuleSet([Module(Caller), Module(Called)], memory, _ => null, allocationBase: _ => allocationBase);
        return [.. NativeStack.Read(modules, memory, runtime: null, Thread, [], cut: false, TestContext.Current.CancellationToken).Cast<NativeEntry>()];

        ModuleInfo Module(ulong at) => Assert.IsType<ModuleInfo>(ModuleInfo.TryCreate(memory, at, "module.dll", new DataTargetLimits()), exactMatch: false);
    }

    // The headers of a PE32+ image without sections.
    private static byte[] Image(uint size)
    {
        byte[] headers = new byte[0x400];
        "MZ"u8.CopyTo(headers);
        BinaryPrimitives.WriteUInt32LittleEndian(headers.AsSpan(0x3C), 0x80);
        "PE\0\0"u8.CopyTo(headers.AsSpan(0x80));
        BinaryPrimitives.WriteUInt16LittleEndian(headers.AsSpan(0x84), 0x8664);
        BinaryPrimitives.WriteUInt16LittleEndian(headers.AsSpan(0x94), 240);
        BinaryPrimitives.WriteUInt16LittleEndian(headers.AsSpan(0x96), 0x2022);
        BinaryPrimitives.WriteUInt16LittleEndian(headers.AsSpan(0x98), 0x20B);
        BinaryPrimitives.WriteUInt32LittleEndian(headers.AsSpan(0x98 + 56), size);
        BinaryPrimitives.WriteUInt32LittleEndian(headers.AsSpan(0x98 + 60), 0x400);
        BinaryPrimitives.WriteUInt32LittleEndian(headers.AsSpan(0x98 + 108), 16);
        return headers;
    }
}
