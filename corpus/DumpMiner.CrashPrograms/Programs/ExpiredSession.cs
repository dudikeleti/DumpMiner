// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Sessions;

/// <summary>Trap: the program throws a <c>NullReferenceException</c> itself, over something that is not a null.</summary>
public sealed class ExpiredSessionProgram : CrashProgram
{
    private Session _session;

    public override string Name => "trap-thrown-by-hand";

    public override string Title => "An expired session is rejected with a NullReferenceException that the program throws itself.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Sessions.SessionGate.Enter", MissingValue.None);

    public override void Arrange() => _session = new Session { Token = new SessionToken { Text = "abc", Expired = true } };

    public override void Repair() => _session.Token.Expired = false;

    public override void RepairDecoys() => _session.Device = "phone";

    public override void Run() => SessionGate.Enter(_session);
}

public sealed class SessionToken
{
    public string Text { get; set; }

    public bool Expired { get; set; }
}

public sealed class Session
{
    public string Device { get; set; }

    public SessionToken Token { get; set; }
}

public static class SessionGate
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Enter(Session session) =>
        session.Token.Expired ? throw new NullReferenceException("No session " + session.Token.Text + " on " + session.Device) : session.Token.Text.Length;
}
