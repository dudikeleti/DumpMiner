// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.AsyncHangRule;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>
/// The async calls of the program that wait in a dump where the rule finds no hang. Most programs have some, so they are
/// no problem; but when a program hangs in a way that the rule doesn't know, the calls that hang are among them.
/// </summary>
internal static class WaitingCalls
{
    internal const int MaxMethods = 3;

    private const string SocketOperation = "System.Net.Sockets.Socket+AwaitableSocketAsyncEventArgs";

    // How many calls of libraries the search goes on through, from the one that waits to the program's call above them.
    private const int MaxLibraryCalls = 4;

    /// <summary>The calls of one method that wait for one kind of thing.</summary>
    /// <param name="Method">The method of the program, as a method subject names it.</param>
    /// <param name="Awaited">What each waits for.</param>
    /// <param name="Calls">How many wait.</param>
    internal sealed record Group(string Method, Awaited Awaited, int Calls);

    /// <summary>What a call waits for.</summary>
    /// <param name="Name">The thing, as in "each for a SemaphoreSlim".</param>
    /// <param name="IsOutside">Whether the network or another program ends the wait, as for the next request of an idle connection.</param>
    internal sealed record Awaited(string Name, bool IsOutside = false);

    // SocketAsyncOperation.Accept, as the field of a socket's operation holds it.
    private const int Accept = 1;

    /// <summary>
    /// What a call waits for that awaits the source of a <c>ValueTask</c>; null for a timer, which ends each wait itself, and
    /// for the next client of a server, which may never come.
    /// </summary>
    public static Awaited? SourceOfValueTask(ClrObject source) => source.Type?.DisplayName switch
    {
        ClrTimers.PeriodicTimerState => null,
        SocketOperation when source.Type.GetFieldByName("_completedOperation")?.Read<int>(source.Address, interior: false) == Accept => null,
        { } name when name.StartsWith("System.Threading.Channels.", StringComparison.Ordinal) => new("a channel"),
        { } name when name.StartsWith("System.IO.Pipelines.", StringComparison.Ordinal) => new("a pipe", IsOutside: true),
        { } name when name.StartsWith("System.Net.Sockets.", StringComparison.Ordinal) => new("a socket", IsOutside: true),
        _ => new("the source of a ValueTask"),
    };

    /// <summary>
    /// The calls that wait, by method: those that only code of the program lets go on first, and of these the methods with
    /// the most calls. A call of a library counts for the program's call that waits for it, and for none when no call does.
    /// </summary>
    /// <param name="context">The dump.</param>
    /// <param name="waits">What is waited for, and what waits.</param>
    /// <param name="budget">How many objects that wait the search may still visit.</param>
    /// <param name="cancellationToken">Ends the search.</param>
    public static List<Group> Of(RuleContext context, IEnumerable<(Awaited Awaited, WaitChain Chain)> waits, int budget, CancellationToken cancellationToken)
    {
        Dictionary<ulong, bool> libraries = [];
        return
        [
            .. waits
                .SelectMany(w => w.Chain.Calls.SelectMany(call => OfProgram(call, MaxLibraryCalls)).Select(call => (Call: call, w.Awaited)))
                .GroupBy(static c => (c.Call.Method, c.Awaited))
                .Select(static g => new Group(g.Key.Method, g.Key.Awaited, g.DistinctBy(static c => c.Call.Address).Count()))
                .OrderBy(static g => g.Awaited.IsOutside)
                .ThenByDescending(static g => g.Calls)
                .ThenBy(static g => g.Method, StringComparer.Ordinal),
        ];

        IEnumerable<Call> OfProgram(Call call, int librariesLeft)
        {
            ClrObject waiting = context.Runtime.Heap.GetObject(call.Address);
            if (!IsOfLibrary(call.RuntimeAsyncMethod?.Type.Module ?? ClrTasks.StateMachineIn(waiting)?.Type.Module))
            {
                return [call];
            }

            return librariesLeft > 0 && Chain(waiting, context.RuntimeAsync, context.ValueTaskWaits, ref budget, cancellationToken) is { } above
                ? above.Calls.SelectMany(c => OfProgram(c, librariesLeft - 1))
                : [];
        }

        bool IsOfLibrary(ClrModule? module)
        {
            if (module is null)
            {
                return false;
            }

            if (!libraries.TryGetValue(module.Address, out bool isLibrary))
            {
                libraries.Add(module.Address, isLibrary = ThreadsOfDroppedObjects.IsLibrary(context, module));
            }

            return isLibrary;
        }
    }

    /// <summary>What the verdict says of them; null when none waits.</summary>
    public static string? Sentence(List<Group> groups)
    {
        if (groups.Count == 0)
        {
            return null;
        }

        IEnumerable<string> named = groups.Take(MaxMethods)
            .Select(static g => $"{Count(g.Calls)} of {g.Method}, {(g.Calls == 1 ? "" : "each ")}for {g.Awaited.Name}");
        int more = groups.Skip(MaxMethods).Select(static g => g.Method).Except(groups.Take(MaxMethods).Select(static g => g.Method)).Count();
        return "Async calls that wait are often normal, but the place to look first if the program hangs: "
            + $"{string.Join("; ", named)}{(more == 0 ? "" : more == 1 ? "; and those of 1 more method" : $"; and those of {Count(more)} more methods")}.";
    }
}
