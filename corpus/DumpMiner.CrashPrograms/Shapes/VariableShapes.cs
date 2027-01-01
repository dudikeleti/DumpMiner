// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Shapes;

/// <summary>Local variables that are null, by how they got their value.</summary>
public sealed class VariableShapes : ShapeSet
{
    public override IReadOnlyList<CrashShape> All { get; }

    public VariableShapes() => All =
    [
        Null(nameof(Plain), Plain, Local("next").AsKey(), Field("Node.Next")),
        Null(nameof(NeverAssigned), () => NeverAssigned(new Order(), 3), Local("address").AsKey()),
        Null(nameof(FirstOfTwo), () => FirstOfTwo(Node.Full(), true), Local("chosen"), Field("Node.Prop").AsKey()),
        Null(nameof(SecondOfTwo), () => SecondOfTwo(new Node { Prop = new Node() }, false), Local("chosen"), Field("Node.Next").AsKey()),
        Null(nameof(Coalesced), () => Coalesced(new Node()), Local("chosen"), Field("Node.Next").AsKey()),
        Null(nameof(CoalesceAssigned), () => CoalesceAssigned(new Order()), Local("customer"), Return("VariableShapes.LoadNothing").AsKey()),
        Null(nameof(AssignedInIf), () => AssignedInIf(new Order { Customer = new Customer() }, 1), Local("address"), Field("Customer.Address").AsKey()),
        Null(nameof(AssignedInElse), () => AssignedInElse(new Order { Customer = new Customer() }, 2), Local("address"), Return("VariableShapes.Pick").AsKey(), Field("Customer.Address")),
        Null(nameof(InPattern), () => InPattern(new Order()), Local("customer"), Field("Order.Customer").AsKey()),
        Null(nameof(OutArgument), () => OutArgument(new Node()), Local("next").AsKey(), Return("VariableShapes.TryNext")),
        Null(nameof(OutArgumentInlined), () => OutArgumentInlined(new Node()), Local("next").AsKey(), Return("VariableShapes.TryNextInlined").Or(Field("Node.Next"))),
        Null(nameof(ReferenceLocal), () => ReferenceLocal(new Node()), Local("next"), Field("Node.Next").AsKey()),
        Null(nameof(TupleItem), () => TupleItem(new Node()), Field("System.ValueTuple<T1, T2>.Item2").Or(Local("two"), Local("b")).AsKey()),
        Null(nameof(Deconstructed), () => Deconstructed(new Node()), Local("b"), Field("System.ValueTuple<T1, T2>.Item2").AsKey(), Return("VariableShapes.TwoOf")),
        Null(nameof(EachOfNullArray), () => EachOfNullArray(new Node()), Field("Node.Nodes").AsKey()),
        Null(nameof(EachOfNullList), () => EachOfNullList(new Node()), Field("Node.List").AsKey()),
        Null(nameof(EachOfArray), () => EachOfArray(Node.Full()), Local("item"), Element("Node.Nodes[0]").AsKey()),
        Null(nameof(EachOfList), () => EachOfList(Node.Full()), Local("item"), Element("Node.List[1]").AsKey()),
        Null(nameof(EachOfInterface), () => EachOfInterface(Node.Full().List), Local("item"), Element("Node.List[1]").Or(ValueSource.Element("nodes[1]"), Return("System.Collections.Generic.IEnumerator<T>.get_Current")).AsKey()),
        Null(nameof(EachOfDictionary), () => EachOfDictionary(new() { ["a"] = "x", ["b"] = null }), Local("pair"), Field("System.Collections.Generic.KeyValuePair<TKey, TValue>.Value").Or(Return("System.Collections.Generic.KeyValuePair<TKey, TValue>.get_Value")).AsKey()),
        Null(nameof(EachOfNullString), () => EachOfNullString(new Line()), Local("text"), Field("Line.Note").AsKey()),
        Null(nameof(SecondRound), () => SecondRound(new Node { Nodes = [new Node { Name = "a" }, null, new Node()] }), Local("item"), Element("Node.Nodes[1]").AsKey()),
        Null(nameof(ElementInFor), () => ElementInFor(Order.Sample()), Field("Line.Product").AsKey()),
        Null(nameof(WalkedToTheEnd), () => WalkedToTheEnd(new Node { Next = new Node { Next = new Node() } }), Local("current"), Field("Node.Next").AsKey()),
        Null(nameof(WalkedArgument), () => WalkedArgument(new Customer { Parent = new Customer { Name = "p" } }), Argument("customer"), Field("Customer.Parent").AsKey()),
        Null(nameof(WalkedArgumentFurther), () => WalkedArgumentFurther(new Customer { Parent = new Customer { Name = "p", Parent = new Customer() } }), Argument("customer"), Field("Customer.Parent").AsKey()),
        Null(nameof(OutOfNewObject), () => OutOfNewObject(new Node(), new Node(), 1), Field("Node.Next").AsKey()),
        Null(nameof(OutOfNewObjectOnceMore), () => OutOfNewObjectOnceMore(new Node(), new Node(), 1), Field("Node.Next").AsKey()),
    ];

