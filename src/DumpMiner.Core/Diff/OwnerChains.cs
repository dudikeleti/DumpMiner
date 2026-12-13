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
    private readonly ILookup<string, OwnerChange> _below;

    /// <summary>Finds the chains among <paramref name="owners"/>, such as the items of a diff report's owners.</summary>
    /// <param name="owners">Owners with distinct signatures.</param>
    public OwnerChains(IEnumerable<OwnerChange> owners)
    {
        ArgumentNullException.ThrowIfNull(owners);
        List<OwnerChange> growing = [.. owners.Where(o => o.Growing)];
        _growing = growing.ToDictionary(o => o.Signature, StringComparer.Ordinal);
        _below = growing.Where(o => o.Parent is not null).ToLookup(o => o.Parent!, StringComparer.Ordinal);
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
    /// The end of the chain below a growing owner: the growing owner directly below it that gained the most bytes, then
    /// the one below that, down to an owner with no growing owner below it, where the objects accumulate.
    /// </summary>
    public OwnerChange EndOf(OwnerChange owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        OwnerChange end = owner;

        // Bounded like TopOf. MaxBy keeps the first of equals, and owners come sorted, so ties go to the shorter chain.
        for (int steps = 0; steps < _growing.Count && _below[end.Signature].MaxBy(o => o.BytesDelta) is { } next; steps++)
        {
            end = next;
        }

        return end;
    }

    /// <summary>
    /// An owner in plain text: its root (such as <c>static field Namespace.Type.Field</c>, <c>thread stacks</c> or
    /// <c>several roots</c>), then the types of its steps; a chain of more than <paramref name="shown"/> steps shows its
    /// first and its last <paramref name="shown"/> - 2, since its end names what accumulates and what holds it.
    /// </summary>
    public static string Describe(OwnerRoot root, IReadOnlyList<OwnerStep> steps, int shown = 3)
    {
        ArgumentNullException.ThrowIfNull(root);
        return $"{RootNames.Text(root.Kind, root.Name)} > {Describe(steps, shown)}";
    }

    /// <summary>The types of an owner's steps, without its root, as <see cref="Describe(OwnerRoot, IReadOnlyList{OwnerStep}, int)"/> gives them.</summary>
    public static string Describe(IReadOnlyList<OwnerStep> steps, int shown = 3)
    {
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentOutOfRangeException.ThrowIfLessThan(shown, 3);
        IEnumerable<string> types = steps.Count <= shown
            ? steps.Select(s => s.Type)
            : [steps[0].Type, "...", .. steps.Skip(steps.Count - (shown - 2)).Select(s => s.Type)];
        return string.Join(" > ", types);
    }
}
