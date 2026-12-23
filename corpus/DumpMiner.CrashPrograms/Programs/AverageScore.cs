// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Scores;

/// <summary>The divisor is the count of an empty list.</summary>
public sealed class AverageScoreProgram : CrashProgram
{
    private readonly List<Exam> _exams = [];

    public override string Name => "average-score";

    public override string Title => "Nobody took an exam yet, and its average divides by the number of scores.";

    public override CrashLabel Label { get; } = new(CrashLabel.DivideByZero, "DumpMiner.CrashPrograms.Scores.Statistics.Average", MissingValue.Zero,
        ValueSource.Field("System.Collections.Generic.List<T>.Count")
            .Or(ValueSource.Field("System.Collections.Generic.List<T>._size"), ValueSource.Return("System.Collections.Generic.List<T>.get_Count")).AsKey());

    public override void Arrange()
    {
        for (int i = 0; i < 20; i++)
        {
            _exams.Add(new Exam { Subject = "Subject " + i, Scores = i == 19 ? [] : [6, 7, 8 + (i % 2)] });
        }
    }

    public override void Repair() => _exams[19].Scores.Add(8);

    public override void RepairDecoys() => _exams[19].Bonus = 1;

    public override void Run()
    {
        foreach (Exam exam in _exams)
        {
            Statistics.Average(exam);
        }
    }
}

public sealed class Exam
{
    public string Subject;
    public int Bonus;
    public List<int> Scores;
}

public static class Statistics
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Average(Exam exam)
    {
        int sum = exam.Bonus;
        for (int i = 0; i < exam.Scores.Count; i++)
        {
            sum += exam.Scores[i];
        }

        return sum / exam.Scores.Count;
    }
}
