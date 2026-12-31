// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Shapes;

/// <summary>
/// Methods with a loop so long that the runtime gives them better code in the middle of it. The new code finds the variables
/// where the old one kept them on the stack, and its registers hold nothing of what the method was called with.
/// </summary>
public sealed class LongLoopShapes : ShapeSet
{
    private const int Turns = 120_000;

    private static int s_total;

    public override IReadOnlyList<CrashShape> All { get; }

    public LongLoopShapes() => All =
    [
        Null(nameof(SecondAfterLoop), () => SecondAfterLoop(new Node(), null), Argument("second").AsKey()),
        Null(nameof(LastOfManyAfterLoop), () => LastOfManyAfterLoop(new(), new(), new(), new(), new(), new(), new(), null), Argument("h").AsKey()),
        Null(nameof(FieldAfterLoop), () => FieldAfterLoop(new Node { Next = new() }, new Node()), Field("Node.Next").AsKey()),
        Null(nameof(ReadBeforeLoop), () => ReadBeforeLoop(new Node { Next = new() }, new Node()), Local("theirs"), Field("Node.Next").AsKey()),
        Null(nameof(FoundBeforeLoop), () => FoundBeforeLoop(new() { ["a"] = new() }), Local("missing"), Return("System.Collections.Generic.Dictionary<TKey, TValue>.TryGetValue").AsKey()),
        Null(nameof(OfStructAfterLoop), () => OfStructAfterLoop(new Big { Ref = new() }, new Big()), Field("Big.Ref").AsKey()),
        Null(nameof(OfNewAfterLoop), () => OfNewAfterLoop(new Node(), new Node(), new(), new(), new(), new()), Field("Box<T>.Value").AsKey()),
        Null(nameof(PassedOnAfterLoop), () => PassedOnAfterLoop(new Node { Next = new() }, new Node()), Argument("node", nameof(CountOf)), Field("Node.Next").AsKey()),
        Null(nameof(WithinLoop), () => WithinLoop(new Node { Nodes = [new(), null] }), Element("Node.Nodes[1]").AsKey()),
        Null(nameof(WalkedInLoop), () => WalkedInLoop(new Node { Next = new() }), Local("at"), Field("Node.Next").AsKey()),
        Null(nameof(WithinInnerLoop), () => WithinInnerLoop(new Node { Next = new() }, new Node()), Field("Node.Next").AsKey()),
        Null(nameof(AwaitedBeforeLoop), () => AwaitedBeforeLoop(new Node { Next = new() }, new Node()).GetAwaiter().GetResult(), Field("Node.Next").AsKey()) with { HeldAtThrow = true },
        NullArgument(nameof(RefusedAfterLoop), () => RefusedAfterLoop(new Node { Name = "a" }, new Node()), Argument("value", "System.String.Contains"), Field("Node.Name").AsKey()),
        NoValue(nameof(ValueAfterLoop), () => ValueAfterLoop(new Node { Maybe = 1 }, new Node()), Field("Node.Maybe").AsKey()),
        Null(nameof(OfUnseenAfterLoop), () => OfUnseenAfterLoop(new Freight { Pallets = [new(), new()] }), Field("Pallet.Seal").AsKey()),
        Zero(nameof(DividedAfterLoop), () => DividedAfterLoop(new Node { Count = 1 }, new Node()), Field("Node.Count").AsKey()),
    ];

    [MethodImpl(OnTheStack)]
    private static string SecondAfterLoop(Node first, Node second)
    {
        for (int turn = 0; turn < Turns; turn++)
        {
            s_total ^= turn;
        }

        return "" + first.Count + second.Count;
    }

    // The last ones come on the stack.
    [MethodImpl(OnTheStack)]
    private static string LastOfManyAfterLoop(Node a, Node b, Node c, Node d, Node e, Node f, Node g, Node h)
    {
        for (int turn = 0; turn < Turns; turn++)
        {
            s_total ^= turn;
        }

        return "" + a.Count + b.Count + c.Count + d.Count + e.Count + f.Count + g.Count + h.Count;
    }

    [MethodImpl(OnTheStack)]
    private static string FieldAfterLoop(Node mine, Node other)
    {
        for (int turn = 0; turn < Turns; turn++)
        {
            s_total ^= turn;
        }

        return "" + mine.Next.Count + other.Next.Count;
    }

    [MethodImpl(OnTheStack)]
    private static string ReadBeforeLoop(Node mine, Node other)
    {
        Node ours = mine.Next;
        Node theirs = other.Next;
        for (int turn = 0; turn < Turns; turn++)
        {
            s_total ^= turn;
        }

        return "" + ours.Count + theirs.Count;
    }

