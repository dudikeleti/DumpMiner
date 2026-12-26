// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Servers;

/// <summary>One object misses the value and is unlike the others in another field, but the others are too few to say so.</summary>
public sealed class FewServersProgram : ComparedProgram
{
    private readonly List<Server> _servers = [];

    public override string Name => "few-servers";

    public override string Title => "One of 12 servers has no last heartbeat, and it is the only one of its region.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Servers.HealthCheck.LastSeen", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Servers.Server.LastHeartbeat").AsKey());

    public override IReadOnlyList<object> Objects => _servers;

    public override void Arrange()
    {
        for (int i = 0; i < 12; i++)
        {
            _servers.Add(new Server { Name = $"web-{i}", Region = i == 8 ? "ap-south" : "eu-west", LastHeartbeat = i == 8 ? null : new Heartbeat { At = DateTime.UnixEpoch.AddYears(56) } });
        }
    }

    public override void Repair() => _servers[8].LastHeartbeat = _servers[0].LastHeartbeat;

    public override void Run() => HealthCheck.LastSeen(_servers[8]);
}

public sealed class Heartbeat
{
    public DateTime At { get; init; }
}

public sealed class Server
{
    public string Name { get; init; }

    public string Region { get; init; }

    public Heartbeat LastHeartbeat { get; set; }
}

public static class HealthCheck
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static DateTime LastSeen(Server server) => server.LastHeartbeat.At;
}
