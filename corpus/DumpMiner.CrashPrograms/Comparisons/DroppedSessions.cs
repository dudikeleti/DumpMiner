// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.OpenSessions;

/// <summary>Many more objects of the type miss the value, and nothing references them any more.</summary>
public sealed class DroppedSessionsProgram : ComparedProgram
{
    private readonly List<Session> _sessions = [];

    public override string Name => "dropped-sessions";

    public override string Title => "One of 70 open sessions has no user. The sessions that were closed have none either, and nothing holds them.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.OpenSessions.SessionList.UserOf", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.OpenSessions.Session.User").AsKey());

    public override IReadOnlyList<object> Objects => _sessions;

    public override void Arrange()
    {
        for (int i = 0; i < 70; i++)
        {
            _sessions.Add(new Session { Id = i, User = i == 44 ? null : $"user{i}" });
        }

        CloseSome();
    }

    public override void Repair() => _sessions[44].User = "user44";

    public override void Run() => SessionList.UserOf(_sessions[44]);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void CloseSome()
    {
        List<Session> closing = [.. Enumerable.Range(1_000, 200).Select(static i => new Session { Id = i, User = $"user{i}" })];
        foreach (Session session in closing)
        {
            session.User = null;
        }
    }
}

public sealed class Session
{
    public int Id { get; init; }

    public string User { get; set; }
}

public static class SessionList
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string UserOf(Session session) => session.User.Trim();
}
