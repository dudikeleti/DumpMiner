// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Shipping;

/// <summary>The last of a long path of fields is null.</summary>
public sealed class ShippingLabelProgram : CrashProgram
{
    private readonly LabelPrinter _printer = new();
    private Shipment[] _shipments;

    public override string Name => "shipping-label";

    public override string Title => "An address was saved without a city, and the label prints the city in capitals.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Shipping.LabelPrinter.CityLine", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Shipping.Address.City").AsKey());

    public override void Arrange()
    {
        _shipments = new Shipment[50];
        for (int i = 0; i < _shipments.Length; i++)
        {
            var address = new Address("Harbour Street " + i, i == 31 ? null : "Rotterdam");
            _shipments[i] = new Shipment { Destination = new Site { Name = "Depot " + i, Address = address } };
        }
    }

    public override void Repair() => _shipments[31].Destination.Address.City = "Utrecht";

    public override void RepairDecoys() => _shipments[31].Destination.Contact = "Front desk";

    public override void Run()
    {
        foreach (Shipment shipment in _shipments)
        {
            _printer.CityLine(shipment);
        }
    }
}

public sealed class Address(string street, string city)
{
    public string Street = street;
    public string City = city;
}

public sealed class Site
{
    public string Name;
    public string Contact;
    public Address Address;
}

public sealed class Shipment
{
    public Site Destination;
}

public sealed class LabelPrinter
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public string CityLine(Shipment shipment) =>
        shipment.Destination.Name + ", " + shipment.Destination.Address.City.ToUpperInvariant();
}
