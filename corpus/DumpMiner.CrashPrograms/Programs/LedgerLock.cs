// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Ledgers;

/// <summary>A <c>lock</c> on null: the runtime rejects it with an <c>ArgumentNullException</c>.</summary>
public sealed class LedgerLockProgram : CrashProgram
{
    private Ledger _ledger;

    public override string Name => "ledger-lock";

    public override string Title => "A ledger that was read from a file has no lock object, because only its constructor makes one.";

    public override CrashLabel Label { get; } = new(CrashLabel.ArgumentNull, "DumpMiner.CrashPrograms.Ledgers.Ledger.Post", MissingValue.Null,
        ValueSource.Argument("obj", "System.Threading.Monitor.Enter"),
        ValueSource.Field("DumpMiner.CrashPrograms.Ledgers.Ledger._gate").AsKey());

    public override void Arrange() => _ledger = Ledger.Read();

    public override void Repair() => _ledger.Open();

    public override void RepairDecoys() => _ledger.Owner = "finance";

    public override void Run() => _ledger.Post(10);
}

public sealed class Ledger
{
    private object _gate;
    private decimal _balance;

    public string Owner { get; set; }

    public static Ledger Read() => (Ledger)RuntimeHelpers.GetUninitializedObject(typeof(Ledger));

    public void Open() => _gate = new object();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public decimal Post(decimal amount)
    {
        lock (_gate)
        {
            _balance += amount;
            return _balance;
        }
    }
}
