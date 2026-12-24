// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Emails;

/// <summary>An async method crashes after an <c>await</c>, and the dump is taken where it threw.</summary>
public class InvoiceEmailProgram : CrashProgram
{
    private const string Method = "DumpMiner.CrashPrograms.Emails.InvoiceMailer.SendAsync";

    private readonly InvoiceStore _store = new();
    private InvoiceMailer _mailer;

    public override string Name => "invoice-email";

    public override string Title => "An invoice without a customer is loaded, and mailed to the customer's address.";

    public override bool HeldAtThrow => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, Method, MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Emails.MailedInvoice.Customer").AsKey());

    public override void Arrange()
    {
        for (int i = 0; i < 40; i++)
        {
            _store.Add(new MailedInvoice { Number = i, Customer = i == 28 ? null : new MailedCustomer { Email = $"c{i}@example.org" } });
        }

        _mailer = new InvoiceMailer(_store);
    }

    public override void Repair() => _store.Get(28).Customer = _store.Get(0).Customer;

    public override void RepairDecoys() => _store.Get(28).Memo = "second reminder";

    public override void Run()
    {
        _mailer.SendAsync(3, "Reminder").GetAwaiter().GetResult();
        _mailer.SendAsync(28, "Reminder").GetAwaiter().GetResult();
    }
}

/// <summary>The same program, dumped where nothing caught the exception: the async method that threw is over.</summary>
public sealed class InvoiceEmailRethrownProgram : InvoiceEmailProgram
{
    public override string Name => "invoice-email-rethrown";

    public override bool HeldAtThrow => false;
}

public sealed class MailedCustomer
{
    public string Email { get; set; }
}

public sealed class MailedInvoice
{
    public int Number { get; set; }

    public string Memo { get; set; }

    public MailedCustomer Customer { get; set; }
}

public sealed class InvoiceStore
{
    private readonly List<MailedInvoice> _invoices = [];

    public void Add(MailedInvoice invoice) => _invoices.Add(invoice);

    public MailedInvoice Get(int number) => _invoices[number];

    public async Task<MailedInvoice> LoadAsync(int number)
    {
        await Task.Yield();
        return Get(number);
    }
}

public sealed class InvoiceMailer(InvoiceStore store)
{
    private int _sent;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public async Task<string> SendAsync(int number, string subject)
    {
        MailedInvoice invoice = await store.LoadAsync(number).ConfigureAwait(false);
        string line = invoice.Customer.Email + ": " + subject;
        await Task.Yield();
        _sent++;
        return line;
    }
}
