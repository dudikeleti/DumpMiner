// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Sensors;

/// <summary>A nullable number without a value is cast to a number, in a statement that reads another one safely.</summary>
public sealed class SensorLevelProgram : CrashProgram
{
    private readonly List<Reading> _readings = [];

    public override string Name => "sensor-level";

    public override string Title => "A sensor reported no level, and the alarm casts the level to a number.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.InvalidOperation, "DumpMiner.CrashPrograms.Sensors.LevelAlarm.IsHigh", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Sensors.Reading.Level").AsKey());

    public override void Arrange()
    {
        for (int i = 0; i < 48; i++)
        {
            _readings.Add(new Reading { Sensor = "S" + i, Threshold = i % 4 == 0 ? null : 70, Level = i == 40 ? null : i });
        }
    }

    public override void Repair() => _readings[40].Level = 12;

    public override void RepairDecoys() => _readings[40].Threshold = 75;

    public override void Run()
    {
        foreach (Reading reading in _readings)
        {
            LevelAlarm.IsHigh(reading);
        }
    }
}

public sealed class Reading
{
    public string Sensor;
    public int? Threshold;
    public int? Level;
}

public static class LevelAlarm
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool IsHigh(Reading reading) => (int)reading.Level > (reading.Threshold ?? 80);
}
