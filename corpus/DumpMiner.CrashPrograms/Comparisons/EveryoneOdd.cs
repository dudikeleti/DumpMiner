// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Profiles;

/// <summary>One object misses the value and has something no other has, and so do many of the others.</summary>
public sealed class EveryoneOddProgram : ComparedProgram
{
    private readonly List<Profile> _profiles = [];

    public override string Name => "everyone-odd";

    public override string Title => "One of 400 profiles has no picture. Its motto is its own, but one in ten profiles has a motto of its own.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Profiles.ProfilePage.PictureSize", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Profiles.Profile.Picture").AsKey());

    public override IReadOnlyList<object> Objects => _profiles;

    public override void Arrange()
    {
        for (int i = 0; i < 400; i++)
        {
            _profiles.Add(new Profile { Motto = i % 10 == 0 ? $"Motto {i}" : null, Theme = i % 5, Picture = i == 250 ? null : new byte[4 + (i % 3)] });
        }
    }

    public override void Repair() => _profiles[250].Picture = _profiles[0].Picture;

    public override void Run() => ProfilePage.PictureSize(_profiles[250]);
}

public sealed class Profile
{
    public string Motto { get; init; }

    public int Theme { get; init; }

    public byte[] Picture { get; set; }
}

public static class ProfilePage
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int PictureSize(Profile profile) => profile.Picture.Length;
}
