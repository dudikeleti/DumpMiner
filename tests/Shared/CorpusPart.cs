// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Tests;

/// <summary>
/// The corpus cases this test run takes when continuous integration splits a long job into parts. The variable is
/// "k/n": the run takes every n-th case from the k-th on, in the order the cases are listed, so that the n parts
/// together take every case once. Without the variable a run takes every case.
/// </summary>
internal static class CorpusPart
{
    public const string Variable = "DUMPMINER_CORPUS_PART";

    public static IEnumerable<T> Of<T>(IEnumerable<T> cases)
    {
        if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } part)
        {
            return cases;
        }

        string[] numbers = part.Split('/');
        if (numbers.Length != 2 || !int.TryParse(numbers[0], out int index) || !int.TryParse(numbers[1], out int count) || index < 1 || index > count)
        {
            throw new InvalidOperationException($"{Variable} is \"{part}\", not k/n with 1 <= k <= n.");
        }

        return cases.Where((_, position) => position % count == index - 1);
    }
}
