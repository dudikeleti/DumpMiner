// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Directory;

/// <summary>A method returned null, as it does for what it does not find.</summary>
public sealed class UserGreetingProgram : CrashProgram
{
    private const string Method = "DumpMiner.CrashPrograms.Directory.Greeter.Greet";

    private readonly UserDirectory _directory = new();
    private Greeter _greeter;

    public override string Name => "user-greeting";

    public override string Title => "A session outlived its user's account, and the greeting looks the user up.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, Method, MissingValue.Null,
        ValueSource.Local("user", Method),
        ValueSource.Return("DumpMiner.CrashPrograms.Directory.UserDirectory.Find").AsKey());

    public override void Arrange()
    {
        for (int id = 1; id <= 25; id++)
        {
            _directory.Add(new User { Id = id, DisplayName = "User " + id });
        }

        _greeter = new Greeter(_directory);
    }

    public override void Repair() => _directory.Add(new User { Id = 77, DisplayName = "Robin" });

    public override void Run()
    {
        _greeter.Greet(12, "en");
        _greeter.Greet(77, "en");
    }
}

public sealed class User
{
    public int Id;
    public string DisplayName;
}

public sealed class UserDirectory
{
    private readonly List<User> _users = [];

    public void Add(User user) => _users.Add(user);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public User Find(int id)
    {
        foreach (User user in _users)
        {
            if (user.Id == id)
            {
                return user;
            }
        }

        return null;
    }
}

public sealed class Greeter(UserDirectory directory)
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public string Greet(int userId, string language)
    {
        User user = directory.Find(userId);
        string greeting = language == "nl" ? "Hallo " : "Hello ";
        return greeting + user.DisplayName.Trim();
    }
}
