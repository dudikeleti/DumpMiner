// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Invoicing;

internal sealed class Payer(string name)
{
    public string Name { get; } = name;
}

internal sealed class Invoice(string number, decimal amount, Payer? payer)
{
    public string Number { get; } = number;

    public decimal Amount { get; } = amount;

    /// <summary>Null when the office sent no name.</summary>
    public Payer? Payer { get; } = payer;
}

/// <summary>Imports the invoices of several offices at the same time.</summary>
internal sealed class InvoiceImport
{
    private readonly List<Invoice> _archive = [];
    private readonly List<string> _labels = [];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Run(IReadOnlyList<string> offices)
    {
        var imports = new Task[offices.Count];
        for (int i = 0; i < imports.Length; i++)
        {
            string rows = offices[i];
            imports[i] = Task.Run(() => Import(rows));
        }

        Task.WaitAll(imports);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Import(string rows)
    {
        if (rows.Length == 0)
        {
            throw new InvalidOperationException("The office sent no invoices.");
        }

        foreach (string row in rows.Split(';'))
        {
            string[] fields = row.Split(',');
            var invoice = new Invoice(fields[0], decimal.Parse(fields[1], CultureInfo.InvariantCulture), fields.Length > 2 ? new Payer(fields[2]) : null);
            lock (_archive)
            {
                _archive.Add(invoice);
                _labels.Add(Label(invoice));
            }
        }
    }

    // The defect: an invoice need not have a payer, but its name is read all the same.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string Label(Invoice invoice) => string.Concat(invoice.Number, " ", invoice.Payer!.Name);
}
