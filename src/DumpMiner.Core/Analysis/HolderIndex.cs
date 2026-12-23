// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Names what holds objects: the fields and roots that reference them, directly or through what only passes references
/// on. An array, a collection of .NET's libraries and a delegate say nothing of why an object is alive, so a search goes
/// on from them to the field that holds them. What holds each of these is worked out once, however many objects are in it.
/// </summary>
/// <param name="clrHeap">The heap.</param>
/// <param name="heap">The marked heap.</param>
/// <param name="referrers">Who references each node.</param>
/// <param name="roots">The root nodes, from node 1.</param>
/// <param name="firstObject">The node of the first object.</param>
/// <param name="signatures">The types of struct fields.</param>
internal sealed class HolderIndex(ClrHeap clrHeap, HeapGraph heap, CompressedGraph referrers, IReadOnlyList<GraphRoot> roots, int firstObject, FieldSignatures signatures)
{
    private const string LinkedListNode = "System.Collections.Generic.LinkedListNode<";

    private static readonly int[] s_none = [];

    private readonly IDataReader _memory = clrHeap.Runtime.DataTarget.DataReader;
    private readonly Dictionary<(RootKind? Root, string Name), int> _numbers = [];
    private readonly List<(RootKind? Root, string Name)> _names = [];
    private readonly Dictionary<ulong, TypeInfo> _types = [];
    private readonly Dictionary<int, int[]> _passed = [];
    private readonly Dictionary<int, int[]?> _single = [];
    private readonly HashSet<int> _found = [];

    /// <summary>The name of holder <paramref name="number"/>.</summary>
    public (RootKind? Root, string Name) this[int number] => _names[number];

    public int Count => _names.Count;

    /// <summary>The numbers of the fields and roots that hold the live object at <paramref name="address"/>, each once.</summary>
    public int[] HoldersOf(ulong address, CancellationToken cancellationToken)
    {
        int node = ReferenceGraph.NodeOf(heap.Marks, firstObject, address);
        if (node < 0)
        {
            return s_none;
        }

        return _passed.TryGetValue(node, out int[]? known) ? known : Search(node, cancellationToken);
    }

