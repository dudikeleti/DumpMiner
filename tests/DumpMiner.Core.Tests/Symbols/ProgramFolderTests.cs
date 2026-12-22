// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Symbols;

namespace DumpMiner.Tests.Symbols;

public sealed class ProgramFolderTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dumpminer-program-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("/srv/shop/Shop.dll")]
    [InlineData(@"C:\apps\shop\Shop.dll")]
    [InlineData("/srv/shop/SHOP.DLL")]
    [InlineData("Shop.dll")]
    public void A_file_is_found_in_any_subfolder_by_the_name_the_dump_records(string recordedPath)
    {
        string file = Write("releases", "42", "Shop.dll");

        Assert.Equal([file], new ProgramFolder(_folder).Named(recordedPath));
    }

    [Fact]
    public void The_file_that_passes_the_check_is_used_among_files_of_one_name()
    {
        Write("a", "Shop.dll");
        string expected = Write("b", "Shop.dll");
        Write("c", "Shop.dll");
        var folder = new ProgramFolder(_folder);

        Assert.Equal(3, folder.Named("Shop.dll").Count);
        Assert.Equal(expected, folder.Find("Shop.dll", file => file == expected ? null : "another build"));
        Assert.Null(folder.Find("Shop.dll", static _ => "another build"));
        Assert.Null(folder.Find("Other.dll", static _ => null));
    }

    [Fact]
    public void Files_of_one_name_are_tried_in_the_order_of_their_paths()
    {
        string[] files = [Write("c", "Shop.dll"), Write("a", "Shop.dll"), Write("b", "Shop.dll")];

        Assert.Equal(files.Order(StringComparer.Ordinal), new ProgramFolder(_folder).Named("Shop.dll"));
    }

    [Fact]
    public void A_file_in_a_hidden_folder_is_found()
    {
        string file = Write(".debug", "libshop.so.debug");

        Assert.Equal([file], new ProgramFolder(_folder).Named("libshop.so.debug"));
    }

    [Fact]
    public void A_linked_folder_that_leads_back_is_not_entered()
    {
        string file = Write("app", "Shop.dll");
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(_folder, "app", "again"), _folder);
        }
        catch (IOException) when (OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows lets only administrators and developers make links.");
        }

        Assert.Equal([file], new ProgramFolder(_folder).Named("Shop.dll"));
    }

    [Fact]
    public void Looking_through_a_huge_folder_stops_and_says_so()
    {
        foreach (int i in Enumerable.Range(0, 5))
        {
            Write($"{i}.dll");
        }

        var all = ProgramFolder.FileIndex.Of(_folder, maxFiles: 5);
        var some = ProgramFolder.FileIndex.Of(_folder, maxFiles: 4);

        Assert.Equal((5, false), (all.Files.Count, all.IsCutShort));
        Assert.Equal((4, true), (some.Files.Count, some.IsCutShort));
    }

    [Fact]
    public void A_folder_that_went_away_holds_nothing()
    {
        var folder = new ProgramFolder(Path.Combine(_folder, "gone"));

        Assert.Empty(folder.Named("Shop.dll"));
        Assert.False(folder.IsCutShort);
    }

    private string Write(params string[] path)
    {
        string file = Path.Combine([_folder, .. path]);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, string.Empty);
        return file;
    }
}
