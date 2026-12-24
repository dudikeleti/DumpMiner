// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Ratios;

/// <summary>Trap: a <c>DivideByZeroException</c> that the program throws itself, for a rule of its own.</summary>
public sealed class RatioRuleProgram : CrashProgram
{
    private Ratio _ratio;

    public override string Name => "trap-division-rule";

    public override string Title => "A ratio whose parts are equal is refused with a DivideByZeroException that the program throws itself.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.DivideByZero, "DumpMiner.CrashPrograms.Ratios.Ratio.Percent", MissingValue.None);

    public override void Arrange() => _ratio = new Ratio { Part = 5, Whole = 5 };

    public override void Repair() => _ratio.Whole = 10;

    public override void RepairDecoys() => _ratio.Rounding = 1;

    public override void Run() => _ratio.Percent();
}

public sealed class Ratio
{
    public int Part { get; set; }

    public int Whole { get; set; }

    public int Rounding { get; set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Percent() => Whole == Part ? throw new DivideByZeroException("The whole is the part") : (100 * Part / Whole) + Rounding;
}