    // Its variable gets its value here, so that nothing about it is an argument.
    [MethodImpl(OnTheStack)]
    private static void Plain()
    {
        var node = new Node();
        Node next = node.Next;
        Use(node);
        Use(next.Name);
    }

    [MethodImpl(OnTheStack)]
    private static string NeverAssigned(Order order, int kind)
    {
        Address address = null;
        if (kind == 1)
        {
            address = new Address();
        }

        return address.Street + order.Quantity;
    }

    [MethodImpl(OnTheStack)]
    private static string FirstOfTwo(Node node, bool first)
    {
        Node chosen = first ? node.Prop : node.Next;
        return chosen.Name;
    }

    [MethodImpl(OnTheStack)]
    private static string SecondOfTwo(Node node, bool first)
    {
        Node chosen = first ? node.Prop : node.Next;
        return chosen.Name;
    }

    [MethodImpl(OnTheStack)]
    private static string Coalesced(Node node)
    {
        Node chosen = node.Prop ?? node.Next;
        return chosen.Name;
    }

    [MethodImpl(OnTheStack)]
    private static string CoalesceAssigned(Order order)
    {
        Customer customer = order.Customer;
        customer ??= LoadNothing(order);
        return customer.Name;
    }

    [MethodImpl(OnTheStack)]
    private static Customer LoadNothing(Order order) => null;

    [MethodImpl(OnTheStack)]
    private static string AssignedInIf(Order order, int kind)
    {
        Address address;
        if (kind == 1)
        {
            address = order.Customer.Address;
        }
        else
        {
            address = new Address();
        }

        return address.Street;
    }

    [MethodImpl(OnTheStack)]
    private static string AssignedInElse(Order order, int kind)
    {
        Address address = null;
        if (kind == 1)
        {
            address = order.Customer.Address;
        }
        else if (kind == 2)
        {
            address = Pick(order);
        }

        return address.Street;
    }

    [MethodImpl(OnTheStack)]
    private static Address Pick(Order order) => order.Customer.Address;

    [MethodImpl(OnTheStack)]
    private static string InPattern(Order order)
    {
        if (order is { Quantity: 0 })
        {
            Customer customer = order.Customer;
            if (order.Lines is null)
            {
                return customer.Name;
            }
        }

        return "";
    }

    [MethodImpl(OnTheStack)]
    private static string OutArgument(Node node)
    {
        TryNext(node, out Node next);
        return next.Name;
    }

    [MethodImpl(OnTheStack)]
    private static bool TryNext(Node node, out Node next)
    {
        next = node.Next;
        return next != null;
    }

    [MethodImpl(OnTheStack)]
    private static string OutArgumentInlined(Node node)
    {
        TryNextInlined(node, out Node next);
        return next.Name;
    }

    private static bool TryNextInlined(Node node, out Node next)
    {
        next = node.Next;
        return next != null;
    }

    [MethodImpl(OnTheStack)]
    private static string ReferenceLocal(Node node)
    {
        ref Node next = ref node.Next;
        return next.Name;
    }

    [MethodImpl(OnTheStack)]
    private static string TupleItem(Node node)
    {
        (Node A, Node B) two = TwoOf(node);
        return two.B.Name;
    }

