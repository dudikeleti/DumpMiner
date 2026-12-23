// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Routes;

/// <summary>A loop walks a linked list past its end.</summary>
public sealed class RouteStopProgram : CrashProgram
{
    private const string Method = "DumpMiner.CrashPrograms.Routes.Route.Find";

    private Route _route;

    public override string Name => "route-stop";

    public override string Title => "A stop that is not on the route is looked for, and the search walks past the last stop.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, Method, MissingValue.Null,
        ValueSource.Local("stop", Method),
        ValueSource.Field("DumpMiner.CrashPrograms.Routes.Stop.Next").AsKey());

    public override void Arrange() => _route = new Route("Centraal", "Dam", "Spui", "Muntplein", "Vijzelgracht");

    public override void Repair() => _route.Last.Next = new Stop("Weesperplein");

    public override void Run() => _route.Find("Weesperplein");
}

public sealed class Stop(string name)
{
    public string Name { get; } = name;

    public Stop Next { get; set; }
}

public sealed class Route
{
    private readonly Stop _first;

    public Route(string first, params string[] others)
    {
        _first = Last = new Stop(first);
        foreach (string name in others)
        {
            Add(name);
        }
    }

    public Stop Last { get; private set; }

    public void Add(string name)
    {
        var stop = new Stop(name);
        Last.Next = stop;
        Last = stop;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Stop Find(string name)
    {
        Stop stop = _first;
        while (stop.Name != name)
        {
            stop = stop.Next;
        }

        return stop;
    }
}
