// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Banking;

internal sealed class Account(string name)
{
    public string Name { get; } = name;

    public decimal Balance { get; set; } = 100m;
}

internal static class Ledger
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Transfer(Account from, Account to, Barrier bothHoldFirstLock)
    {
        lock (from)
        {
            bothHoldFirstLock.SignalAndWait();
            lock (to)
            {
                from.Balance -= 1;
                to.Balance += 1;
            }
        }
    }
}
