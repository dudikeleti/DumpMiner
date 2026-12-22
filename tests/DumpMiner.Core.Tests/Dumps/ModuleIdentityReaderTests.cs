// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Dumps;
using static DumpMiner.Tests.TestSupport.TestModules;

namespace DumpMiner.Tests.Dumps;

public sealed class ModuleIdentityReaderTests
{
    private static readonly byte[] BuildId = Convert.FromHexString("8DC479724A302164FC65248E09495AFCD1387205");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Reads_gnu_build_id_from_elf(bool is64Bit)
    {
        using var stream = new MemoryStream(Elf(is64Bit, notes: [Note(type: 1, "GNU", [1, 2, 3, 4]), Note(type: 3, "GNU", BuildId)]));

        var identity = ModuleIdentityReader.TryRead(stream);

        Assert.Equal(new ModuleIdentity("8DC479724A302164FC65248E09495AFCD1387205", 0, 0), identity);
    }

    [Fact]
    public void Elf_without_build_id_note_has_no_identity()
    {
        using var stream = new MemoryStream(Elf(is64Bit: true, notes: [Note(type: 3, "XYZ", BuildId)]));

        Assert.Null(ModuleIdentityReader.TryRead(stream));
    }

    [Fact]
    public void Reads_uuid_from_mach_o()
    {
        byte[] uuid = [.. Enumerable.Range(1, 16).Select(i => (byte)i)];
        using var stream = new MemoryStream(MachO(uuid));

        var identity = ModuleIdentityReader.TryRead(stream);

        Assert.Equal(new ModuleIdentity("0102030405060708090A0B0C0D0E0F10", 0, 0), identity);
    }

    [Fact]
    public void Reads_timestamp_and_image_size_from_pe()
    {
        // The test assembly itself is a PE file.
        var identity = ModuleIdentityReader.TryRead(typeof(ModuleIdentityReaderTests).Assembly.Location);

        Assert.NotNull(identity);
        Assert.Null(identity.BuildId);
        Assert.NotEqual(0, identity.ImageSize);
        Assert.True(identity.IsKnown);
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 0x7F, (byte)'E' })]
    [InlineData(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 })]
    [InlineData(new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1 })]
    [InlineData(new byte[] { (byte)'M', (byte)'Z', 0, 0 })]
    public void Unsupported_or_truncated_input_has_no_identity(byte[] content)
    {
        using var stream = new MemoryStream(content);

        Assert.Null(ModuleIdentityReader.TryRead(stream));
    }

    [Fact]
    public void Reports_format_architecture_and_completeness()
    {
        using var elf = new MemoryStream(ElfLibrary("AB", ElfArm64));
        using var machO = new MemoryStream(MachO(new byte[16]));
        using var pe = File.OpenRead(typeof(ModuleIdentityReaderTests).Assembly.Location);

        Assert.Equal(new ModuleFileInfo(ModuleFormat.Elf, Architecture.Arm64, new ModuleIdentity("AB", 0, 0), IsComplete: true), ModuleIdentityReader.TryReadInfo(elf));
        Assert.Equal(new ModuleFileInfo(ModuleFormat.MachO, Architecture.Arm64, new ModuleIdentity(new string('0', 32), 0, 0), IsComplete: true), ModuleIdentityReader.TryReadInfo(machO));
        Assert.Equal(ModuleFormat.PE, ModuleIdentityReader.TryReadInfo(pe)?.Format);
    }

    [Fact]
    public void A_pe_file_tells_the_machine_of_its_native_code_and_none_when_it_holds_il_alone()
    {
        using var native = new MemoryStream(PELibrary(machine: 0xFD1D));
        using var il = File.OpenRead(typeof(ModuleIdentityReaderTests).Assembly.Location);
        using var readyToRun = File.OpenRead(typeof(object).Assembly.Location);

        Assert.Equal((ushort)0xFD1D, ModuleIdentityReader.TryReadInfo(native)?.NativeMachine);
        Assert.Null(ModuleIdentityReader.TryReadInfo(il)!.NativeMachine);
        Assert.NotNull(ModuleIdentityReader.TryReadInfo(readyToRun)!.NativeMachine);
    }

    [Fact]
    public void Elf_whose_section_headers_lie_past_the_end_is_incomplete()
    {
        using var stream = new MemoryStream(Elf(is64Bit: true, [BuildIdNote(BuildId)], sectionHeadersEnd: 1 << 20));

        Assert.False(ModuleIdentityReader.TryReadInfo(stream)?.IsComplete);
    }

    [Fact]
    public void Truncated_pe_is_incomplete()
    {
        byte[] assembly = File.ReadAllBytes(typeof(ModuleIdentityReaderTests).Assembly.Location);
        using var stream = new MemoryStream(assembly[..^16]);

        var info = ModuleIdentityReader.TryReadInfo(stream);

        Assert.NotNull(info);
        Assert.False(info.IsComplete);
    }

    [Theory]
    [InlineData("xx@(#)Version 10.0.1 @Commit: abc\0yy", "10.0.1 @Commit: abc")]
    [InlineData("@(#)Version \u0001bad\0 @(#)Version 11.0.2\0", "11.0.2")]
    [InlineData("@(#)Version cut off at the end", null)]
    [InlineData("no stamp", null)]
    public void Finds_the_runtime_version_stamp(string data, string? expected)
    {
        Assert.Equal(expected, RuntimeBuildStamp.TryFind(System.Text.Encoding.ASCII.GetBytes(data)));
    }

    [Theory]
    [InlineData("11,0,126,57004 @Commit: 297acf93", "11.0.126.57004 @Commit: 297acf93")]
    [InlineData("10, 0, 1526, 53008 @Commit: 8e0f8ed2", "10.0.1526.53008 @Commit: 8e0f8ed2")]
    [InlineData("10.0.26100.1 (WinBuild.160101.0800)", null)]
    [InlineData("11,0,126,57004 @Commit: ", null)]
    [InlineData(null, null)]
    public void The_file_version_of_a_Windows_runtime_binary_is_its_stamp(string? fileVersion, string? expected)
    {
        Assert.Equal(expected, RuntimeBuildStamp.OfFileVersion(fileVersion));
    }

    [Fact]
    public void The_runtime_and_its_data_access_library_have_the_same_stamp()
    {
        string folder = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        string runtime = OperatingSystem.IsWindows() ? "coreclr.dll" : OperatingSystem.IsMacOS() ? "libcoreclr.dylib" : "libcoreclr.so";

        string? stamp = RuntimeBuildStamp.TryRead(Path.Combine(folder, runtime));

        Assert.Equal(System.Diagnostics.FileVersionInfo.GetVersionInfo(typeof(object).Assembly.Location).FileVersion, RuntimeBuildStamp.FileVersion(stamp));
        Assert.Contains(" @Commit: ", stamp, StringComparison.Ordinal);
        Assert.Equal(stamp, RuntimeBuildStamp.TryRead(Path.Combine(folder, DacLocator.DacFileName(DumpOS.Current, RuntimeKind.Core))));
    }

    [Fact]
    public void Reads_a_runtime_version_stamp_that_spans_two_read_chunks()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, [.. new byte[(1 << 16) - 5], .. "@(#)Version 10.0.1526.53008 @Commit: 8e0f8ed\0"u8]);

            Assert.Equal("10.0.1526.53008 @Commit: 8e0f8ed", RuntimeBuildStamp.TryRead(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Missing_file_has_no_identity()
    {
        Assert.Null(ModuleIdentityReader.TryRead(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))));
    }
}
