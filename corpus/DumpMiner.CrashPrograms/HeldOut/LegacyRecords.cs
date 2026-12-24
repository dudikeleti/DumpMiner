// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Archive;

/// <summary>What the objects share is in a field of their base class.</summary>
public sealed class LegacyRecordsProgram : ComparedProgram
{
    private readonly Dictionary<int, PatientRecord> _records = [];

    public override string Name => "legacy-records";

    public override string Title => "The records that came from the old system have no checksum, and one of the 25 is verified.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Archive.Verifier.FirstByte", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Archive.PatientRecord.Checksum").AsKey());

    public override IReadOnlyList<object> Objects => [.. _records.Values];

    public override IReadOnlyList<Trait> Traits => [Trait.Value("System")];

    public override void Arrange()
    {
        for (int i = 0; i < 610; i++)
        {
            bool old = i is >= 200 and < 225;
            _records.Add(i, new PatientRecord { Id = i, System = old ? 'L' : i % 3 == 0 ? 'A' : 'B', Checksum = old ? null : [(byte)i, 1, 2], Weight = 40f + (i % 60) });
        }
    }

    public override void Repair() => _records[211].Checksum = _records[0].Checksum;

    public override void Run() => Verifier.FirstByte(_records[211]);
}

public abstract class ArchivedRecord
{
    public int Id { get; init; }

    public char System { get; init; }
}

public sealed class PatientRecord : ArchivedRecord
{
    public byte[] Checksum { get; set; }

    public float Weight { get; init; }
}

public static class Verifier
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static byte FirstByte(PatientRecord record) => record.Checksum[0];
}
