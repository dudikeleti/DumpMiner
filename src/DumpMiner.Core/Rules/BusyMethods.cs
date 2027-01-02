// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Code;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>
/// Tells which methods of the program can be what keeps a thread busy. One that called a delegate, as each step of a web
/// request's pipeline calls the next one, only passed the thread on: what runs below that call is another's work, and every
/// request has the step on its stack. It counts when it makes the call in a loop, which may be the one that never ends.
/// </summary>
internal sealed class BusyMethods(DumpSession? session, ClrRuntime runtime)
{
    private const string RegexNamespace = "System.Text.RegularExpressions.";

    private readonly CodeReader? _code = session is null ? null : new CodeReader(session, runtime);
    private readonly Dictionary<(ulong Method, ulong Address, string? Called), bool> _passesOn = [];

    /// <summary>The methods of the program on a thread's stack, innermost first, each with the position of its frame.</summary>
    public static IEnumerable<(ClrMethod Method, int Index)> OfProgram(ThreadActivity activity) =>
        activity.Frames.Select(static (f, i) => (f.Method, Index: i)).Where(static f => f.Method is not null && IsProgram(f.Method)).Select(static f => (f.Method!, f.Index));

    /// <summary>Whether a method is the program's or a library's, and not .NET's.</summary>
    public static bool IsProgram(ClrMethod method) => RuleSupport.IsProgramFrame(ClrMapping.MethodName(method), ClrMapping.FileName(method.Type.Module.Name));

    /// <summary>Whether a frame above the one at <paramref name="index"/> matches a regular expression.</summary>
    public static bool MatchesRegex(ThreadActivity activity, int index) =>
        activity.Frames.Take(index).Any(static f => f.Method is { } method && ClrMapping.DeclaringType(method)?.StartsWith(RegexNamespace, StringComparison.Ordinal) == true);

    /// <summary>Those of <see cref="OfProgram"/> that did not only pass the thread on. A match that backtracks without end is told by itself, whoever called it.</summary>
    public IEnumerable<(ClrMethod Method, int Index)> Of(ThreadActivity activity)
    {
        HashSet<string> passedOn = new(StringComparer.Ordinal);
        foreach (var (method, index) in OfProgram(activity))
        {
            // The method that started the state machine of an async method has the same name, and calls no delegate.
            if (PassesOn(activity, method, index) && !MatchesRegex(activity, index))
            {
                passedOn.Add(SourceName.Of(method));
            }
            else if (!passedOn.Contains(SourceName.Of(method)))
            {
                yield return (method, index);
            }
        }
    }

    /// <summary>
    /// The code that keeps the thread busy as far as its stack tells: the innermost of <see cref="Of"/>. A lambda that the
    /// method around it called, as a query does, belongs to that method; one that something else called, as an endpoint of a
    /// web application, is code of its own.
    /// </summary>
    public ProgramCode? CodeOf(ThreadActivity activity)
    {
        ProgramCode? code = null;
        foreach (var (method, _) in Of(activity))
        {
            var here = ProgramCode.Of(method);
            if (code is null || code.Value.Method == here.Method)
            {
                code = here;
            }
        }

        return code;
    }

    /// <summary>The file with the code of the method that <see cref="CodeOf"/> starts with, when nothing has that code, so whether it only passed the thread on is not known.</summary>
    public string? NotRead(ThreadActivity activity) =>
        Of(activity).FirstOrDefault() is { Method: { } method, Index: > 0 and var index } && !MatchesRegex(activity, index) && Lacks(method) ? CodeTarget.FileName(method.Type.Module) : null;

    private bool PassesOn(ThreadActivity activity, ClrMethod method, int index)
    {
        if (_code is null || index == 0)
        {
            return false;
        }

        ulong address = activity.Frames[index].InstructionPointer;
        string? called = activity.Frames.Take(index).LastOrDefault(static f => f.Method is not null)?.Method?.Name;
        if (!_passesOn.TryGetValue((method.MethodDesc, address, called), out bool passes))
        {
            try
            {
                passes = PassesOn(new CrashFrame(session!, runtime, _code, method, address, faulted: false, live: null, allRegisters: false, StaleObjects.None, resumed: false), called);
            }
            catch (BadImageFormatException)
            {
                // The dump has damaged the metadata of the method, which tells nothing then.
                passes = false;
            }

            _passesOn.Add((method.MethodDesc, address, called), passes);
        }

        return passes;
    }

    private bool Lacks(ClrMethod method)
    {
        try
        {
            return _code?.Lacks(method) == true;
        }
        catch (BadImageFormatException)
        {
            return true;
        }
    }

    private static bool PassesOn(CrashFrame frame, string? called)
    {
        if (frame.Flow is not { } flow)
        {
            return false;
        }

        // The runtime can tell no statement, or in optimized code the one before the call: then the whole method answers.
        // The method above can have the name by which a delegate is called, as a middleware's Invoke has.
        ILookup<bool, (int At, CodeMember Method)> calls = Calls(0, flow.Method.Operations.Count);
        if (frame.Statement is var (start, end))
        {
            if (Calls(start, end) is var here && (here[true].Any() || Names(here)))
            {
                calls = here;
            }
            else if (flow.Reaches(start, start))
            {
                return false;
            }
        }

        return calls[true].Any() && !Names(calls) && !calls[true].Any(c => flow.Reaches(c.At, c.At));

        bool Names(ILookup<bool, (int At, CodeMember Method)> of) => of[false].Any(c => c.Method.Name == called);

        ILookup<bool, (int At, CodeMember Method)> Calls(int from, int to) =>
            Enumerable.Range(from, to - from).Select(i => (At: i, flow.CallAt(i)?.Method)).Where(static c => c.Method is not null)
                .Select(static c => (c.At, Method: c.Method!)).ToLookup(static c => c.Method.CallsDelegate);
    }
}

/// <summary>A method as the source names it, or a lambda or a local function in it.</summary>
/// <param name="Method">The method.</param>
/// <param name="Lambda">Which lambda or local function; null for the method's own code.</param>
internal readonly record struct ProgramCode(string Method, string? Lambda)
{
    public static ProgramCode Of(ClrMethod method) => new(SourceName.Of(method), SourceName.Lambda(method));
}
