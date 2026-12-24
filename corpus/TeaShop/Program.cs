// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace TeaShop;

/// <summary>Runs every night, after the shop has closed.</summary>
public static class Program
{
    public static void Main()
    {
        NightlyRun run = new(Today.Orders());
        Console.WriteLine($"Mailing the receipts of {run.Orders.Count} orders.");
        run.MailReceipts();
        Console.WriteLine("Done.");
    }
}
