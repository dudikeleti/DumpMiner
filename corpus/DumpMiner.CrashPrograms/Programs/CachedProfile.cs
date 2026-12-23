// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Caches;

/// <summary>The null field belongs to a generic type.</summary>
public sealed class CachedProfileProgram : CrashProgram
{
    private readonly Cache<string, Profile> _cache = new();
    private ProfileReader _reader;

    public override string Name => "cached-profile";

    public override string Title => "A cache entry was reserved but not filled, and its value is read as if it were.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Caches.ProfileReader.LocaleOf", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Caches.CacheEntry<T>.Value").AsKey());

    public override void Arrange()
    {
        for (int i = 0; i < 40; i++)
        {
            _cache.Reserve("user" + i);
            if (i != 25)
            {
                _cache.Fill("user" + i, new Profile { Locale = "nl-NL", Theme = "dark" });
            }
        }

        _reader = new ProfileReader(_cache);
    }

    public override void Repair() => _cache.Fill("user25", new Profile { Locale = "en-GB" });

    public override void Run()
    {
        for (int i = 0; i < 40; i++)
        {
            _reader.LocaleOf("user" + i);
        }
    }
}

public sealed class Profile
{
    public string Theme { get; set; }

    public string Locale { get; set; }
}

public sealed class CacheEntry<T>
{
    public int Hits { get; set; }

    public T Value { get; set; }
}

public sealed class Cache<TKey, TValue>
{
    private readonly Dictionary<TKey, CacheEntry<TValue>> _entries = [];

    public CacheEntry<TValue> Entry(TKey key) => _entries[key];

    public void Reserve(TKey key) => _entries[key] = new CacheEntry<TValue>();

    public void Fill(TKey key, TValue value) => _entries[key].Value = value;
}

public sealed class ProfileReader(Cache<string, Profile> cache)
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public string LocaleOf(string user)
    {
        CacheEntry<Profile> entry = cache.Entry(user);
        entry.Hits++;
        return entry.Value.Locale;
    }
}