    // A depth-first search back over the references that stops at holders. Objects that pass references on can hold each
    // other in a circle, as a list that is in itself; all of one circle have the same holders, those of any of them
    // (Tarjan's strongly connected components, without recursion: a chain can be millions of nodes long).
    private int[] Search(int start, CancellationToken cancellationToken)
    {
        Dictionary<int, int> order = [];
        Stack<Frame> frames = new();
        Stack<int> open = new();
        Enter(start);
        int visited = 0;
        while (true)
        {
            Frame frame = frames.Peek();
            ReadOnlySpan<int> from = referrers.Successors(frame.Node);
            bool entered = false;
            while (frame.Next < from.Length + (frame.List < 0 ? 0 : 1))
            {
                if ((++visited & 0xFFFF) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                int referrer = frame.Next < from.Length ? from[frame.Next] : frame.List;
                frame.Next++;
                if (!PassesOn(referrer, frame))
                {
                    continue;
                }

                if (_passed.TryGetValue(referrer, out int[]? known))
                {
                    frame.Holders.UnionWith(known);
                }
                else if (order.TryGetValue(referrer, out int seen))
                {
                    frame.Low = Math.Min(frame.Low, seen);
                }
                else
                {
                    Enter(referrer);
                    entered = true;
                    break;
                }
            }

            if (entered)
            {
                continue;
            }

            frames.Pop();
            Frame? parent = frames.Count > 0 ? frames.Peek() : null;
            if (frame.Low == order[frame.Node])
            {
                int[] holders = Shared(frame.Holders);
                int member;
                do
                {
                    member = open.Pop();
                    _passed[member] = holders;
                }
                while (member != frame.Node);
            }

            if (parent is null)
            {
                // The object asked about is kept only when it passes references on: it may be one of many millions.
                int[] result = _passed[start];
                if (!Passes(start))
                {
                    _passed.Remove(start);
                }

                return result;
            }

            parent.Low = Math.Min(parent.Low, frame.Low);
            parent.Holders.UnionWith(frame.Holders);
        }

        void Enter(int node)
        {
            order.Add(node, order.Count);
            open.Push(node);
            ulong at = AddressOf(node);
            frames.Push(new Frame(node, order.Count - 1, at, TypeOf(at) is { ListField: { } list } ? ListOf(at, list) : -1));
        }
    }

    // Whether the search goes on from the referrer; when it is a holder, it is added to those of the object.
    private bool PassesOn(int referrer, Frame frame)
    {
        if (referrer < firstObject)
        {
            if (referrer != ReferenceGraph.VirtualRoot)
            {
                GraphRoot root = roots[referrer - 1];
                frame.Holders.Add(Number(root.Kind, root.Name));
            }

            return false;
        }

        ulong address = AddressOf(referrer);
        TypeInfo type = TypeOf(address);
        if (type.Passes)
        {
            // The nodes of a linked list reference each other, and each its list: going on from node to node would read
            // the whole list for every one of them.
            return type.ListField is null || frame.List < 0;
        }

        AddFields(address, type, frame);
        return false;
    }

    // The list a node of a linked list is in; -1 for one that was removed.
    private int ListOf(ulong node, int field) =>
        _memory.ReadPointer(node + (ulong)field, out ulong list) && list != 0 ? ReferenceGraph.NodeOf(heap.Marks, firstObject, list) : -1;

    private int[] Shared(HashSet<int> holders)
    {
        switch (holders.Count)
        {
            case 0:
                return s_none;
            case 1:
                int only = holders.First();
                return CollectionsMarshal.GetValueRefOrAddDefault(_single, only, out _) ??= [only];
            default:
                return [.. holders.Order()];
        }
    }

    private void AddFields(ulong referrer, TypeInfo type, Frame frame)
    {
        _found.Clear();
        foreach ((int offset, int holder) in type.Fields)
        {
            if (_memory.ReadPointer(referrer + (ulong)offset, out ulong target) && target == frame.Address)
            {
                _found.Add(holder);
            }
        }

        // A reference that no field shows: the runtime ties an object to another by a handle, or the dump describes the
        // type of a struct otherwise than it is.
        if (_found.Count == 0)
        {
            _found.Add(Number(null, heap.FieldId(referrer, frame.Address) ?? type.Name));
        }

        frame.Holders.UnionWith(_found);
    }

    private bool Passes(int node) => node >= firstObject && TypeOf(AddressOf(node)).Passes;

    private ulong AddressOf(int node) => ReferenceGraph.AddressOf(heap.Marks, firstObject, node);

    private TypeInfo TypeOf(ulong address)
    {
        ulong methodTable = _memory.ReadPointer(address, out ulong pointer) ? pointer : 0;
        if (_types.TryGetValue(methodTable, out TypeInfo? known))
        {
            return known;
        }

        ClrType? type = clrHeap.GetObjectType(address);
        string name = type?.DisplayName ?? HeapGraph.UnknownType;
        bool passes = type is not null && (type.IsArray || name.StartsWith("System.Collections.", StringComparison.Ordinal) || ClrDelegates.IsDelegate(type));
        List<(int, int)> fields = [];
        if (type is not null && !passes)
        {
            AddFields(type, _memory.PointerSize, declared: null, fields, depth: 0);
        }

        int? list = name.StartsWith(LinkedListNode, StringComparison.Ordinal) && type!.GetFieldByName("list") is { } field ? _memory.PointerSize + field.Offset : null;
        var info = new TypeInfo(name, passes, list, [.. fields]);
        _types.Add(methodTable, info);
        return info;
    }

    // Every place in an object that can reference another, with the field of the object it is in.
    private void AddFields(ClrType type, int start, string? declared, List<(int Offset, int Holder)> fields, int depth)
    {
        foreach (ClrInstanceField field in type.Fields)
        {
            string name = declared ?? $"{field.ContainingType?.DisplayName ?? type.DisplayName}.{HeapGraph.FieldName(field.Name)}";
            if (ObjectReader.IsReference(field.ElementType) || field.Type is { DisplayName: "System.Void" })
            {
                fields.Add((start + field.Offset, Number(null, name)));
            }
            else if (field.ElementType == ClrElementType.Struct && depth <= ObjectReader.MaxStructDepth && signatures.TypeOf(field) is { IsEnum: false } inner)
            {
                AddFields(inner, start + field.Offset, name, fields, depth + 1);
            }
        }
    }

    private int Number(RootKind? root, string name)
    {
        ref int number = ref CollectionsMarshal.GetValueRefOrAddDefault(_numbers, (root, name), out bool exists);
        if (!exists)
        {
            number = _names.Count;
            _names.Add((root, name));
        }

        return number;
    }

    private sealed class Frame(int node, int low, ulong address, int list)
    {
        public int Node { get; } = node;

        public ulong Address { get; } = address;

        /// <summary>The list a node of a linked list is in, which holds it like a referrer; -1 for any other object.</summary>
        public int List { get; } = list;

        public int Low { get; set; } = low;

        public int Next { get; set; }

        public HashSet<int> Holders { get; } = [];
    }

    /// <param name="Name">The type's name.</param>
    /// <param name="Passes">Whether the search goes on from an object of the type to what holds it.</param>
    /// <param name="ListField">Where a node of a linked list references its list; null for any other type.</param>
    /// <param name="Fields">Where an object that holds others references them, and the number of the field that does.</param>
    private sealed record TypeInfo(string Name, bool Passes, int? ListField, (int Offset, int Holder)[] Fields);
}
