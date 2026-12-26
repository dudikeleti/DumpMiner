// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>
/// Something that calls wait for and that only other code can give them, such as room in a full channel or a connection
/// that others use. Whether code that can still run may give it is found from its objects back to what references them: code
/// uses an object that it holds itself, or that is a few objects away.
/// </summary>
internal abstract class BlockedResource
{
    /// <summary>The objects that cannot go on before they get it.</summary>
    public abstract IReadOnlySet<ulong> Waiting { get; }

    /// <summary>Whether something that can still run may give it.</summary>
    public bool IsServed { get; private set; }

    /// <summary>Whether code that does not run now can look it up, in a static field or through a service provider.</summary>
    protected bool IsOpen { get; private set; }

    // What the waiting calls for these wait for leads here: those calls serve this one, if anything serves theirs.
    private HashSet<BlockedResource> ServedBy { get; } = [];

    /// <summary>Called for each object that the search meets on its way.</summary>
    protected virtual void Met(RuleContext context, ClrObject holder)
    {
    }

    /// <summary>Walks from the objects of each resource back to what references them.</summary>
    /// <param name="context">The dump.</param>
    /// <param name="holders">Who references each object of the heap.</param>
    /// <param name="resources">The resources, each with the objects through which code serves it.</param>
    /// <param name="cannotRun">Objects that wait forever for something else.</param>
    /// <param name="quietStacks">The stacks of threads that run no code of the program, or sleep for good.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    public static void Search<T>(
        RuleContext context, HeapHolders holders, IReadOnlyList<(T Resource, IReadOnlyList<ulong> Objects)> resources, IReadOnlySet<ulong> cannotRun, Func<HashSet<string>> quietStacks, CancellationToken cancellationToken)
        where T : BlockedResource
    {
        var walk = new Walk(context, holders, [.. resources.Select(static r => r.Resource)], cannotRun, quietStacks);
        foreach ((T resource, IReadOnlyList<ulong> objects) in resources)
        {
            walk.From(resource, objects, cancellationToken);
        }

        // What waits for a resource that is served goes on, and may serve the one that led to it.
        bool changed;
        do
        {
            changed = false;
            foreach ((T resource, _) in resources.Where(static r => !r.Resource.IsServed && r.Resource.ServedBy.Any(static s => s.IsServed)))
            {
                resource.IsServed = changed = true;
            }
        }
        while (changed);
    }

    private sealed class Walk(RuleContext context, HeapHolders holders, List<BlockedResource> resources, IReadOnlySet<ulong> cannotRun, Func<HashSet<string>> quietStacks)
    {
        // How many objects the walk follows from code that can run to the resource, without those that only hold others: a
        // collection, a delegate, a closure, a state machine.
        private const int MaxSteps = 3;

        // Objects the walk from one resource visits at most: past them, something is taken to serve it.
        private const int MaxVisited = 1_000_000;

        // The state of an iterator method that nothing has asked for an item yet; after an item it is less.
        private const int NotAsked = -3;

        // Objects that hold much of a program for others to look up, not because their code works on it: the host, the
        // services of a provider, the endpoints of a web app, what flows with a call. A token leads to every call that
        // registered with it, whatever else the calls have in common.
        private static readonly string[] Registries =
        [
            "Microsoft.Extensions.DependencyInjection.", "Microsoft.Extensions.Hosting.", "Microsoft.AspNetCore.Builder.", "Microsoft.AspNetCore.Routing.",
            "System.Threading.CancellationToken", "System.Threading.ExecutionContext", "System.Threading.AsyncLocal",
        ];

        // Objects that only hold others: a response, its content and the stream that reads it hold each other.
        private static readonly string[] Holders =
        [
            "System.Collections.", "System.Lazy<", "System.Linq.", "System.Threading.Tasks.Parallel", "System.Tuple<", "System.ValueTuple<", ClrChannels.Namespace, ClrHttp.Namespace,
        ];

        // What the runtime runs when a thread starts, a thread-pool thread is free or a timer is due.
        private static readonly string[] Runs =
            ["System.Threading.Thread+", "System.Threading.ThreadPool", "System.Threading.QueueUserWorkItemCallback", "System.Threading.TimerQueueTimer"];

        private readonly ClrHeap _heap = context.Runtime.Heap;
        private readonly Dictionary<string, HashSet<ulong>> _waitedBy = [];

        private enum Kind
        {
            /// <summary>Nothing beyond it serves the resource.</summary>
            End,

            /// <summary>Code that can still run, which may serve the resource.</summary>
            Runs,

            /// <summary>It only holds others.</summary>
            Holds,

            /// <summary>An object that code works on.</summary>
            Data,
        }

        /// <summary>Whether an object of this type only holds others.</summary>
        public static bool IsHolder(string type) => Starts(type, Holders);

        public void From(BlockedResource resource, IReadOnlyList<ulong> objects, CancellationToken cancellationToken)
        {
            HashSet<ulong> seen = [.. objects];
            Queue<ulong> near = new(objects);
            for (int step = 0; near.Count > 0; step++)
            {
                Queue<ulong> further = [];
                while (near.TryDequeue(out ulong address))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    foreach ((GraphRoot? root, ulong referrer) in holders.ReferrersOf(address))
                    {
                        if (root is not null)
                        {
                            FromRoot(resource, root);
                        }
                        else if (seen.Add(referrer))
                        {
                            ClrObject obj = _heap.GetObject(referrer);
                            switch (KindOf(resource, obj))
                            {
                                case Kind.Runs:
                                    resource.IsServed = true;
                                    break;
                                case Kind.Holds:
                                    near.Enqueue(referrer);
                                    break;
                                case Kind.Data when step < MaxSteps:
                                    further.Enqueue(referrer);
                                    resource.Met(context, obj);
                                    break;
                            }
                        }

                        if (resource.IsServed || seen.Count > MaxVisited)
                        {
                            resource.IsServed = true;
                            return;
                        }
                    }
                }

                near = further;
            }
        }

        private void FromRoot(BlockedResource resource, GraphRoot root)
        {
            switch (root.Kind)
            {
                case RootKind.Stack when !quietStacks().Contains(root.Name):
                    // A thread that waits for the waiting calls goes on only when they do.
                    HashSet<ulong> waited = WaitedBy(root.Name);
                    if (waited.Overlaps(resource.Waiting) || waited.Overlaps(cannotRun))
                    {
                        break;
                    }

                    if (resources.Find(r => waited.Overlaps(r.Waiting)) is { } other)
                    {
                        resource.ServedBy.Add(other);
                        break;
                    }

                    resource.IsServed = true;
                    break;
                case RootKind.StaticField or RootKind.ThreadStatic when ClrTasks.IsProgramMethod(root.Name):
                case RootKind.Handle:
                    resource.IsOpen = true;
                    break;
            }
        }

        private Kind KindOf(BlockedResource resource, ClrObject obj)
        {
            if (resource.Waiting.Contains(obj.Address))
            {
                resource.Met(context, obj);
                return Kind.End;
            }

            if (cannotRun.Contains(obj.Address))
            {
                return Kind.End;
            }

            if (resources.Find(r => r.Waiting.Contains(obj.Address)) is { } other)
            {
                resource.ServedBy.Add(other);
                return Kind.End;
            }

            if (obj.Type is not { DisplayName: { } name } type)
            {
                return Kind.Runs;
            }

            if (ClrTasks.IsTask(type))
            {
                // A completed task holds its result. An async iterator between two items runs when its reader asks for the
                // next. A promise, such as that of a TaskCompletionSource, runs no code.
                return ClrTasks.State(obj) is not { } state ? Kind.Runs
                    : (state & ClrTasks.Completed) != 0 || ClrTasks.StateMachineState(obj) <= NotAsked ? Kind.Holds
                    : ClrTasks.StateMachineType(name) is not null || ClrTasks.IsRuntimeAsyncTask(type) || (obj.TryReadObjectField("m_action", out ClrObject action) && action.IsValid) ? Kind.Runs
                    : Kind.End;
            }

            if (ClrTasks.IsRuntimeAsyncContinuation(type) || name.Contains("+StateMachineBox<", StringComparison.Ordinal) || Starts(name, Runs))
            {
                return Kind.Runs;
            }

            if (ClrChannels.IsWriter(name) || ClrChannels.IsOperation(name) || Starts(name, Registries))
            {
                return Kind.End;
            }

            if (obj.IsArray || AsyncHangRule.IsCode(obj, type) || IsHolder(name))
            {
                resource.Met(context, obj);
                return Kind.Holds;
            }

            return Kind.Data;
        }

        private static bool Starts(string name, string[] starts) => Array.Exists(starts, start => name.StartsWith(start, StringComparison.Ordinal));

        // The tasks that the thread with a stack of this name waits for.
        private HashSet<ulong> WaitedBy(string stack)
        {
            if (!_waitedBy.TryGetValue(stack, out HashSet<ulong>? waited))
            {
                ThreadActivity? activity = context.Stacks.Activities.FirstOrDefault(a => HeapGraph.StackRootName(a.Thread.ManagedThreadId) == stack);
                _waitedBy[stack] = waited = (activity is null ? null : context.SynchronizationContexts.WaitedTasks(activity)) ?? [];
            }

            return waited;
        }
    }

    /// <summary>Whether an object of this type only holds others, such as a collection.</summary>
    protected static bool OnlyHolds(string type) => Walk.IsHolder(type);
}
