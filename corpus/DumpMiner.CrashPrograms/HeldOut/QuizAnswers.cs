// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.QuizAnswers;

/// <summary>Records that lambdas, iterators and async code make and use.</summary>
public sealed class QuizAnswersProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.QuizAnswers";

    private Answer _answer;

    public override string Name => "quiz-answers";

    public override string Title => "A question was skipped, and the score asks whether the answer to it is right.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".Score.Points", MissingValue.Null,
        ValueSource.Field(At + ".Answer.Choice").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Score.Total", static () => Score.Total(Quiz.SkipAll([1, 2]))),
        new(At + ".Score.Given", static () => Score.Given(Quiz.SkipAll([1, 2]))),
        new(At + ".Score.Letters", static () => _ = Score.Letters(Quiz.SkipAll([1, 2])).ToArray()),
        new(At + ".Score.LetterAsync", static () => Score.LetterAsync(Quiz.Skip(1)).GetAwaiter().GetResult()),
        new(At + ".Score.Same", static () => Score.Same(Quiz.Skip(1), Quiz.Choose(1, 'b'))),
        new(At + ".Answer..ctor", static () => _ = Quiz.Skip(1) with { Remark = "again" }),
        new(At + ".Answer.Equals", static () => _ = Quiz.Skip(1).Equals(Quiz.Skip(1))),
        new(At + ".Answer.GetHashCode", static () => _ = Quiz.Skip(1).GetHashCode()),
        new(At + ".Answer.PrintMembers", static () => _ = Quiz.Skip(1).ToString()),
        new(At + ".Answer.Deconstruct", static () => _ = Quiz.Skip(1) is var (_, choice) && choice is null),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".Answer..ctor", static () => Quiz.Choose(1, 'b').Choice),
        new(At + ".Quiz.Clear", static () => Quiz.Clear(Quiz.Choose(1, 'b')).Choice),
    ];

    public override IReadOnlyList<MemberChange> Makes =>
    [
        new(At + ".Quiz.Skip", static () => Quiz.Skip(1).Choice),
        new(At + ".Quiz.Choose", static () => Quiz.Choose(1, 'b').Choice),
        new(At + ".Quiz.SkipAll", static () => Quiz.SkipAll([1, 2])[0].Choice),
        new(At + ".Quiz.SkipEach", static () => Quiz.SkipEach(2).First().Choice),
        new(At + ".Quiz.SkipAsync", static () => Quiz.SkipAsync(1).GetAwaiter().GetResult().Choice),
        new(At + ".Quiz.PointsOfSkippedAsync", static () => Points(static () => Quiz.PointsOfSkippedAsync(1).GetAwaiter().GetResult())),
        new(At + ".Answer.<Clone>$", static () => (Quiz.Choose(1, 'b') with { Remark = "again" }).Choice),
    ];

    public override void Arrange() => _answer = Quiz.SkipAll([3])[0];

    public override void Repair() => _answer = _answer with { Choice = new Choice('b', true) };

    public override void RepairDecoys() => _answer.Remark = "later";

    public override bool RepairWritesTheValue => false;

    public override void Run() => Score.Points(_answer);

    private static object Points(Func<int> points)
    {
        try
        {
            return points();
        }
        catch (NullReferenceException)
        {
            return null;
        }
    }
}

public sealed record Choice(char Letter, bool Right);

public sealed record Answer(int Question, Choice Choice)
{
    public string Remark { get; set; }
}

public static class Quiz
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Answer Skip(int question) => new(question, null) { Remark = "skipped" };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Answer Choose(int question, char letter) => new(question, new Choice(letter, letter == 'b'));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Answer[] SkipAll(int[] questions) => Array.ConvertAll(questions, static q => new Answer(q, null));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static IEnumerable<Answer> SkipEach(int questions)
    {
        for (int i = 0; i < questions; i++)
        {
            yield return new Answer(i, null);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static async Task<Answer> SkipAsync(int question)
    {
        await Task.Yield();
        return new Answer(question, null);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static async Task<int> PointsOfSkippedAsync(int question)
    {
        var answer = new Answer(question, null);
        await Task.Yield();
        return Score.Points(answer);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Answer Clear(Answer answer) => answer with { Choice = null, Remark = "cleared" };
}

public static class Score
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Points(Answer answer) => answer.Choice.Right ? 10 : 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Total(Answer[] answers) => answers.Where(static a => a.Choice.Right).Sum(static a => 10 * a.Question);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Given(Answer[] answers) => answers.Count(static a => a.Choice is not null);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static IEnumerable<char> Letters(Answer[] answers)
    {
        foreach (Answer answer in answers)
        {
            yield return answer.Choice.Letter;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static async Task<char> LetterAsync(Answer answer)
    {
        await Task.Yield();
        return answer.Choice.Letter;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Same(Answer one, Answer other) => one.Choice?.Letter == other.Choice?.Letter;
}
