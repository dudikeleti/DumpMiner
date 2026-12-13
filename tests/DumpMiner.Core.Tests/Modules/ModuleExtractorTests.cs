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

    [Fact]
    public void Each_new_folder_is_named_after_the_dump_and_never_reuses_one_that_exists()
    {
        string dump = Path.Combine("dumps", "app.dmp");
        File.WriteAllText(Path.Combine(_directory, "app-modules-3"), "a file, not a folder");

        string[] folders = [.. Enumerable.Range(0, 4).Select(_ => ModuleExtractor.CreateFolder(_directory, dump))];

        Assert.Equal(["app-modules", "app-modules-2", "app-modules-4", "app-modules-5"], folders.Select(Path.GetFileName));
        Assert.All(folders, folder => Assert.Empty(Directory.EnumerateFileSystemEntries(folder)));
        Assert.All(folders, folder => Assert.Equal(_directory, Path.GetDirectoryName(folder)));
    }

    [Theory]
    [InlineData("/dumps/app\tone.dmp", "app_one-modules")]
    [InlineData("/dumps/.dmp", "dump-modules")]
    public void A_dump_name_that_makes_no_valid_folder_name_is_made_valid(string dump, string expected)
    {
        string folder = ModuleExtractor.CreateFolder(_directory, dump);

        Assert.Equal(expected, Path.GetFileName(folder));
    }

    [Fact]
    public void Modules_are_extracted_only_into_a_missing_or_empty_folder()
    {
        string missing = Path.Combine(_directory, "missing");
        string empty = Directory.CreateDirectory(Path.Combine(_directory, "empty")).FullName;
        string full = Directory.CreateDirectory(Path.Combine(_directory, "full")).FullName;
        File.WriteAllText(Path.Combine(full, "notes.txt"), "the user's");
        string file = Path.Combine(_directory, "file");
        File.WriteAllText(file, "the user's");

        Assert.Null(ModuleExtractor.CannotExtractInto(missing));
        Assert.Null(ModuleExtractor.CannotExtractInto(empty));
        Assert.Equal("the folder is not empty.", ModuleExtractor.CannotExtractInto(full));
        Assert.Equal("it is a file.", ModuleExtractor.CannotExtractInto(file));
    }

    private static DumpModule Module(string name) => new(name, Path: null, "0x7f0000001000", 0x1000, InLoaderList: false, InRuntimeList: true);
}
