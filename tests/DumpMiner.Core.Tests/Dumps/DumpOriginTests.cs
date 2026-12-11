// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using DumpMiner.Dumps;

namespace DumpMiner.Tests.Dumps;

public sealed class DumpOriginTests : IDisposable
{
    private readonly string _file = Path.GetTempFileName();

    public void Dispose() => File.Delete(_file);

    [Fact]
    public void A_minidump_gives_the_time_its_header_records()
    {
        var written = new DateTimeOffset(2026, 12, 11, 5, 12, 30, TimeSpan.Zero);
        File.WriteAllBytes(_file, MinidumpHeader((uint)written.ToUnixTimeSeconds()));

        Assert.Equal(written, DumpOrigin.CapturedAt(_file));
    }

    [Fact]
    public void A_minidump_header_without_a_time_gives_none()
    {
        File.WriteAllBytes(_file, MinidumpHeader(0));

        Assert.Null(DumpOrigin.CapturedAt(_file));
    }

    [Fact]
    public void A_core_dump_or_a_file_shorter_than_a_header_gives_no_time()
    {
        // An ELF core's identification, with a time-like value where a minidump's would be.
        byte[] elf = MinidumpHeader(1_765_430_000);
        BinaryPrimitives.WriteUInt32LittleEndian(elf, 0x464C_457F);
        File.WriteAllBytes(_file, elf);
        Assert.Null(DumpOrigin.CapturedAt(_file));

        File.WriteAllBytes(_file, MinidumpHeader(1_765_430_000)[..20]);
        Assert.Null(DumpOrigin.CapturedAt(_file));
    }

    [Fact]
    public void A_program_has_a_managed_entry_point_and_a_library_has_none()
    {
        Assert.True(DumpOrigin.HasManagedEntryPoint(CorHeaderOf(typeof(DumpOriginTests).Assembly.Location)));
        Assert.False(DumpOrigin.HasManagedEntryPoint(CorHeaderOf(typeof(DumpOrigin).Assembly.Location)));
    }

    [Theory]
    [InlineData(@"C:\inetpub\shop\Shop.Api.dll", "Shop.Api")]
    [InlineData("/app/Shop.Api.DLL", "Shop.Api")]
    [InlineData("/app/Shop.Api.exe", "Shop.Api")]
    [InlineData("Shop.Api", "Shop.Api")]
    [InlineData(@"\\server\share\Shop.Worker.Host.exe", "Shop.Worker.Host")]
    public void The_app_is_named_by_its_assemblys_file_name_without_extension(string path, string expected) =>
        Assert.Equal(expected, DumpOrigin.AssemblyFileStem(path));

    private static CorHeader CorHeaderOf(string path)
    {
        using var reader = new PEReader(File.OpenRead(path));
        return reader.PEHeaders.CorHeader!;
    }

    /// <summary>A MINIDUMP_HEADER: signature, version, stream count, stream directory, checksum, time and flags.</summary>
    private static byte[] MinidumpHeader(uint timeDateStamp)
    {
        byte[] header = new byte[32];
        BinaryPrimitives.WriteUInt32LittleEndian(header, 0x504D_444D);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), 0xA793);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), timeDateStamp);
        return header;
    }
}
