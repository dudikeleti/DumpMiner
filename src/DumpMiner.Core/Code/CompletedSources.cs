// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>
/// Which <c>TaskCompletionSource</c> objects a callback that has not run yet will complete: its IL, and that of the methods
/// of the program that it calls, read with the objects that its delegate holds.
/// </summary>
internal sealed class CompletedSources(DumpSession session, ClrRuntime runtime)
{
    private const string Source = "System.Threading.Tasks.TaskCompletionSource";

    // The calls from the callback to the one that completes the source: Register(OnStarted), OnStarted, Signal.
    private const int MaxCalls = 3;

    private readonly CodeReader _code = new(session, runtime);

    /// <summary>
    /// The sources, by address, that running <paramref name="callback"/> with <paramref name="argument"/> completes, whichever
    /// way its code takes, and the program's files with code of it that neither the dump nor this machine has.
    /// </summary>
    public (IReadOnlySet<ulong> Completed, IReadOnlySet<string> Missing) By(ClrObject callback, ClrObject argument)
    {
        HashSet<ulong> completed = [];
        HashSet<string> missing = [];
        if (callback.Type is not { } type || ClrDelegates.Layout(type) is not { } layout)
        {
            return (completed, missing);
        }

        foreach (ClrObject one in ClrDelegates.Invocations(callback, layout))
        {
            if ((ClrDelegates.Method(one) ?? ClrDelegates.RecordedMethod(one, layout)) is not { } method)
            {
                continue;
            }

            ClrObject? target = ClrDelegates.Target(one);
            if (target is { } source && IsSource(source.Type?.DisplayName) && Completes(method.Name))
            {
                // Register(source.SetResult) has no code of the program between.
                completed.Add(source.Address);
            }
            else if (_code.Method(method) is { } body && ILFlow.Of(_code, body) is { } flow)
            {
                try
                {
                    Add(new CodeScope(flow, target is { } bound ? [bound.Address, argument.Address] : [argument.Address]), new ExpressionReader(session, runtime, _code), completed);
                }
                catch (SearchTooLongException)
                {
                    // What was found until then is right.
                }
            }
            else if (_code.Lacks(method))
            {
                missing.Add(CodeTarget.FileName(method.Type.Module));
            }
        }

        return (completed, missing);
    }

    private static void Add(CodeScope scope, ExpressionReader reader, HashSet<ulong> completed)
    {
        for (int i = 0; i < scope.Flow.Method.Operations.Count; i++)
        {
            if (scope.Flow.CallAt(i) is not { Creates: false } call)
            {
                continue;
            }

            if (IsSource(call.Method.Type))
            {
                if (Completes(call.Method.Name) && call.Argument(0) is { } source && reader.Read(new CodePlace(scope, source)).Object is { } address)
                {
                    completed.Add(address);
                }
            }
            else if (scope.Depth < MaxCalls && call.Method.Definition is (var module, _, _) && MemberScan.IsProgram(module) && reader.Enter(scope, call) is { } called)
            {
                Add(called, reader, completed);
            }
        }
    }

    // TaskCompletionSource, and TaskCompletionSource<TResult>, as metadata, C# and the runtime write it.
    private static bool IsSource(string? type) => type?.StartsWith(Source, StringComparison.Ordinal) == true && (type.Length == Source.Length || type[Source.Length] is '<' or '`');

    private static bool Completes(string? method) => method is "SetResult" or "TrySetResult" or "SetCanceled" or "TrySetCanceled" or "SetException" or "TrySetException" or "SetFromTask" or "TrySetFromTask";
}
