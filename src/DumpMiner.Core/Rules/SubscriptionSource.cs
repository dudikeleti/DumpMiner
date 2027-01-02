// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>What a <see cref="SubscriptionSource"/> is.</summary>
internal enum SubscriptionKind
{
    /// <summary>An event.</summary>
    Event,

    /// <summary>A cancellation token source, with the callbacks registered with its token.</summary>
    Cancellation,

    /// <summary>A subject, with its observers.</summary>
    Observers,

    /// <summary>A messenger, with its recipients.</summary>
    Recipients,

    /// <summary>A collection of handlers.</summary>
    Handlers,

    /// <summary>What the thread pool calls when a wait handle is signaled.</summary>
    Waits,
}

/// <summary>Something with many subscribers.</summary>
/// <param name="Name">The field that has it, as <c>Namespace.Type.Field</c>; what it is and where, when the field is not known.</param>
/// <param name="Kind">What it is.</param>
internal abstract record SubscriptionSource(string Name, SubscriptionKind Kind)
{
    /// <summary>How many handlers it has.</summary>
    public abstract long Count { get; }

    /// <summary>How many objects have it.</summary>
    public abstract int Objects { get; }

    /// <summary>What it calls.</summary>
    public abstract IEnumerable<ListedHandler> Handlers(HeapGraph heap, ReferenceGraph graph);

    /// <summary>
    /// The fields to name with it: its own, or the type of the event's delegate where the dump does not tell the field, and
    /// the static field above it on each object that has it.
    /// </summary>
    public abstract IEnumerable<Subject> Fields(HeapGraph heap);

    /// <summary>The chain of references from a root through it to a subscriber; null when none is found within the search limit.</summary>
    /// <param name="heap">The live heap.</param>
    /// <param name="graph">Its graph.</param>
    /// <param name="example">A subscription.</param>
    /// <param name="typeName">The name of the subscriber's type.</param>
    public abstract ObjectPathEvidence? PathTo(HeapGraph heap, ReferenceGraph graph, Subscription example, string typeName);
}

/// <summary>An item of a list of subscriptions.</summary>
/// <param name="List">The node whose references are the list's items, as in <see cref="Subscription.List"/>.</param>
/// <param name="Item">The node of the item.</param>
/// <param name="Called">The delegate that the item leads to, or the object that it stands for when there is no delegate.</param>
/// <param name="Witness">The node that tells whether <paramref name="Called"/> is in use, as in <see cref="Subscription.Witnesses"/>.</param>
/// <param name="EndedBy">The nodes of objects that code ends the subscription with, such as a timer that it can dispose: while any of them is in use, so is the subscriber.</param>
internal readonly record struct ListedHandler(int List, int Item, ClrObject Called, int Witness, IReadOnlyList<int>? EndedBy = null);

/// <summary>Something other than an event that has many subscribers.</summary>
/// <param name="Name">The field that has it; its type when no field is known.</param>
/// <param name="Kind">What it is.</param>
/// <param name="IsField">Whether <paramref name="Name"/> is a field.</param>
/// <param name="Count">How many of its items call something; for a messenger, how many recipients it has.</param>
/// <param name="Objects">How many objects have it.</param>
/// <param name="Items">What its items call.</param>
/// <param name="IsLoose">Whether its items are objects of libraries that say nothing of a subscription but the delegate in each.</param>
/// <param name="Chains">For the node of each list, a chain of references from a root to it, or to what has the first item of a linked list.</param>
/// <param name="Missing">The file whose names would show whether what stands between the list and its delegates are subscriptions, when neither the dump nor this machine has it.</param>
internal sealed record HandlerList(
    string Name, SubscriptionKind Kind, bool IsField, long Count, int Objects, IReadOnlyList<ListedHandler> Items, bool IsLoose, IReadOnlyDictionary<int, RootChain> Chains, string? Missing) : SubscriptionSource(Name, Kind)
{
    public override long Count { get; } = Count;

    public override int Objects { get; } = Objects;

    /// <summary>
    /// Whether what it has are certainly subscriptions. A collection of delegates that the program made can be something
    /// else, such as a table of commands, so little memory held through one says nothing, unless its name says what it is.
    /// </summary>
    public bool IsCertain => Kind != SubscriptionKind.Handlers || IsMeter || (IsField && !IsLoose && (!ClrTasks.IsProgramMethod(Name) || SubscriptionLists.IsNamedForSubscriptions(Name[(Name.LastIndexOf('.') + 1)..])));

    /// <summary>The file whose names would show whether it has subscriptions, when neither the dump nor this machine has it; null when it is known, or no name would.</summary>
    public string? NamedBy => Missing ?? (Kind == SubscriptionKind.Handlers && IsField && !IsLoose && Name.LastIndexOf('.') is > 0 and var dot && Name.AsSpan(dot + 1).StartsWith("0x04") ? Name[..Name.IndexOf('!')] : null);

    // A meter calls the observable instruments made with it for as long as it lives: only its own Dispose ends that.
    private bool IsMeter => Name.StartsWith("System.Diagnostics.Metrics.", StringComparison.Ordinal);

    public override IEnumerable<ListedHandler> Handlers(HeapGraph heap, ReferenceGraph graph) => Items;

    // The chain to a token of .NET's own often starts at a static field that has nothing to do with it.
    public override IEnumerable<Subject> Fields(HeapGraph heap) =>
    [
        .. (IsField ? [Name] : Enumerable.Empty<string>())
            .Concat(Chains.Values.Distinct().Where(static c => c.Root.IsField && ClrTasks.IsProgramMethod(c.Root.Name)).Select(static c => c.Root.Name))
            .Distinct(StringComparer.Ordinal).Select(Subject.Field),
    ];

    // The items of a linked list between its first and the example say nothing, and can be thousands.
    public override ObjectPathEvidence? PathTo(HeapGraph heap, ReferenceGraph graph, Subscription example, string typeName) =>
        Chains.TryGetValue(example.List, out RootChain? chain) && heap.FindPath(graph.Address(example.Handler), graph.Address(example.Subscriber)) is { } toSubscriber
            ? heap.DescribePath(chain.Root, [.. chain.Path.Append(graph.Address(example.List)).Distinct(), .. toSubscriber], $"How {Name} reaches a {typeName}")
            : null;
}
