// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace DumpMiner.Corpus.Scenarios.Contracts;

/// <summary>A state of a contract, which knows the state before it.</summary>
internal sealed class Revision(Revision? before, int number)
{
    public const int TextSize = 2048;

    public Revision? Before { get; private set; } = before;

    public int Number { get; } = number;

    public byte[] Text { get; } = new byte[TextSize];

    /// <summary>Forgets the states before this one.</summary>
    public void Archive() => Before = null;
}

/// <summary>A contract that its parties change all the time.</summary>
internal sealed class Contract
{
    private Revision _latest = new(before: null, number: 1);

    public int Changes => _latest.Number - 1;

    // The defect, unless somebody archives: the newest state is all that is ever asked for, and it keeps every older one.
    public void Change() => _latest = new Revision(_latest, _latest.Number + 1);

    public void Archive() => _latest.Archive();
}

/// <summary>What was said in a meeting.</summary>
internal sealed class Minutes(int longest)
{
    private readonly StringBuilder _text = new();

    public int Length => _text.Length;

    public void Say(string sentence)
    {
        _text.Append(sentence);
        if (_text.Length > longest)
        {
            // More than the new sentence, so that it does not have to be done for each.
            _text.Remove(0, _text.Length - (longest / 10 * 9));
        }
    }
}

/// <summary>Questions to the land registry, which it answers by their numbers, or not at all.</summary>
internal sealed class RegistryDesk
{
    private readonly ConcurrentDictionary<int, TaskCompletionSource<string>> _asked = new();
    private int _number;

    public int Open => _asked.Count;

    // The defect: a question that got no answer in time stays in the table.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public async Task<string?> AskAsync(string question, TimeSpan patience)
    {
        var answer = new TaskCompletionSource<string>(question, TaskCreationOptions.RunContinuationsAsynchronously);
        int number = Interlocked.Increment(ref _number);
        _asked[number] = answer;
        try
        {
            string text = await answer.Task.WaitAsync(patience).ConfigureAwait(false);
            _asked.TryRemove(number, out _);
            return text;
        }
        catch (TimeoutException)
        {
            return null;
        }
    }
}

/// <summary>The office that keeps them.</summary>
internal static class Office
{
    public static readonly RegistryDesk Registry = new();

    /// <summary>The questions that somebody waits for.</summary>
    public static readonly List<Task<string?>> Asking = [];

    public static Contract Lease { get; } = new();

    /// <summary>Contracts whose older states are archived now and then.</summary>
    public static IReadOnlyList<Contract> Sales { get; } = [.. Enumerable.Range(0, 200).Select(static _ => new Contract())];

    public static Minutes Assembly { get; } = new(longest: int.MaxValue);

    /// <summary>The last part of what is said in a hall, which never closes.</summary>
    public static Minutes Hall { get; } = new(longest: 12_000_000);

    public static string Sentence(int number) => string.Create(CultureInfo.InvariantCulture, $"Item {number}: the parties agree on what they agreed on before, with one more exception. ");
}
