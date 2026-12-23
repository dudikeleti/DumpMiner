// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Folders;

/// <summary>The objects reference each other, and those without a parent are the roots.</summary>
public sealed class FolderParentProgram : ComparedProgram
{
    private readonly List<Folder> _folders = [];

    public override string Name => "folder-parent";

    public override string Title => "The 4 root folders of 404 have no parent, and the path of one is made from its parent's name.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Folders.FolderPath.Of", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Folders.Folder.Parent").AsKey());

    public override IReadOnlyList<object> Objects => _folders;

    public override IReadOnlyList<Trait> Traits => [Trait.Value("Depth")];

    public override void Arrange()
    {
        for (int i = 0; i < 404; i++)
        {
            Folder parent = i < 4 ? null : _folders[(i - 4) / 3];
            _folders.Add(new Folder { Name = $"folder{i}", Parent = parent, Depth = parent is null ? 0 : parent.Depth + 1 });
        }
    }

    public override void Repair() => _folders[2].Parent = _folders[0];

    public override void Run() => FolderPath.Of(_folders[2]);
}

public sealed class Folder
{
    public string Name { get; init; }

    public Folder Parent { get; set; }

    public int Depth { get; init; }
}

public static class FolderPath
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Of(Folder folder) => folder.Parent.Name + "/" + folder.Name;
}
