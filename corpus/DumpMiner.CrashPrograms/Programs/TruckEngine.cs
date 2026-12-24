// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Fleet;

/// <summary>The null field is declared in a base class of the object's type.</summary>
public sealed class TruckEngineProgram : CrashProgram
{
    private readonly List<Vehicle> _fleet = [];
    private readonly Garage _garage = new();

    public override string Name => "truck-engine";

    public override string Title => "A truck came in with its engine taken out, and the garage adds the engine's power to its load.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Fleet.Garage.Inspect", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Fleet.Vehicle.Engine").AsKey());

    public override void Arrange()
    {
        for (int i = 0; i < 24; i++)
        {
            _fleet.Add(i % 3 == 0 ? new Van { Plate = "V" + i, Engine = new Engine { Power = 90 } } : new Truck { Plate = "T" + i, Axles = 3, Engine = i == 17 ? null : new Engine { Power = 300 } });
        }
    }

    public override void Repair() => _fleet[17].Engine = new Engine { Power = 280 };

    public override void RepairDecoys() => _fleet[17].Driver = "Sam";

    public override void Run()
    {
        foreach (Vehicle vehicle in _fleet)
        {
            if (vehicle is Truck truck)
            {
                _garage.Inspect(truck);
            }
        }
    }
}

public sealed class Engine
{
    public int Power { get; set; }
}

public abstract class Vehicle
{
    public string Plate { get; set; }

    public string Driver { get; set; }

    public Engine Engine { get; set; }
}

public sealed class Van : Vehicle;

public sealed class Truck : Vehicle
{
    public int Axles { get; set; }
}

public sealed class Garage
{
    private int _total;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Inspect(Truck truck) => _total += (truck.Axles * 1_000) + truck.Engine.Power;
}