    // The variables stay where the old code had them, since their addresses were passed on.
    [MethodImpl(OnTheStack)]
    private static string FoundBeforeLoop(Dictionary<string, Node> known)
    {
        known.TryGetValue("a", out Node found);
        known.TryGetValue("b", out Node missing);
        for (int turn = 0; turn < Turns; turn++)
        {
            s_total ^= turn;
        }

        return "" + found.Count + missing.Count;
    }

    [MethodImpl(OnTheStack)]
    private static string OfStructAfterLoop(Big mine, Big other)
    {
        for (int turn = 0; turn < Turns; turn++)
        {
            s_total ^= turn;
        }

        return "" + mine.Ref.Count + other.Ref.Count;
    }

    // Nothing but the constructor gives the variable a value, and the old code has kept it. The element's name is as far from its
    // start as the variable's field.
    [MethodImpl(OnTheStack)]
    private static string OfNewAfterLoop(Node mine, Node other, Node a, Node b, Node c, Node d)
    {
        var made = new Box<Node> { Value = mine.Next };
        for (int turn = 0; turn < Turns; turn++)
        {
            s_total ^= turn;
        }

        return NameOf(a.Name) + NameOf(b.Name) + NameOf(c.Name) + NameOf(d.Name) + NameOf(other.Row()[1].Name) + NameOf(made.Value.Name) + a.Count + b.Count + c.Count + d.Count + mine.Count + other.Count;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string NameOf(string name) => name;

    [MethodImpl(OnTheStack)]
    private static string PassedOnAfterLoop(Node mine, Node other)
    {
        for (int turn = 0; turn < Turns; turn++)
        {
            s_total ^= turn;
        }

        return "" + CountOf(mine.Next) + CountOf(other.Next);
    }

    private static int CountOf(Node node) => node.Count;

    [MethodImpl(OnTheStack)]
    private static string WithinLoop(Node node)
    {
        for (int turn = 0; turn < Turns; turn++)
        {
            s_total ^= node.Nodes[turn / (Turns - 1)].Count;
        }

        return "" + s_total;
    }

    [MethodImpl(OnTheStack)]
    private static string WalkedInLoop(Node first)
    {
        Node at = first;
        for (int turn = 0; turn < Turns; turn++)
        {
            s_total ^= at.Count;
            if (turn > Turns - 4)
            {
                at = at.Next;
            }
        }

        return "" + s_total;
    }

    [MethodImpl(OnTheStack)]
    private static string WithinInnerLoop(Node mine, Node other)
    {
        for (int round = 0; round < 3; round++)
        {
            for (int turn = 0; turn < Turns; turn++)
            {
                s_total ^= mine.Next.Count + turn;
            }

            if (round == 1)
            {
                return "" + mine.Next.Count + other.Next.Count;
            }
        }

        return "" + s_total;
    }

    private static async Task<string> AwaitedBeforeLoop(Node mine, Node other)
    {
        await Task.Yield();
        for (int turn = 0; turn < Turns; turn++)
        {
            s_total ^= turn;
        }

        return "" + mine.Next.Count + other.Next.Count;
    }

    [MethodImpl(OnTheStack)]
    private static string RefusedAfterLoop(Node mine, Node other)
    {
        for (int turn = 0; turn < Turns; turn++)
        {
            s_total ^= turn;
        }

        return "" + "abc".Contains(mine.Name) + "abc".Contains(other.Name);
    }

    [MethodImpl(OnTheStack)]
    private static string ValueAfterLoop(Node mine, Node other)
    {
        for (int turn = 0; turn < Turns; turn++)
        {
            s_total ^= turn;
        }

        return "" + mine.Maybe.Value + other.Maybe.Value;
    }

    [MethodImpl(OnTheStack)]
    private static string DividedAfterLoop(Node mine, Node other)
    {
        for (int turn = 0; turn < Turns; turn++)
        {
            s_total ^= turn;
        }

        return "" + (s_total / mine.Count) + (s_total / other.Count);
    }

    // A minidump lacks the types, so it does not tell where in an object their fields are.
    [MethodImpl(OnTheStack)]
    private static string OfUnseenAfterLoop(Freight freight)
    {
        for (int turn = 0; turn < Turns; turn++)
        {
            s_total ^= turn;
        }

        return string.Concat(freight.Name + "", freight.Pallets[1].Seal.Price + "", First(new[] { freight }).Weight + "");
    }

    private static ref T First<T>(T[] row) => ref row[0];
}

public sealed class Freight
{
    public string Name { get; set; }

    public Pallet[] Pallets { get; set; }

    public int Weight { get; set; }
}

public sealed class Pallet
{
    public string Name { get; set; }

    public Seal Seal { get; set; }
}

public sealed class Seal
{
    public string Name { get; set; }

    public string Country { get; set; }

    public int Price { get; set; }
}
