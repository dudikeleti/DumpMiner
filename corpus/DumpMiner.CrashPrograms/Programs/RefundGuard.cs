// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Refunds;

/// <summary>A guard rejects a null argument, which a field of the caller's object held.</summary>
public sealed class RefundGuardProgram : CrashProgram
{
    private const string Method = "DumpMiner.CrashPrograms.Refunds.RefundDesk.Refund";

    private readonly RefundDesk _desk = new();
    private readonly List<ReturnedOrder> _returns = [];

    public override string Name => "refund-guard";

    public override string Title => "An order that was never paid is returned, and the refund's guard rejects its payment.";

    public override CrashLabel Label { get; } = new(CrashLabel.ArgumentNull, Method, MissingValue.Null,
        ValueSource.Argument("argument", "System.ArgumentNullException.ThrowIfNull"),
        ValueSource.Argument("payment", Method).AsKey(),
        ValueSource.Field("DumpMiner.CrashPrograms.Refunds.ReturnedOrder.Payment"));

    public override void Arrange()
    {
        for (int i = 0; i < 30; i++)
        {
            var order = new ReturnedOrder { Number = i, Reason = "too small" };
            if (i != 18)
            {
                order.Pay(20 + i);
            }

            _returns.Add(order);
        }
    }

    public override void Repair() => _returns[18].Payment = _returns[0].Payment;

    public override void RepairDecoys() => _returns[18].Note = "opened";

    public override void Run()
    {
        foreach (ReturnedOrder order in _returns)
        {
            _desk.Process(order);
        }
    }
}

public sealed class Payment
{
    public decimal Amount;
    public string Card;
}

public sealed class ReturnedOrder
{
    public int Number;
    public string Reason;
    public string Note;
    public Payment Payment;

    public void Pay(decimal amount) => Payment = new Payment { Amount = amount, Card = "4111" };
}

public sealed class RefundDesk
{
    private decimal _refunded;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Process(ReturnedOrder order)
    {
        if (order.Reason is not null)
        {
            Refund(order.Payment, order.Reason);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Refund(Payment payment, string reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        ArgumentNullException.ThrowIfNull(payment);
        _refunded += payment.Amount;
    }
}
