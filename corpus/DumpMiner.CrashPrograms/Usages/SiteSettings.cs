// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.SiteSettings;

/// <summary>A static property and the static field of a type that sets it lazily, read inside and outside of the type.</summary>
public sealed class SiteSettingsProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.SiteSettings";

    public override string Name => "site-settings";

    public override string Title => "The banner reads the current theme before anything has loaded it.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".Pages.Banner", MissingValue.Null,
        ValueSource.Static(At + ".Site.Theme").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Pages.Footer", static () => Without(static () => Pages.Footer())),
        new(At + ".Pages.Header", static () => Without(static () => Pages.Header())),
        new(At + ".Pages.Loaded", static () => Without(static () => Pages.Loaded())),
        new(At + ".Pages.Locked", static () => Without(static () => Pages.Locked())),
        new(At + ".Site.EnsureTheme", static () => Without(static () => Site.EnsureTheme())),
        new(At + ".Site.Describe", static () => Without(static () => Site.Describe())),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".Site.Load", static () => { Site.Load("dark"); return Site.Theme; }),
        new(At + ".Site.EnsureTheme", static () => { Site.Reset(); Site.EnsureTheme(); return Site.Theme; }),
        new(At + ".Site.Reset", static () => { Site.Reset(); return Site.Theme; }),
    ];

    public override void Arrange() => Site.Reset();

    public override void Repair() => Site.Load("light");

    public override void RepairDecoys() => Site.Title = "Shop";

    public override void Run() => Pages.Banner();

    private static void Without(Action run)
    {
        Site.Reset();
        run();
    }
}

public sealed class Theme
{
    public string Name { get; init; }

    public string Color { get; init; } = "blue";
}

public static class Site
{
    public static Theme Theme { get; private set; }

    public static string Title { get; set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Load(string name) => Theme = new Theme { Name = name };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void EnsureTheme()
    {
        if (Theme is null)
        {
            Theme = new Theme { Name = "default" };
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Reset() => Theme = null;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Describe() => Title + " in " + Theme.Color;
}

public static class Pages
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Banner() => $"<h1 style=\"color:{Site.Theme.Color}\">{Site.Title}</h1>";

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Footer() => "Theme: " + Site.Theme.Name.ToUpperInvariant();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Header() => Site.Theme is { Name: var name } ? name : "plain";

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Loaded()
    {
        Site.EnsureTheme();
        return Site.Theme.Name;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Locked()
    {
        lock (typeof(Site))
        {
            return Site.Theme.Name;
        }
    }
}
