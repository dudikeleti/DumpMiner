// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Checkouts;

/// <summary>A service behind an interface was never given to the object that calls it.</summary>
public sealed class CheckoutGatewayProgram : CrashProgram
{
    private Checkout _checkout;

    public override string Name => "checkout-gateway";

    public override string Title => "A checkout was made without its payment gateway, and calls it through its interface.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Checkouts.Checkout.Pay", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Checkouts.Checkout._gateway").AsKey());

    public override void Arrange() => _checkout = new Checkout(new ConsoleAudit(), gateway: null);

    public override void Repair() => _checkout.Use(new CardGateway());

    public override void Run() => _checkout.Pay(30);
}

public interface IPaymentGateway
{
    string Charge(decimal amount, string currency);
}

public interface IAudit
{
    void Write(string text);
}

public sealed class CardGateway : IPaymentGateway
{
    public string Charge(decimal amount, string currency) => "ok";
}

public sealed class ConsoleAudit : IAudit
{
    public int Entries;

    public void Write(string text) => Entries++;
}

public sealed class Checkout(IAudit audit, IPaymentGateway gateway)
{
    private readonly IAudit _audit = audit;
    private IPaymentGateway _gateway = gateway;

    public void Use(IPaymentGateway gateway) => _gateway = gateway;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public string Pay(decimal amount)
    {
        _audit.Write("pay");
        string receipt = _gateway.Charge(amount, "EUR");
        _audit.Write(receipt);
        return receipt;
    }
}
