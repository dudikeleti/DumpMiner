// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;

namespace DumpMiner.CrashContract;

/// <summary>
/// The code of a <see cref="CrashProgram"/> that sets, makes and uses what was null or zero at its crash, and what a correct
/// analysis says of it.
/// </summary>
/// <remarks>
/// The labels are not written down: the living process runs each piece of code and records what it does. So a method that
/// crashes as the program does is one that does, and not one that its author takes for one.
/// </remarks>
public interface IMemberCode
{
    /// <summary>
    /// Every method but the crashing one that reads the member which the label's key names, or calls the method that it
    /// names. Each runs while the member has no value; the label is the exception that it then throws itself, if any.
    /// </summary>
    IReadOnlyList<MemberUse> Uses { get; }

    /// <summary>Every method that gives the member a value or takes it away. The label is whether it takes it away.</summary>
    IReadOnlyList<MemberChange> Sets { get; }

    /// <summary>
    /// Every method that makes an object which has the member. The label is whether the object has no value there when the
    /// method is done with it.
    /// </summary>
    IReadOnlyList<MemberChange> Makes { get; }
}

/// <summary>A <see cref="CrashProgram"/> with more code that sets, makes and uses what was null or zero at its crash.</summary>
public abstract class UsageProgram : CrashProgram, IMemberCode
{
    public abstract IReadOnlyList<MemberUse> Uses { get; }

    public virtual IReadOnlyList<MemberChange> Sets => [];

    public virtual IReadOnlyList<MemberChange> Makes => [];
}

/// <summary>A method that uses the value of a member.</summary>
/// <param name="Method">The method, as <c>Namespace.Type.Method</c>; what a lambda, an iterator or an async method does is the work of the method it is written in.</param>
/// <param name="Runs">
/// Each runs it to its end on new data without the value. A method that uses the member of more than one object, or that
/// something else than the member can keep from the use, needs a run for each: without one that gets there, the use would be
/// labelled as one that is safe.
/// </param>
public sealed record MemberUse(string Method, params Action[] Runs)
{
    /// <summary>The type of the exception that the method itself throws without the value in one of the runs; null when it throws none.</summary>
    /// <param name="code">The program's code.</param>
    /// <exception cref="InvalidOperationException">Another method threw an exception, which says nothing about this one.</exception>
    public string? Throws(Assembly code)
    {
        foreach (Action run in Runs)
        {
            try
            {
                run();
            }
            catch (Exception thrown)
            {
                return SourceMethod.ThrowerOf(thrown, code) == SourceMethod.WithoutTypeArguments(Method)
                    ? thrown.GetType().FullName
                    : throw new InvalidOperationException($"{Method} ran into an exception of another method.", thrown);
            }
        }

        return null;
    }
}

/// <summary>A method that sets a member, or makes an object that has it.</summary>
/// <param name="Method">The method, as for <see cref="MemberUse"/>; a constructor is <c>Namespace.Type..ctor</c>.</param>
/// <param name="Run">Runs it, and gives what the member of the object it set or made holds then.</param>
public sealed record MemberChange(string Method, Func<object?> Run)
{
    /// <summary>Whether the member holds nothing after it.</summary>
    public bool LeavesNothing() => Run() is null or 0;
}
