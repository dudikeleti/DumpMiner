// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Balances;

/// <summary>The objects that miss the value each have a different number, all below zero.</summary>
public sealed class NegativeBalanceProgram : ComparedProgram
{
    private readonly List<Account> _accounts = [];

    public override string Name => "negative-balance";

    public override string Title => "No statement is made for an account below zero, and one of the 8 is mailed its statement.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Balances.Mailer.Send", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Balances.Account.Statement").AsKey());

    public override IReadOnlyList<object> Objects => _accounts;

    public override IReadOnlyList<Trait> Traits => [Trait.Negative("Balance")];

    public override void Arrange()
    {
        for (int i = 0; i < 240; i++)
        {
            bool below = i % 30 == 12;
            _accounts.Add(new Account { Number = 900_000 + i, Balance = below ? -1.25m * (i + 1) : 17.5m * i, Statement = below ? null : $"Statement {i}" });
        }
    }

    public override void Repair() => _accounts[72].Statement = "Statement";

    public override void Run() => Mailer.Send(_accounts[72]);
}

public sealed class Account
{
    public long Number { get; init; }

    public decimal Balance { get; init; }

    public string Statement { get; set; }
}

public static class Mailer
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Send(Account account) => account.Statement.Length;
}