    [MethodImpl(OnTheStack)]
    private static string Deconstructed(Node node)
    {
        (Node a, Node b) = TwoOf(node);
        return a.Name + b.Name;
    }

    [MethodImpl(OnTheStack)]
    private static (Node A, Node B) TwoOf(Node node) => (node, node.Next);

    [MethodImpl(OnTheStack)]
    private static int EachOfNullArray(Node node)
    {
        int count = 0;
        foreach (Node item in node.Nodes)
        {
            count += item.Count;
        }

        return count;
    }

    [MethodImpl(OnTheStack)]
    private static int EachOfNullList(Node node)
    {
        int count = 0;
        foreach (Node item in node.List)
        {
            count += item.Count;
        }

        return count;
    }

    [MethodImpl(OnTheStack)]
    private static int EachOfArray(Node node)
    {
        int count = 0;
        foreach (Node item in node.Nodes)
        {
            count += item.Count;
        }

        return count;
    }

    [MethodImpl(OnTheStack)]
    private static int EachOfList(Node node)
    {
        int count = 0;
        foreach (Node item in node.List)
        {
            count += item.Name?.Length ?? item.Count;
        }

        return count;
    }

    [MethodImpl(OnTheStack)]
    private static int EachOfInterface(IEnumerable<Node> nodes)
    {
        int count = 0;
        foreach (Node item in nodes)
        {
            count += item.Count;
        }

        return count;
    }

    [MethodImpl(OnTheStack)]
    private static int EachOfDictionary(Dictionary<string, string> texts)
    {
        int length = 0;
        foreach (KeyValuePair<string, string> pair in texts)
        {
            length += pair.Value.Length;
        }

        return length;
    }

    [MethodImpl(OnTheStack)]
    private static int EachOfNullString(Line line)
    {
        string text = line.Note;
        int sum = 0;
        foreach (char c in text)
        {
            sum += c;
        }

        return sum;
    }

    [MethodImpl(OnTheStack)]
    private static int SecondRound(Node node)
    {
        int length = 0;
        for (int i = 0; i < node.Nodes.Length; i++)
        {
            Node item = node.Nodes[i];
            length += item.Name?.Length ?? 1;
        }

        return length;
    }

    [MethodImpl(OnTheStack)]
    private static int ElementInFor(Order order)
    {
        int stock = 0;
        for (int i = 0; i < order.Lines.Length; i++)
        {
            stock += order.Lines[i].Product.Stock * order.Lines[i].Count;
        }

        return stock;
    }

    [MethodImpl(OnTheStack)]
    private static int WalkedToTheEnd(Node node)
    {
        Node current = node;
        while (current.Count == 0)
        {
            current = current.Next;
        }

        return current.Count;
    }

    [MethodImpl(OnTheStack)]
    private static string WalkedArgument(Customer customer)
    {
        while (customer.Name != "root")
        {
            customer = customer.Parent;
        }

        return customer.Name;
    }

    [MethodImpl(OnTheStack)]
    private static string WalkedArgumentFurther(Customer customer)
    {
        while (customer.Name != "root")
        {
            customer = customer.Parent;
        }

        return customer.Name;
    }

    // An object that only hands another one on need never be made: the code then first needs the other one where it uses the variable.
    [MethodImpl(OnTheStack)]
    private static string OutOfNewObject(Node node, Node other, int i)
    {
        Node held = node.Next.InBox().Value;
        other.Prop = held.MarkedOr(other, i == 1);
        return "" + node.Prop.InBoxOrNext(i).Value.Count;
    }

    // The same through two such objects and a second variable.
    [MethodImpl(OnTheStack)]
    private static string OutOfNewObjectOnceMore(Node node, Node other, int i)
    {
        Node held = node.Next.InBox().Value;
        Node again = held.InBox().Value;
        other.Prop = again.MarkedOr(other, i == 1);
        return "" + node.Prop.InBoxOrNext(i).Value.Later(i).Count;
    }

    [MethodImpl(OnTheStack)]
    private static void Use(object value)
    {
    }
}
