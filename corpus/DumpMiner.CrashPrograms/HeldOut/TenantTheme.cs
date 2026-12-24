// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Themes;

/// <summary>The objects that miss the value have two things in common, a number and a text.</summary>
public sealed class TenantThemeProgram : ComparedProgram
{
    private readonly List<Visit> _visits = [];

    public override string Name => "tenant-theme";

    public override string Title => "The visits of one tenant have no theme, and a page of one is drawn with its colour.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Themes.PageRenderer.ColourOf", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Themes.Visit.Theme").AsKey());

    public override IReadOnlyList<object> Objects => _visits;

    public override IReadOnlyList<Trait> Traits => [Trait.Value("TenantId"), Trait.Value("Locale")];

    public override void Arrange()
    {
        string[] locales = ["nl", "en", "de", "fr", "pl"];
        Theme[] themes = [new() { Colour = "blue" }, new() { Colour = "green" }];
        for (int i = 0; i < 350; i++)
        {
            bool themeless = i % 50 == 21 && i != 321;
            _visits.Add(new Visit
            {
                Path = $"/page/{i}",
                TenantId = i % 50 == 21 ? 42 : i % 9,
                Locale = themeless || i % 40 == 7 ? "sv" : locales[i % locales.Length],
                Theme = themeless ? null : themes[i % themes.Length],
                StartedAt = new DateTime(2026, 12, 1).AddSeconds(i * 113),
            });
        }
    }

    public override void Repair() => _visits[171].Theme = _visits[0].Theme;

    public override void Run() => PageRenderer.ColourOf(_visits[171]);
}

public sealed class Theme
{
    public string Colour { get; init; }
}

public sealed class Visit
{
    public string Path { get; init; }

    public int TenantId { get; init; }

    public string Locale { get; init; }

    public Theme Theme { get; set; }

    public DateTime StartedAt { get; init; }
}

public static class PageRenderer
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string ColourOf(Visit visit) => visit.Theme.Colour;
}
