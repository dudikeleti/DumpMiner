// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Loading;

/// <summary>Every object misses the value, as when the query that loaded them did not ask for it.</summary>
public sealed class NeverLoadedProgram : ComparedProgram
{
    private Invoice[] _invoices;

    public override string Name => "never-loaded";

    public override string Title => "All 80 invoices were loaded without their customer, and the address of one is printed.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Loading.InvoicePrinter.Address", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Loading.Invoice.Customer").AsKey());

    public override IReadOnlyList<object> Objects => _invoices;

    public override void Arrange() => _invoices = [.. Enumerable.Range(1, 80).Select(static i => new Invoice { Id = i, CustomerId = i % 9, IsPaid = i % 4 != 0 })];

    public override void Repair() => _invoices[50].Customer = new Customer { Address = "Damrak 1" };

    public override void Run() => InvoicePrinter.Address(_invoices[50]);
}

public sealed class Customer
{
    public string Address { get; init; }
}

public sealed class Invoice
{
    public int Id { get; init; }

    public int CustomerId { get; init; }

    public Customer Customer { get; set; }

    public bool IsPaid { get; init; }
}

public static class InvoicePrinter
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Address(Invoice invoice) => invoice.Customer.Address;
}
