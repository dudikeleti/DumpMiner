// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Documents;

/// <summary>The field is of a base class, and objects of another derived type never have it set.</summary>
public sealed class DocumentOwnerProgram : ComparedProgram
{
    private readonly List<Entity> _entities = [];

    public override string Name => "document-owner";

    public override string Title => "Tags have no owner, documents do, and one document of 120 has lost it.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Documents.Permissions.MayEdit", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Documents.Entity.Owner").AsKey());

    public override IReadOnlyList<object> Objects => [.. _entities.OfType<Document>()];

    public override IReadOnlyList<object> ObjectsWithField => _entities;

    public override void Arrange()
    {
        string[] owners = ["ana", "ben", "cleo"];
        for (int i = 0; i < 320; i++)
        {
            _entities.Add(i % 8 < 5 ? new Tag { Id = i, Text = $"tag{i}" } : new Document { Id = i, Owner = i == 173 ? null : owners[i % 3], Pages = i });
        }
    }

    public override void Repair() => _entities[173].Owner = "ana";

    public override void Run() => Permissions.MayEdit((Document)_entities[173], "ana");
}

public abstract class Entity
{
    public int Id { get; init; }

    public string Owner { get; set; }
}

public sealed class Tag : Entity
{
    public string Text { get; init; }
}

public sealed class Document : Entity
{
    public int Pages { get; init; }
}

public static class Permissions
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool MayEdit(Document document, string user) => document.Owner.Equals(user, StringComparison.Ordinal);
}
