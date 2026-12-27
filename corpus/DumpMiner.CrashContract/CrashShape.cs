// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.CrashContract;

/// <summary>
/// One statement that crashes because a value in it was null or zero, to see how an analysis reads code of its shape.
/// </summary>
/// <remarks>
/// A <see cref="CrashProgram"/> proves its label by a run on repaired data. A shape is one line whose label a reader can
/// see, so that there can be many of them; only what it throws is checked.
/// </remarks>
/// <param name="Name">The type and the method of the statement, such as <c>AccessShapes.ArrayLength</c>.</param>
/// <param name="Exception">Full name of the type of the exception.</param>
/// <param name="Value">What the crash found where a value should be.</param>
/// <param name="Run">Runs the statement, which crashes each time.</param>
/// <param name="Sources">
/// Where the null or zero was, as in <see cref="CrashLabel"/>. Empty for a trap, and for a value that was computed and
/// held nowhere, whose <see cref="Expression"/> an analysis can still name.
/// </param>
public sealed record CrashShape(string Name, string Exception, MissingValue Value, Action Run, params IReadOnlyList<ValueSource> Sources)
{
    /// <summary>
    /// The expression that was null or zero, as the source has it, where <see cref="Sources"/> do not tell it from the others of the
    /// statement: no place held the value, or the same field of several objects is read. Null where they do.
    /// </summary>
    public string? Expression { get; init; }

    /// <summary>Whether the dump is taken where the exception is thrown, as for <see cref="CrashProgram.HeldAtThrow"/>.</summary>
    public bool HeldAtThrow { get; init; }
}
