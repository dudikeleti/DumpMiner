// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Payments;

/// <summary>One object misses the value, and it alone has a value in another field that no other object has.</summary>
public sealed class TestCurrencyProgram : ComparedProgram
{
    private static readonly string[] Currencies = ["EUR", "USD", "GBP", "SEK"];

    private readonly List<Payment> _payments = [];

    public override string Name => "test-currency";

    public override string Title => "One payment of 600 is in a currency for tests, for which no account is found.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Payments.Ledger.Book", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Payments.Payment._account").AsKey());

    public override IReadOnlyList<object> Objects => _payments;

    public override IReadOnlyList<Trait> Traits => [Trait.Value("_currency")];

    public override void Arrange()
    {
        Dictionary<string, Account> accounts = Currencies.ToDictionary(static c => c, static c => new Account());
        for (int i = 0; i < 600; i++)
        {
            string currency = i == 431 ? "XTS" : Currencies[i % Currencies.Length];
            _payments.Add(new Payment(Guid.NewGuid(), 5 + (i * 13 % 997), currency, accounts.GetValueOrDefault(currency)));
        }
    }

    public override void Repair() => _payments[431]._account = _payments[0]._account;

    public override void Run() => Ledger.Book(_payments[431]);
}

public sealed class Account
{
    public decimal Balance;
}

public sealed class Payment(Guid id, decimal amount, string currency, Account account)
{
    internal readonly Guid _id = id;
    internal readonly decimal _amount = amount;
    internal readonly string _currency = currency;
    internal Account _account = account;
}

public static class Ledger
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Book(Payment payment) => payment._account.Balance += payment._amount;
}
