// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Pickups;

/// <summary>What an awaited call returned is null, and is used after another <c>await</c>.</summary>
public sealed class CarrierPickupProgram : CrashProgram
{
    private const string Method = "DumpMiner.CrashPrograms.Pickups.PickupDesk.PlanAsync";

    private readonly CarrierChoice _choice = new();
    private PickupDesk _desk;

    public override string Name => "carrier-pickup";

    public override string Title => "No carrier takes a parcel of this weight, and its pickup is planned with the carrier that was chosen.";

    public override bool HeldOut => true;

    public override bool HeldAtThrow => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, Method, MissingValue.Null,
        ValueSource.Local("carrier", Method).Or(ValueSource.Return("DumpMiner.CrashPrograms.Pickups.CarrierChoice.PickAsync")).AsKey(),
        ValueSource.Return("DumpMiner.CrashPrograms.Pickups.CarrierChoice.PickAsync"));

    public override void Arrange()
    {
        _choice.Add(new PickupCarrier { Name = "Bike", MaxKilos = 5 });
        _choice.Add(new PickupCarrier { Name = "Van", MaxKilos = 30 });
        _desk = new PickupDesk(_choice);
    }

    public override void Repair() => _choice.Add(new PickupCarrier { Name = "Truck", MaxKilos = 900 });

    public override void Run()
    {
        _desk.PlanAsync(12).GetAwaiter().GetResult();
        _desk.PlanAsync(120).GetAwaiter().GetResult();
    }
}

public sealed class PickupCarrier
{
    public string Name { get; set; }

    public int MaxKilos { get; set; }
}

public sealed class CarrierChoice
{
    private readonly List<PickupCarrier> _carriers = [];

    public void Add(PickupCarrier carrier) => _carriers.Add(carrier);

    public async Task<PickupCarrier> PickAsync(int kilos)
    {
        await Task.Yield();
        return _carriers.Find(c => c.MaxKilos >= kilos);
    }
}

public sealed class PickupDesk(CarrierChoice choice)
{
    private string _last;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public async Task<int> PlanAsync(int kilos)
    {
        PickupCarrier carrier = await choice.PickAsync(kilos).ConfigureAwait(false);
        await Task.Yield();
        _last = carrier.Name;
        return kilos + _last.Length;
    }
}
