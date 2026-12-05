// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Banking;

internal sealed class Account(string name)
{
    public string Name { get; } = name;

    public decimal Balance { get; set; } = 100m;

#if NET9_0_OR_GREATER
    /// <summary>Guards the balance in <see cref="Ledger.TransferGuarded"/>, which does not lock the account itself.</summary>
    public Lock Guard { get; } = new();
#endif
}

internal static class Ledger
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Transfer(Account from, Account to, Barrier allHoldFirstLock)
    {
        lock (from)
        {
            allHoldFirstLock.SignalAndWait();
            lock (to)
            {
                from.Balance -= 1;
                to.Balance += 1;
            }
        }
    }

#if NET9_0_OR_GREATER
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void TransferGuarded(Account from, Account to, Barrier allHoldFirstLock)
    {
        lock (from.Guard)
        {
            allHoldFirstLock.SignalAndWait();
            lock (to.Guard)
            {
                from.Balance -= 1;
                to.Balance += 1;
            }
        }
    }
#endif
}
