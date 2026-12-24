// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Shelves;

/// <summary>Trap: an index past the end of an array that also has empty places.</summary>
public sealed class ShelfIndexProgram : CrashProgram
{
    private Shelf _shelf;

    public override string Name => "trap-index-past-the-end";

    public override string Title => "The place asked for is past the end of the shelf, some of whose places are empty.";

    public override CrashLabel Label { get; } = new(CrashLabel.IndexOutOfRange, "DumpMiner.CrashPrograms.Shelves.Shelf.TitleAt", MissingValue.None);

    public override void Arrange()
    {
        _shelf = new Shelf(6);
        _shelf.Books[0] = _shelf.Books[5] = new Book { Title = "Atlas" };
        _shelf.Asked = 6;
    }

    public override void Repair() => _shelf.Asked = 5;

    public override void RepairDecoys() => _shelf.Books[1] = _shelf.Books[2] = _shelf.Books[3] = _shelf.Books[4] = _shelf.Books[0];

    public override void Run() => _shelf.TitleAt();
}

public sealed class Book
{
    public string Title { get; set; }
}

public sealed class Shelf(int places)
{
    public Book[] Books { get; } = new Book[places];

    public int Asked { get; set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public string TitleAt() => Books[Asked].Title;
}
