// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Weighing;

internal abstract class Vehicle(string plate)
{
    public string Plate { get; } = plate;

    public abstract int TareKilograms { get; }
}

internal sealed class Truck(string plate) : Vehicle(plate)
{
    public override int TareKilograms => 7_500;
}

/// <summary>A ticket whose reference to the vehicle a copy from the scale's driver damages.</summary>
internal sealed class WeighTicket(Vehicle vehicle)
{
    private Vehicle _vehicle = vehicle;

    /// <summary>The defect: the driver's record is longer than the field it is copied to, so its tail lands on the reference.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void CopyFromDriver(nint tail) => Unsafe.As<Vehicle, nint>(ref _vehicle) = tail;

    /// <summary>Calls a virtual method on the damaged reference.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public int NetKilograms(int gross) => gross - _vehicle.TareKilograms;
}

/// <summary>The display at the scale, whose thread waits for the next ticket.</summary>
internal static class ScaleDisplay
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Show(string plate, ManualResetEventSlim shown, ManualResetEventSlim next)
    {
        shown.Set();
        next.Wait();
        GC.KeepAlive(plate);
    }
}
