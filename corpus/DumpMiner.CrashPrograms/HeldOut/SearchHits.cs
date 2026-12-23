// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.SearchHits;

/// <summary>A method of a generic type that returns null, whose callers use lambdas and queries.</summary>
public sealed class SearchHitsProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.SearchHits";

    private Index<Page> _index;
    private string _word;

    public override string Name => "search-hits";

    public override string Title => "No page has the word that was searched for, and the result shows the page's address.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".Results.Top", MissingValue.Null,
        ValueSource.Return(At + ".Index<T>.First").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Results.Each", static () => Results.Each(Web(), ["news", "cats"])),
        new(At + ".Results.EachKnown", static () => Results.EachKnown(Web(), ["news", "cats"])),
        new(At + ".Results.Later", static () => Results.Later(Web(), "cats")()),
        new(At + ".Results.Length", static () => Results.Length(Web(), "cats")),
        new(At + ".Results.Has", static () => Results.Has(Web(), "cats")),
        new(At + ".Results.OrHome", static () => Results.OrHome(Web(), "cats")),
        new(At + ".Results.TitleAsync", static () => Results.TitleAsync(Web(), "cats").GetAwaiter().GetResult()),
        new(At + ".Results.Longest", static () => Results.Longest(Web(), "cats", "news")),
    ];

    public override void Arrange() => (_index, _word) = (Web(), "cats");

    public override void Repair() => _word = "news";

    public override void RepairDecoys() => _index.Name = "Web";

    public override void Run() => Results.Top(_index, _word);

    private static Index<Page> Web()
    {
        Index<Page> index = new();
        index.Add("news", new Page { Address = "/news", Title = "News" });
        return index;
    }
}

public sealed class Page
{
    public string Address { get; init; }

    public string Title { get; init; }
}

public sealed class Index<T>
    where T : class
{
    private readonly Dictionary<string, List<T>> _pages = [];

    public string Name { get; set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Add(string word, T page) => _pages[word] = [page];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public T First(string word) => _pages.TryGetValue(word, out List<T> found) ? found[0] : null;
}

public static class Results
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Top(Index<Page> index, string word) => (index.Name ?? "") + index.First(word).Address;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string[] Each(Index<Page> index, string[] words) => [.. words.Select(w => index.First(w).Title)];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string[] EachKnown(Index<Page> index, string[] words) => [.. words.Select(w => index.First(w)).Where(static p => p != null).Select(static p => p.Title)];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Func<string> Later(Index<Page> index, string word) => () => index.First(word)?.Address;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Length(Index<Page> index, string word)
    {
        Page page;
        do
        {
            page = index.First(word);
        }
        while (word.Length == 0);

        return page.Address.Length;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Has(Index<Page> index, string word) => index.First(word) != null;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string OrHome(Index<Page> index, string word) => (index.First(word) ?? new Page { Address = "/" }).Address;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static async Task<string> TitleAsync(Index<Page> index, string word)
    {
        await Task.Yield();
        Page page = index.First(word);
        await Task.Yield();
        return page is null ? "" : page.Title;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Longest(Index<Page> index, string left, string right)
    {
        Page a = index.First(left);
        Page b = index.First(right);
        if (a == null && b == null)
        {
            return "";
        }

        return a.Title.Length > b.Title.Length ? a.Title : b.Title;
    }
}
