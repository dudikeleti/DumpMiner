// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>
/// The dominator tree of a heap, aggregated by path: an owner is a root and the chain of types by which it keeps
/// objects alive. An object dominated by a root node starts the owner (root, type); one dominated only by the virtual
/// root starts (several roots, type); any other object belongs to the child of its dominator's owner named by its type.
/// An object of its dominator's owner's own type stays in that owner, so a linked list is one owner at any length, and
/// owners <see cref="MaxDepth"/> steps deep keep everything below them. Owners with the same signature are one owner:
/// a root kind and name, then the same normalized types.
/// </summary>
internal sealed class HeapOwners
{
    /// <summary>Most steps from a root to an owner; a deeper object belongs to its owner at this depth.</summary>
    public const int MaxDepth = 32;

    private const int CancellationInterval = 1 << 16;

    private readonly HeapDominators _dominators;
    private readonly List<OwnerGroup> _groups;
    private readonly List<string> _typeNames;

    private HeapOwners(HeapDominators dominators, List<OwnerGroup> groups, List<string> typeNames, HeapOwner[] owners)
    {
        _dominators = dominators;
        _groups = groups;
        _typeNames = typeNames;
        Owners = owners;
    }

    /// <summary>Every owner, each after its parent.</summary>
    public IReadOnlyList<HeapOwner> Owners { get; }

    /// <summary>
    /// The root an owner's chain starts from: its kind and, except for stacks and several roots, the name of the first
    /// root found with its key.
    /// </summary>
    public (RootKind Kind, string? Name) Root(HeapOwner owner)
    {
        OwnerGroup group = _groups[owner.Group];
        return (group.Kind, group.Kind is RootKind.Stack or RootKind.Multiple ? null : group.Name);
    }

    /// <summary>The owners from the top-level one down to <paramref name="owner"/>.</summary>
    public IEnumerable<HeapOwner> Chain(HeapOwner owner)
    {
        Stack<HeapOwner> chain = [];
        for (HeapOwner? current = owner; current is not null; current = current.Parent is >= 0 and var parent ? Owners[parent] : null)
        {
            chain.Push(current);
        }

        return chain;
    }

    /// <summary>The address-free signature of an owner (<see cref="OwnerSignature"/>).</summary>
    public string Signature(HeapOwner owner)
    {
        OwnerGroup group = _groups[owner.Group];
        return OwnerSignature.ComputeNormalized(group.Kind, group.Name, Chain(owner).Select(o => _typeNames[o.Type]));
    }

    /// <summary>The type of the first object of an owner, as the dump names it.</summary>
    public string TypeName(HeapOwner owner) => _dominators.Graph.Type(owner.FirstObject)?.DisplayName ?? HeapGraph.UnknownType;

    /// <summary>
    /// The field of the object that dominates an owner's first object that references it; null for a top-level owner, an
    /// array element, or when the dominator does not reference it directly.
    /// </summary>
    public string? Field(HeapOwner owner, HeapGraph heap)
    {
        ReferenceGraph graph = _dominators.Graph;
        return owner.Parent >= 0 && heap.FieldTo(graph.Address(owner.Dominator), graph.Address(owner.FirstObject)) is { } field
            ? HeapGraph.FieldName(field.Name)
            : null;
    }

    /// <summary>
    /// Groups the dominator tree into owners. <paramref name="assigned"/>, when given, is called with each live object's
    /// node and the number of the owner it joins.
    /// </summary>
    public static HeapOwners Compute(HeapDominators dominators, CancellationToken cancellationToken, Action<int, int>? assigned = null)
    {
        var builder = new Builder(dominators, assigned);
        builder.Run(cancellationToken);
        HeapOwner[] owners = [.. builder.Owners];

        // Children are created after their parents, so a reverse pass adds each owner's retained size to its parent's.
        foreach (HeapOwner owner in owners)
        {
            owner.RetainedBytes = owner.ShallowBytes;
        }

        for (int i = owners.Length - 1; i >= 0; i--)
        {
            if (owners[i].Parent >= 0)
            {
                owners[owners[i].Parent].RetainedBytes += owners[i].RetainedBytes;
            }
        }

        return new HeapOwners(dominators, builder.Groups, builder.TypeNames, owners);
    }

    // A root kind and the name of the first root of that kind found with the group's key.
    private readonly record struct OwnerGroup(RootKind Kind, string Name);

    private sealed class Builder(HeapDominators dominators, Action<int, int>? assigned)
    {
        private const int None = -1;

        private readonly ReferenceGraph _graph = dominators.Graph;
        private readonly RetainedIndex _index = dominators.Index;
        private readonly Dictionary<(int Parent, int Type), int> _owners = [];
        private readonly Dictionary<(RootKind Kind, string Key), int> _groupNumbers = [];
        private readonly Dictionary<string, int> _typeNumbers = new(StringComparer.Ordinal);
        private int[] _normalizedTypes = [];
        private int _unknownType;
        private int[] _rootGroups = [];
        private int _multipleGroup;

        public List<HeapOwner> Owners { get; } = [];

        public List<OwnerGroup> Groups { get; } = [];

        public List<string> TypeNames { get; } = [];

