// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>
/// The place in the program's code where an object is kept, however many objects of libraries are between them: the queue
/// inside a library's subject is kept where the program keeps the subject.
/// </summary>
/// <param name="Name">The field, or the variable with the method or type whose code has it.</param>
/// <param name="Subject">The field, method or type.</param>
/// <param name="IsAmongOthers">Whether an array is on the way from the place to the object: the place then has a collection of such objects.</param>
internal sealed partial record ProgramPlace(string Name, Subject Subject, bool IsAmongOthers = false)
{
    /// <summary>
    /// How a finding names an object: by the place, or by its type and the place when that has others too, or by its
    /// type and root when only libraries lead to it.
    /// </summary>
    public static string NameOf(string type, ProgramPlace? place, HeapRoot root) =>
        place is null ? $"{type} in {root.Place}" : place.IsAmongOthers ? $"{type} in {place.Name}" : place.Name;

    /// <summary>The subject that <see cref="NameOf"/> adds when it names an object by its type.</summary>
    public static IEnumerable<Subject> TypeIn(string type, ProgramPlace? place) => place is { IsAmongOthers: false } ? [] : [Subject.Type(type)];

    /// <summary>The place nearest to the end of a chain of references; null when only libraries lead there.</summary>
    public static ProgramPlace? On(HeapGraph heap, RootChain chain)
    {
        bool isAmongOthers = false;
        for (int i = chain.Path.Count - 1; i > 0; i--)
        {
            if (Of(heap, chain.Path[i - 1], chain.Path[i]) is { } place)
            {
                return place with { IsAmongOthers = isAmongOthers };
            }

            isAmongOthers |= heap.GetObject(chain.Path[i - 1]).Type?.IsArray == true;
        }

        return chain.Root is { IsField: true, Name: var name } && IsProgramField(name) ? OfField(name) with { IsAmongOthers = isAmongOthers } : null;
    }

    /// <summary>Whether a field ID names a field that the program's own code declares, not one that the compiler or a library made.</summary>
    public static bool IsProgramField(string field) => ClrTasks.IsProgramMethod(field) && !field.Contains("+<", StringComparison.Ordinal);

    private static ProgramPlace OfField(string field) => new(field, Subject.Field(field));

    /// <summary>The place that a reference from one object to another is; null when it is in a library.</summary>
    public static ProgramPlace? Of(HeapGraph heap, ulong referrer, ulong target)
    {
        ClrObject holder = heap.GetObject(referrer);
        if (holder.Type is not { DisplayName: { } type })
        {
            return null;
        }

        if (ClrTasks.AsyncMethod(type) is { } method)
        {
            return ClrTasks.IsProgramMethod(method) && VariableTo(holder, target) is { } local ? new ProgramPlace($"the variable {local} of {method}", Subject.Method(method)) : null;
        }

        if (heap.FieldId(referrer, target) is not { } field || !ClrTasks.IsProgramMethod(field))
        {
            return null;
        }

        if (IsProgramField(field))
        {
            return OfField(field);
        }

        // The variables that a lambda captures are fields of a class that the compiler puts in the type of their method.
        return ClrClosures.IsClosure(holder.Type) && type.IndexOf("+<", StringComparison.Ordinal) is > 0 and var nested && VariableTo(holder, target) is { } captured
            ? new ProgramPlace($"the variable {captured} of {type[..nested]}", Subject.Type(type[..nested]))
            : null;
    }

    // <name>5__2 is a local variable, and a plain name an argument.
    private static string? VariableTo(ClrObject holder, ulong target)
    {
        foreach (ClrReference reference in holder.EnumerateReferencesWithFields(carefully: true, considerDependantHandles: false))
        {
            if (reference.Object.Address != target)
            {
                continue;
            }

            // A box has its state machine in a field next to those of a task, and a variable of a struct type has the
            // object in one of its own.
            bool isMachine = reference.Field?.Name == "StateMachine";
            if (!isMachine && ClrTasks.IsTask(holder.Type!))
            {
                continue;
            }

            ClrReference variable = isMachine && reference.InnerField is { } inner ? inner : reference;
            if (variable.Field?.Name is { } name && VariableName().Match(name) is { Success: true } match)
            {
                return match.Groups["name"].Value;
            }
        }

        return null;
    }

    [GeneratedRegex(@"^(<(?<name>[^<>]+)>5__\d+|(?<name>[^<>$]+))$", RegexOptions.ExplicitCapture)]
    private static partial Regex VariableName();
}
