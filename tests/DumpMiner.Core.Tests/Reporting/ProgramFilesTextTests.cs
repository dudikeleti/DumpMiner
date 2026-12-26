// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Tests.Reporting;

public sealed class ProgramFilesTextTests
{
    private const string Folder = "/srv/shop";

    [Fact]
    public void Nothing_is_said_when_there_is_nothing_to_know()
    {
        Assert.Null(ProgramFilesText.Of(null));
        Assert.Null(ProgramFilesText.Of(new ProgramFiles(null, 3, 3, [])));
    }

    [Fact]
    public void Missing_files_are_named_with_what_to_give()
    {
        Assert.Equal(
            "neither the dump nor this machine has the code of 2 of the program's 3 assemblies: Shop.dll, Shop.Mail.dll; give the folder with the program's files (--program) to have it read",
            ProgramFilesText.Of(new ProgramFiles(null, 3, 1, [new("Shop.dll", false), new("Shop.Mail.dll", false)])));
        Assert.StartsWith(
            "neither the dump nor this machine has the code of the program's assembly: Shop.dll;",
            ProgramFilesText.Of(new ProgramFiles(null, 1, 0, [new("Shop.dll", false)])),
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_folder_that_holds_everything_is_confirmed()
    {
        Assert.Equal("the code of the program's 3 assemblies can be read, with the files in /srv/shop", ProgramFilesText.Of(new ProgramFiles(Folder, 3, 3, [])));
        Assert.Equal("the code of the program's assembly can be read, with the files in /srv/shop", ProgramFilesText.Of(new ProgramFiles(Folder, 1, 1, [])));
    }

    [Fact]
    public void A_folder_of_another_build_is_told_from_one_that_lacks_the_file()
    {
        Assert.Equal(
            "neither the dump nor /srv/shop has the code of the program's 2 assemblies: Shop.dll (the folder holds another build), Shop.Mail.dll",
            ProgramFilesText.Of(new ProgramFiles(Folder, 2, 0, [new("Shop.dll", true), new("Shop.Mail.dll", false)])));
    }

    [Fact]
    public void An_assembly_loaded_from_memory_takes_a_full_dump_and_no_folder()
    {
        ProgramFileNotFound tariffs = new("Supplier.Tariffs", false) { LoadedFromMemory = true, Count = 120 };

        Assert.Equal(
            "neither the dump nor this machine has the code of 120 of the program's 125 assemblies: Supplier.Tariffs (loaded 120 times from memory); an assembly loaded from memory has no file, so take a full dump to have its code read",
            ProgramFilesText.Of(new ProgramFiles(null, 125, 5, [tariffs])));
        Assert.Equal(
            "neither the dump nor this machine has the code of the program's 3 assemblies: Shop.dll (loaded 2 times), Supplier.Tariffs (loaded from memory); give the folder with the program's files (--program) to have it read; an assembly loaded from memory has no file, so take a full dump to have its code read",
            ProgramFilesText.Of(new ProgramFiles(null, 3, 0, [new("Shop.dll", false) { LoadedFromMemory = false, Count = 2 }, tariffs with { Count = 1 }])));
    }

    [Fact]
    public void Files_beyond_those_listed_are_counted()
    {
        ProgramFileNotFound[] listed = [.. Enumerable.Range(0, ProgramFiles.MaxNotFound).Select(static i => new ProgramFileNotFound($"Shop.{i:00}.dll", false))];

        Assert.EndsWith("Shop.18.dll, Shop.19.dll and 1,480 more", ProgramFilesText.Of(new ProgramFiles(Folder, 1_600, 100, listed)), StringComparison.Ordinal);
    }
}
