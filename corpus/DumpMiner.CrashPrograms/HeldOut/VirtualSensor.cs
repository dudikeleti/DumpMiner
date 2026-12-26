// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Probes;

/// <summary>One object misses the value, and it alone has a flag set.</summary>
public sealed class VirtualSensorProgram : ComparedProgram
{
    private readonly Probe[] _probes = new Probe[500];

    public override string Name => "virtual-sensor";

    public override string Title => "One of 500 probes is virtual and has no calibration, which its reading is corrected with.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Probes.Corrector.Correct", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Probes.Probe._calibration").AsKey());

    public override IReadOnlyList<object> Objects => _probes;

    public override IReadOnlyList<Trait> Traits => [Trait.Value("_isVirtual")];

    public override void Arrange()
    {
        for (int i = 0; i < _probes.Length; i++)
        {
            _probes[i] = new Probe { _serial = 5_000 + i, _isVirtual = i == 333, _reading = 18.5 + (i * 0.37), _calibration = i == 333 ? null : new Calibration { Offset = i % 5 * 0.1 } };
        }
    }

    public override void Repair() => _probes[333]._calibration = _probes[0]._calibration;

    public override void Run() => Corrector.Correct(_probes[333]);
}

public sealed class Calibration
{
    public double Offset;
}

public sealed class Probe
{
    internal int _serial;
    internal bool _isVirtual;
    internal double _reading;
    internal Calibration _calibration;
}

public static class Corrector
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static double Correct(Probe probe) => probe._reading + probe._calibration.Offset;
}
