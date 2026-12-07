// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Diff;

/// <summary>
/// The growing owners of a diff, as chains. An owner keeps alive what the owners below it do, so the growth of an owner
/// also shows in the owners above it: a chain is a growing owner whose parent is not growing, its top, with the growing
/// owners below it.
/// </summary>
public sealed class OwnerChains
{
    private readonly Dictionary<string, OwnerChange> _growing;

    /// <summary>Finds the chains among <paramref name="owners"/>, such as the items of a diff report's owners.</summary>
    /// <param name="owners">Owners with distinct signatures.</param>
    public OwnerChains(IEnumerable<OwnerChange> owners)
    {
        ArgumentNullException.ThrowIfNull(owners);
        List<OwnerChange> growing = [.. owners.Where(o => o.Growing)];
        _growing = growing.ToDictionary(o => o.Signature, StringComparer.Ordinal);
        Tops = [.. growing.Where(o => ReferenceEquals(TopOf(o), o))];
    }

    /// <summary>The top of each chain, in the order the owners were given.</summary>
    public IReadOnlyList<OwnerChange> Tops { get; }

    /// <summary>
    /// The top of the chain of a growing owner: its highest ancestor reached through growing parents, or the owner itself.
    /// </summary>
    public OwnerChange TopOf(OwnerChange owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        OwnerChange top = owner;

        // Bounded, so parents that loop in a report built by hand end the walk.
        for (int steps = 0; steps < _growing.Count && top.Parent is { } parent && _growing.TryGetValue(parent, out OwnerChange? above); steps++)
        {
            top = above;
        }

        return top;
    }

    /// <summary>
    /// An owner in plain text: its root (such as <c>static field Namespace.Type.Field</c>, <c>thread stacks</c> or
    /// <c>several roots</c>), then the types of its steps; a chain of more than three steps shows its first and last.
    /// </summary>
    public static string Describe(OwnerRoot root, IReadOnlyList<OwnerStep> steps)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(steps);
        IEnumerable<string> types = steps.Count <= 3 ? steps.Select(s => s.Type) : [steps[0].Type, "...", steps[^1].Type];
        return string.Join(" > ", types.Prepend(RootNames.Text(root.Kind, root.Name)));
    }
}