        public void Run(CancellationToken cancellationToken)
        {
            // An owner is keyed by the normalized name of its type, the name its signature hashes, objects without a type
            // included: so no two owners have one signature.
            _normalizedTypes = [.. _graph.Types.Select(type => TypeNumber(OwnerSignature.NormalizeType(type.DisplayName ?? HeapGraph.UnknownType)))];
            _unknownType = TypeNumber(OwnerSignature.NormalizeType(HeapGraph.UnknownType));
            _rootGroups = [.. _graph.Roots.Select(root => GroupNumber(root.Kind, root.Name))];
            _multipleGroup = GroupNumber(RootKind.Multiple, string.Empty);

            // Kept nodes in search order, which visits every dominator before the nodes it dominates; the dead ends
            // below each one follow.
            DominatorTree tree = _index.Tree;
            using var keptOwnerStorage = LargeArray<int>.Create(_index.KeptCount);
            using var path = new LargeList<DeadFrame>();
            int visited = 0;
            foreach (int number in tree.Preorder)
            {
                if ((++visited & (CancellationInterval - 1)) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                Span<int> keptOwners = keptOwnerStorage.Span;
                int node = _index.KeptNode(number);
                int owner = None;
                if (_graph.IsObject(node))
                {
                    int dominator = _index.KeptNode(tree.Dominator(number));
                    owner = OwnerOf(dominator, _graph.IsObject(dominator) ? keptOwners[_index.KeptNumber(dominator)] : None, node);
                    Add(owner, node);
                }

                keptOwners[number] = owner;
                AddDeadEnds(node, owner, path, cancellationToken);
            }
        }

        // The dead ends below a kept node form trees in which each node is dominated by its only referrer.
        private void AddDeadEnds(int node, int owner, LargeList<DeadFrame> path, CancellationToken cancellationToken)
        {
            ReadOnlySpan<int> offsets = _graph.Graph.Offsets;
            ReadOnlySpan<int> targets = _graph.Graph.Targets;
            path.Clear();
            path.Add(new DeadFrame(node, owner, offsets[node], offsets[node + 1]));
            long steps = 0;
            while (path.Count > 0)
            {
                int top = path.Count - 1;
                DeadFrame frame = path[top];
                if (frame.Next == frame.End)
                {
                    path.RemoveLast();
                    continue;
                }

                int child = targets[frame.Next];
                path[top] = frame with { Next = frame.Next + 1 };
                if (!_index.IsDeadEnd(child))
                {
                    continue;
                }

                if ((++steps & (CancellationInterval - 1)) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                int childOwner = None;
                if (_graph.IsObject(child))
                {
                    childOwner = OwnerOf(frame.Node, frame.Owner, child);
                    Add(childOwner, child);
                }

                if (offsets[child] < offsets[child + 1])
                {
                    path.Add(new DeadFrame(child, childOwner, offsets[child], offsets[child + 1]));
                }
            }
        }

        private int OwnerOf(int dominator, int dominatorOwner, int node)
        {
            int type = _graph.TypeNumber(node) is >= 0 and var number ? _normalizedTypes[number] : _unknownType;
            if (dominatorOwner >= 0)
            {
                HeapOwner parent = Owners[dominatorOwner];
                return parent.Type == type || parent.Depth >= MaxDepth ? dominatorOwner : Owner(dominatorOwner, parent.Group, parent.Depth + 1, type, dominator, node);
            }

            // A top-level owner: its key's parent is the group, encoded below zero.
            int group = dominator == ReferenceGraph.VirtualRoot ? _multipleGroup : _rootGroups[dominator - 1];
            return Owner(-group - 2, group, 1, type, dominator, node);
        }

        private int Owner(int parentKey, int group, int depth, int type, int dominator, int node)
        {
            if (!_owners.TryGetValue((parentKey, type), out int owner))
            {
                owner = Owners.Count;
                _owners.Add((parentKey, type), owner);
                Owners.Add(new HeapOwner(owner, parentKey >= 0 ? parentKey : None, group, depth, type, dominator, node));
            }

            return owner;
        }

        private void Add(int owner, int node)
        {
            HeapOwner target = Owners[owner];
            target.ShallowBytes += _graph.Size(node);
            target.ObjectCount++;
            assigned?.Invoke(node, owner);
        }

        private int TypeNumber(string name)
        {
            if (!_typeNumbers.TryGetValue(name, out int number))
            {
                number = TypeNames.Count;
                _typeNumbers.Add(name, number);
                TypeNames.Add(name);
            }

            return number;
        }

        // Roots whose names have the same key are one group, so that owners and signatures agree.
        private int GroupNumber(RootKind kind, string name)
        {
            (RootKind, string) key = (kind, OwnerSignature.RootKey(kind, name));
            if (!_groupNumbers.TryGetValue(key, out int number))
            {
                number = Groups.Count;
                _groupNumbers.Add(key, number);
                Groups.Add(new OwnerGroup(kind, name));
            }

            return number;
        }
    }

    private readonly record struct DeadFrame(int Node, int Owner, int Next, int End);
}

/// <summary>One owner of <see cref="HeapOwners"/>.</summary>
/// <param name="number">Its index in <see cref="HeapOwners.Owners"/>.</param>
/// <param name="parent">The index of its parent owner; -1 for a top-level owner.</param>
/// <param name="group">The root group it descends from.</param>
/// <param name="depth">Steps from the root: 1 for a top-level owner.</param>
/// <param name="type">The number of its normalized type.</param>
/// <param name="dominator">The node that dominates its first object.</param>
/// <param name="firstObject">The node of the first of its objects found.</param>
internal sealed class HeapOwner(int number, int parent, int group, int depth, int type, int dominator, int firstObject)
{
    public int Number { get; } = number;

    public int Parent { get; } = parent;

    public int Group { get; } = group;

    public int Depth { get; } = depth;

    public int Type { get; } = type;

    public int Dominator { get; } = dominator;

    public int FirstObject { get; } = firstObject;

    /// <summary>Bytes of its own objects.</summary>
    public long ShallowBytes { get; set; }

    public long ObjectCount { get; set; }

    /// <summary>Bytes it keeps alive: its own objects and those of the owners below it.</summary>
    public long RetainedBytes { get; set; }
}
