// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.DriverLogs;

/// <summary>A protected field of a base class that the types derived from it use.</summary>
public sealed class DriverLogsProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.DriverLogs";

    private Truck _truck;

    public override string Name => "driver-logs";

    public override string Title => "A truck was sold without its log, and the next trip is written to it.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".Truck.Drive", MissingValue.Null,
        ValueSource.Field(At + ".Vehicle.Log").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Vehicle.get_HasLog", static () => _ = Sold().HasLog),
        new(At + ".Vehicle.get_Trips", static () => _ = Sold().Trips),
        new(At + ".Truck.Load", static () => Sold().Load(3)),
        new(At + ".Truck.Tow", static () => Sold().Tow(Sold())),
        new(At + ".Van.Drive", static () => new Van().Drive(4)),
        new(At + ".Van.Deliver", static () => new Van().Deliver(4)),
        new(At + ".Van.Park", static () => new Van().Park()),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".Vehicle..ctor", static () => new Truck(new Log()).HasLog ? "log" : null),
        new(At + ".Vehicle.Sell", static () => Sold().HasLog ? "log" : null),
        new(At + ".Van.Park", static () => { Van van = new(); van.Park(); return van.HasLog ? "log" : null; }),
    ];

    public override IReadOnlyList<MemberChange> Makes =>
    [
        new(At + ".Garage.Buy", static () => Garage.Buy().HasLog ? "log" : null),
        new(At + ".Garage.Rent", static () => Garage.Rent().HasLog ? "log" : null),
    ];

    public override void Arrange() => _truck = Sold();

    public override void Repair() => _truck.Log = new Log();

    public override void RepairDecoys() => _truck.Plate = "AB-12";

    public override void Run() => _truck.Drive(12);

    private static Truck Sold()
    {
        Truck truck = Garage.Buy();
        truck.Sell();
        return truck;
    }
}

public sealed class Log
{
    public int Distance;

    public List<string> Lines { get; } = [];
}

public abstract class Vehicle(Log log)
{
    protected internal Log Log = log;

    public string Plate { get; set; }

    public bool HasLog => Log != null;

    public int Trips
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        get => Log.Lines.Count;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Sell() => Log = null;
}

public sealed class Truck(Log log) : Vehicle(log)
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Drive(int distance) => Log.Distance += distance + (Plate ?? "").Length;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Load(int weight)
    {
        if (weight > 2 && HasLog)
        {
            Log.Lines.Add("Load");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Tow(Truck other) => other.Log == null ? 0 : Log.Distance;
}

public sealed class Van() : Vehicle(null)
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Drive(int distance) => Log.Distance += distance;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Deliver(int distance)
    {
        Log log = Log;
        if (log is not null)
        {
            log.Distance += distance;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Park()
    {
        if (Log is null)
        {
            Log = new Log { Distance = 1 };
        }

        return Log.Distance;
    }
}

public static class Garage
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Truck Buy() => new(new Log());

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Van Rent() => new();
}
