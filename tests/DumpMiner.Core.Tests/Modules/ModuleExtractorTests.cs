// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Modules;

namespace DumpMiner.Tests.Modules;

public sealed class ModuleExtractorTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("dumpminer-modules-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData("System.Text.Json, Version=9.0.0.0, Culture=neutral, PublicKeyToken=cc7b13ffcd2ddd51", "System.Text.Json.dll")]
    [InlineData("/usr/share/dotnet/shared/Microsoft.NETCore.App/10.0.0/System.Linq.dll", "System.Linq.dll")]
    [InlineData(@"C:\app\App.exe", "App.exe")]
    [InlineData("Plugin.dll", "Plugin.dll")]
    public void File_name_comes_from_the_path_or_the_assembly_display_name(string name, string expected) =>
        Assert.Equal(expected, ModuleExtractor.FileNameOf(name));

    [Theory]
    [InlineData("a:b*?.dll", "a_b__.dll")]
    [InlineData("tab\there.dll", "tab_here.dll")]
    [InlineData("CON.dll", "_CON.dll")]
    [InlineData("lpt1.tar.gz", "_lpt1.tar.gz")]
    [InlineData("CONSOLE.dll", "CONSOLE.dll")]
    [InlineData("..", "module.dll")]
    [InlineData("name. ", "name")]
    public void Output_name_is_valid_on_every_operating_system(string name, string expected)
    {
        string path = ModuleExtractor.OutputPath(_directory, Module(name));

        Assert.Equal(Path.Combine(_directory, expected), path);
    }

    [Fact]
    public void A_second_module_of_the_same_name_gets_its_address_in_the_name()
    {
        File.WriteAllBytes(Path.Combine(_directory, "App.dll"), []);

        string path = ModuleExtractor.OutputPath(_directory, Module("App.dll"));

        Assert.Equal(Path.Combine(_directory, "App_0x7f0000001000.dll"), path);
    }

    private static DumpModule Module(string name) => new(name, Path: null, "0x7f0000001000", 0x1000, InLoaderList: false, InRuntimeList: true);
}
