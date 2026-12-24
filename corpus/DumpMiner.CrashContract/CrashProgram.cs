// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;

namespace DumpMiner.CrashContract;

/// <summary>
/// A small program that crashes at one statement because a value there was null or zero, and the label that says which.
/// An instance is one run of the program: <see cref="Arrange"/> builds its data, <see cref="Run"/> crashes.
/// </summary>
/// <remarks>
/// The label is checked against the runtime, not against DumpMiner: <see cref="Run"/> must throw what the label says
/// where it says, must still throw after <see cref="RepairDecoys"/>, and must finish after <see cref="Repair"/>, which
/// writes nothing but the labelled value.
/// </remarks>
public abstract class CrashProgram
{
    /// <summary>Stable identifier, such as <c>order-discount</c>.</summary>
    public abstract string Name { get; }

    /// <summary>What the program does and why it crashes, in one sentence.</summary>
    public abstract string Title { get; }

    /// <summary>What a correct analysis says of the crash.</summary>
    public abstract CrashLabel Label { get; }

    /// <summary>The assembly of the code that crashes, which the label is about.</summary>
    public virtual Assembly Code => GetType().Assembly;

    /// <summary>
    /// Whether the program is held out: no output of the analysis on its dumps is looked at while the analysis is built,
    /// only once, to measure it.
    /// </summary>
    public virtual bool HeldOut => false;

    /// <summary>
    /// Whether the dump is taken where the exception is thrown rather than where nothing catches it: for an async method,
    /// which catches its own exceptions to store them in its task.
    /// </summary>
    public virtual bool HeldAtThrow => false;

    /// <summary>Builds the program's data, with the defect in it.</summary>
    public abstract void Arrange();

    /// <summary>Gives the labelled value, and nothing else, the value it should have had.</summary>
    public abstract void Repair();

    /// <summary>
    /// Whether <see cref="Repair"/> writes the labelled field or element itself. False where the label is what a method
    /// returned, or where only the program's own code can write the value in time.
    /// </summary>
    public virtual bool RepairWritesTheValue => Label.Sources.FirstOrDefault(static s => s.Key)?.Kind is SourceKind.Field or SourceKind.Static or SourceKind.Element
        || Label.Sources.Any(static s => s.Kind == SourceKind.Field);

    /// <summary>Gives the other null or zero values that the crashing statement is near to a value, which must not help.</summary>
    public virtual void RepairDecoys()
    {
    }

    /// <summary>Runs the code that crashes. On repaired data it finishes, however often it runs.</summary>
    public abstract void Run();

    /// <summary>What the rest of the program does after the exception was thrown and before the dump is taken.</summary>
    public virtual void AfterThrow()
    {
    }
}
