// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Symbols;

namespace DumpMiner.Tests.Symbols;

public sealed class SymbolKeyTests
{
    [Fact]
    public void Pe_key_is_the_timestamp_as_eight_hex_digits_followed_by_the_image_size()
    {
        var key = SymbolKey.ForPE(@"C:\Program Files\dotnet\shared\Microsoft.NETCore.App\10.0.1\CoreCLR.dll", 0x0A9C4E8D, 0x1F0000);

        Assert.Equal("coreclr.dll/0a9c4e8d1f0000/coreclr.dll", key.RelativePath);
    }

    [Fact]
    public void Pe_key_treats_values_as_unsigned()
    {
        Assert.Equal("a.dll/ffffffff10/a.dll", SymbolKey.ForPE("a.dll", -1, 0x10).RelativePath);
    }

    [Fact]
    public void Runtime_debugging_libraries_are_indexed_under_the_runtime_build_id()
    {
        byte[] runtimeBuildId = Convert.FromHexString("C75D55AF618B5F1A0769385ED23079BBE267BE0D");

        var key = SymbolKey.ForElf("libmscordaccore.so", runtimeBuildId, ofRuntime: true);

        Assert.Equal("libmscordaccore.so/elf-buildid-coreclr-c75d55af618b5f1a0769385ed23079bbe267be0d/libmscordaccore.so", key.RelativePath);
    }

    [Fact]
    public void Elf_and_mach_o_files_are_indexed_under_their_own_id()
    {
        byte[] id = [0x0A, 0xB0];

        Assert.Equal("libfoo.so/elf-buildid-0ab0/libfoo.so", SymbolKey.ForElf("libfoo.so", id, ofRuntime: false).RelativePath);
        Assert.Equal("libfoo.dylib/mach-uuid-coreclr-0ab0/libfoo.dylib", SymbolKey.ForMachO("libfoo.dylib", id, ofRuntime: true).RelativePath);
    }

    [Theory]
    [InlineData("/usr/share/dotnet/shared/Microsoft.NETCore.App/10.0.1/libcoreclr.so", "libcoreclr.so")]
    [InlineData(@"C:\app\My App.DLL", "my app.dll")]
    [InlineData("System.Private.CoreLib.dll", "system.private.corelib.dll")]
    public void File_names_are_taken_from_paths_and_lower_cased(string path, string expected)
    {
        Assert.Equal(expected, SymbolKey.TryNormalizeFileName(path));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/usr/lib/")]
    [InlineData("..")]
    [InlineData("C:\\..")]
    [InlineData("c:evil.dll")]
    [InlineData("a*b.dll")]
    [InlineData("bell\u0007.dll")]
    [InlineData("trailing.")]
    [InlineData("trailing ")]
    [InlineData("NUL")]
    [InlineData("com1.dll")]
    [InlineData("Aux.txt")]
    [InlineData("CONIN$.dll")]
    public void File_names_that_could_escape_the_cache_are_refused(string? path)
    {
        Assert.Null(SymbolKey.TryNormalizeFileName(path));
        if (path is not null)
        {
            Assert.Throws<ArgumentException>(() => SymbolKey.ForPE(path, 1, 1));
        }
    }

    [Fact]
    public void An_empty_build_id_is_refused()
    {
        Assert.Throws<ArgumentException>(() => SymbolKey.ForElf("libfoo.so", [], ofRuntime: false));
    }
}
