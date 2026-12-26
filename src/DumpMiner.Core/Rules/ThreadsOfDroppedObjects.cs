// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections;
using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>
/// Threads that a library started for an object of its own, such as the thread with which a client reads its connection,
/// where the program dropped the object without disposing it. Only the thread still knows the object, so nothing can
/// dispose it any more and the thread never ends. Far fewer of them than of a program's own threads are a leak.
/// </summary>
internal static class ThreadsOfDroppedObjects
{
    public static readonly CompositeFormat Message = CompositeFormat.Parse(
        "{0} outside the thread pool run {1}, each for a {2} that nothing else references, so nothing can dispose it and end its thread.");

    internal const int MinThreads = 20;

    /// <summary>
    /// The library whose method some threads run; null when it is the program's own. A thread of the program's own can well
    /// dispose the object that it works for itself, such as the one that serves a connection.
    /// </summary>
    /// <param name="context">The dump.</param>
    /// <param name="method">The method.</param>
    /// <param name="thread">One of the threads.</param>
    public static ClrModule? LibraryOf(RuleContext context, string method, ThreadActivity thread) =>
        thread.Frames.Select(static f => f.Method).OfType<ClrMethod>().FirstOrDefault(m => ClrMapping.MethodName(m) == method)?.Type.Module is { } library && IsLibrary(context, library) ? library : null;

    /// <summary>The finding on the threads that run one method of a library; null when they are not of this kind.</summary>
    /// <param name="context">The dump.</param>
    /// <param name="library">The library, whose own objects count, not what the program gave it to work on.</param>
    /// <param name="method">The method of the library that the threads run.</param>
    /// <param name="threads">The threads.</param>
    /// <param name="stacks">Their different stacks, the one with the most threads first.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public static Finding? Find(RuleContext context, ClrModule library, string method, IReadOnlyList<ThreadActivity> threads, IReadOnlyList<ThreadGroupEvidence> stacks, CancellationToken cancellationToken)
    {
        HeapDominators dominators = context.Dominators;
        ReferenceGraph graph = dominators.Graph;
        HashSet<string> names = [.. threads.Select(static t => HeapGraph.StackRootName(t.Thread.ManagedThreadId))];
        List<int> stackRoots = [];
        List<int> others = [];
        for (int root = ReferenceGraph.VirtualRoot + 1; root < graph.FirstObject; root++)
        {
            // A thread that runs a task also has it in a static field of its own.
            GraphRoot from = graph.Root(root)!;
            if (from.Kind == RootKind.Stack && names.Contains(from.Name))
            {
                stackRoots.Add(root);
            }
            else if (!from.Name.EndsWith("System.Threading.Tasks.Task.t_currentTask", StringComparison.Ordinal))
            {
                others.Add(root);
            }
        }

        var reached = new BitArray(graph.NodeCount);
        Visit(others, reached, static _ => { });
        Dictionary<int, bool> disposable = [];
        Dictionary<int, HashSet<int>> dropped = [];
        foreach (int root in stackRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Dictionary<int, int> ofThread = [];
            bool ends = false;
            Visit([root], new BitArray(reached), node =>
            {
                foreach (int next in graph.Graph.Successors(node))
                {
                    ends |= reached[next] && graph.Type(next) is { } known && CanEnd(known, next);
                }

                if (graph.Type(node) is { } type && IsDisposable(graph.TypeNumber(node), type) &&
                    (!ofThread.TryGetValue(graph.TypeNumber(node), out int other) || dominators.Retained(node) > dominators.Retained(other)))
                {
                    ofThread[graph.TypeNumber(node)] = node;
                }
            });
            if (!ends)
            {
                foreach ((int type, int node) in ofThread)
                {
                    (dropped.TryGetValue(type, out HashSet<int>? of) ? of : dropped[type] = []).Add(node);
                }
            }
        }

        // The client itself, not the handle that it wraps.
        return dropped
            .Where(static d => d.Value.Count >= MinThreads)
            .OrderByDescending(static d => d.Value.Count)
            .ThenBy(d => IsHandle(graph.Types[d.Key]))
            .ThenByDescending(d => d.Value.Sum(dominators.Retained))
            .Select(d => Report(context, method, graph.Types[d.Key], [.. d.Value], stacks))
            .FirstOrDefault();

        // Something that the program still has can end the thread: a source of cancellation, or an object of the library that
        // can be disposed, such as the pool that the thread works for.
        bool CanEnd(ClrType type, int node) => type.Name == "System.Threading.CancellationTokenSource" || IsDisposable(graph.TypeNumber(node), type);

        bool IsDisposable(int number, ClrType type)
        {
            if (!disposable.TryGetValue(number, out bool isDisposable))
            {
                disposable.Add(number, isDisposable = type.Module?.Address == library.Address && MetadataNames.Implements(type, "System.IDisposable"));
            }

            return isDisposable;
        }

        void Visit(List<int> from, BitArray seen, Action<int> visit)
        {
            Stack<int> pending = new(from);
            while (pending.TryPop(out int node))
            {
                visit(node);
                foreach (int next in graph.Graph.Successors(node))
                {
                    if (!seen[next])
                    {
                        seen[next] = true;
                        pending.Push(next);
                    }
                }
            }
        }
    }

