// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.TagJoins;

/// <summary>A null that is passed to a method of the framework, which refuses it.</summary>
public sealed class TagJoinsProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.TagJoins";

    private Post _post;

    public override string Name => "tag-joins";

    public override string Title => "A post has no tags, and the page joins them.";

    public override CrashLabel Label { get; } = new(CrashLabel.ArgumentNull, At + ".Page.Tags", MissingValue.Null,
        ValueSource.Argument("value", "System.String.Join"),
        ValueSource.Field(At + ".Post.Tags").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Page.Keywords", static () => Page.Keywords(Untagged())),
        new(At + ".Page.TagsOrNone", static () => Page.TagsOrNone(Untagged())),
        new(At + ".Page.TagsIfAny", static () => Page.TagsIfAny(Untagged())),
        new(At + ".Page.HasTags", static () => Page.HasTags(Untagged())),
        new(At + ".Page.Listed", static () => Page.Listed(Untagged())),
    ];

    public override IReadOnlyList<MemberChange> Sets => [new(At + ".Editor.Tag", static () => { Post post = Untagged(); Editor.Tag(post, "a,b"); return post.Tags; })];

    public override IReadOnlyList<MemberChange> Makes => [new(At + ".Editor.Write", static () => Untagged().Tags)];

    public override void Arrange() => _post = Untagged();

    public override void Repair() => _post.Tags = ["a", "b"];

    public override void RepairDecoys() => _post.Author = "Ann";

    public override void Run() => Page.Tags(_post);

    private static Post Untagged() => Editor.Write("Hello");
}

public sealed class Post
{
    public string Title { get; init; }

    public string Author { get; set; }

    public string[] Tags { get; set; }
}

public static class Editor
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Post Write(string title) => new() { Title = title };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Tag(Post post, string tags) => post.Tags = tags.Split(',');
}

public static class Page
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Tags(Post post) => string.Join(", ", post.Tags) + post.Author;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Keywords(Post post)
    {
        string[] tags = post.Tags;
        return "keywords: " + string.Join(";", tags);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string TagsOrNone(Post post) => string.Join(", ", post.Tags ?? []);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string TagsIfAny(Post post) => post.Tags is null ? "" : string.Join(", ", post.Tags);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool HasTags(Post post) => post.Tags is { Length: > 0 };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Listed(Post post)
    {
        string list = "";
        foreach (string tag in post.Tags)
        {
            list += tag;
        }

        return list;
    }
}
