// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Contacts;

/// <summary>Many objects miss the value, and nothing else goes with it.</summary>
public sealed class RandomNullsProgram : ComparedProgram
{
    private readonly List<Contact> _contacts = [];
    private int _crashes;

    public override string Name => "random-nulls";

    public override string Title => "About a quarter of 400 contacts have no phone number, which nobody has to give, and one is called.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Contacts.Dialer.Digits", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Contacts.Contact.Phone").AsKey());

    public override IReadOnlyList<object> Objects => _contacts;

    public override void Arrange()
    {
        Random random = new(20261223);
        for (int i = 0; i < 400; i++)
        {
            _contacts.Add(new Contact
            {
                Name = $"Contact {i}",
                Phone = random.Next(4) == 0 ? null : $"+31 20 {random.Next(1_000_000):D7}",
                Language = (Language)random.Next(5),
                IsCompany = random.Next(3) == 0,
                Email = random.Next(4) == 0 ? null : $"contact{i}@example.org",
            });
        }

        _crashes = _contacts.FindIndex(200, static c => c.Phone is null);
    }

    public override void Repair() => _contacts[_crashes].Phone = "+31 20 0000000";

    public override void RepairDecoys() => _contacts[_crashes].Email ??= "contact@example.org";

    public override void Run() => Dialer.Digits(_contacts[_crashes]);
}

public enum Language
{
    Dutch,
    English,
    German,
    French,
    Polish,
}

public sealed class Contact
{
    public string Name { get; init; }

    public string Phone { get; set; }

    public Language Language { get; init; }

    public bool IsCompany { get; init; }

    public string Email { get; set; }
}

public static class Dialer
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Digits(Contact contact) => contact.Phone.Replace(" ", "", StringComparison.Ordinal);
}