    private static Finding Report(RuleContext context, string method, ClrType type, List<int> dropped, IReadOnlyList<ThreadGroupEvidence> stacks)
    {
        HeapGraph heap = context.Heap;
        ReferenceGraph graph = context.Dominators.Graph;
        string typeName = type.DisplayName ?? HeapGraph.UnknownType;
        List<string> stackIds = [.. stacks.Take(ExcessiveThreadsRule.MaxStacks).Select(context.AddEvidence)];
        string countId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{ShortName(typeName)} objects that only the stacks of the library's threads keep alive",
            Name = "objects-kept-alive-by-threads",
            Value = dropped.Count,
            Unit = CounterUnit.Count,
            Objects = FirstObjects(context.Runtime.Heap, dropped.Select(graph.Address)),
        });
        return context.CreateFinding(
            FindingRole.Cause,
            Severity.Medium,
            GivenStackGaps(Confidence.Medium, heap.UnscannedStacks),
            arguments:
            [
                new MessageArgument { Text = string.Create(CultureInfo.InvariantCulture, $"{Count(dropped.Count)} threads"), EvidenceId = countId },
                new MessageArgument { Text = method, EvidenceId = stackIds[0] },
                new MessageArgument { Text = typeName, EvidenceId = countId },
            ],
            subjects: [Subject.Method(method), Subject.Type(typeName)],
            evidenceIds: [countId, .. stackIds, .. StackGapEvidence(context, heap)],
            messageFormat: Message,
            doubt: DoubtGivenStackGaps("One dump cannot show whether something is about to end these threads.", heap.UnscannedStacks));
    }

    /// <summary>Whether a module is no part of the program: another file than the one with the entry point, and not named like it, as the assemblies of one product are.</summary>
    internal static bool IsLibrary(RuleContext context, ClrModule module) =>
        context.Stacks.Activities.SelectMany(static a => a.Frames.Select(static f => f.Method).OfType<ClrMethod>()).FirstOrDefault(static m => ThreadTable.IsEntryPointName(ClrMapping.MethodName(m)))
            is { Type.Module: { } program } && ProductOf(program) is { } product && ProductOf(module) is { } other && !other.Equals(product, StringComparison.OrdinalIgnoreCase);

    // The first part of an assembly's name: Contoso for Contoso.Orders.dll.
    private static string? ProductOf(ClrModule module) => ClrMapping.FileName(module.Name)?.Split('.')[0];

    private static bool IsHandle(ClrType type)
    {
        for (ClrType? each = type; each is not null; each = each.BaseType)
        {
            if (each.Name == "System.Runtime.InteropServices.SafeHandle")
            {
                return true;
            }
        }

        return false;
    }
}
