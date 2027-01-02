// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Shapes;

/// <summary>Calls on null, calls that return null, and arguments that are null.</summary>
public sealed class CallShapes : ShapeSet
{
    public override IReadOnlyList<CrashShape> All { get; }

    public CallShapes() => All =
    [
        Null(nameof(VirtualCall), () => VirtualCall(new Node()), Field("Node.Next").AsKey()),
        Null(nameof(PlainCall), () => PlainCall(new Node()), Field("Node.Next").AsKey()),
        Null(nameof(InterfaceCall), () => InterfaceCall(new Node()), Field("Node.Show").AsKey()),
        Null(nameof(CallOnLast), () => CallOnLast(new Node()), Field("Node.Next").AsKey()),
        Null(nameof(CallBetweenCalls), () => CallBetweenCalls(new Node()), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObject), () => CallWithOwnObject(new Node()), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObjectOnElement), () => CallWithOwnObjectOnElement(new Node { Nodes = [null] }), Element("Node.Nodes[0]").AsKey()),
        Null(nameof(CallWithOwnObjectOnLocal), () => CallWithOwnObjectOnLocal(new Node(), 1), Local("last"), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObjectOnReturned), () => CallWithOwnObjectOnReturned(new Node()), Return("CallShapes.Dropped").AsKey()),
        Null(nameof(CallWithOwnObjectTwice), () => CallWithOwnObjectTwice(new Node { Next = new Node() }), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObjectOrOther), () => CallWithOwnObjectOrOther(new Node(), 1), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObjectChecked), () => CallWithOwnObjectChecked(new Node()), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObjectWithin), () => CallWithOwnObjectWithin(new Node()), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObjectUsedWithin), () => CallWithOwnObjectUsedWithin(new Node()), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObjectAsType), () => CallWithOwnObjectAsType(new Stride()), Field("Fluent<T>.Next").AsKey()),
        Null(nameof(CallWithOwnObjectOrNull), () => CallWithOwnObjectOrNull(new Node(), false), Return("Node.SelfOrNull").AsKey()),
        Null(nameof(CallWithOwnObjectOrNullInLoop), () => CallWithOwnObjectOrNullInLoop(new Node(), new Node { Name = "ab" }, false), Return("Node.SelfOrNull").AsKey()),
        Null(nameof(CallWithOwnObjectMarked), () => CallWithOwnObjectMarked(new Node(), 1), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObjectMarkedBefore), () => CallWithOwnObjectMarkedBefore(new Node(), 1), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObjectMarkedOfElement), () => CallWithOwnObjectMarkedOfElement(Node.Full(), new Node { Next = new Node() }, 1), Element("Node.Nodes[0]").AsKey()),
        Null(nameof(CallWithOwnObjectMarkedInEither), () => CallWithOwnObjectMarkedInEither(new Node(), 1), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObjectMarkedOrOther), () => CallWithOwnObjectMarkedOrOther(new Node(), new Node(), 1), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObjectMarkedInTuple), () => CallWithOwnObjectMarkedInTuple(new Node(), 1), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObjectMarkedInStructInTuple), () => CallWithOwnObjectMarkedInStructInTuple(new Node(), 1), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObjectMarkedAndCast), () => CallWithOwnObjectMarkedAndCast(new Node(), 1), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObjectPackedOrOther), () => CallWithOwnObjectPackedOrOther(new Node(), new Node(), 1), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObjectElseOther), () => CallWithOwnObjectElseOther(new Node(), new Node()), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObjectPackedElseOther), () => CallWithOwnObjectPackedElseOther(new Node(), new Node(), 1), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObjectInStruct), () => CallWithOwnObjectInStruct(new Node()), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObjectInTuple), () => CallWithOwnObjectInTuple(new Node(), 1), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObjectOfElementInTuple), () => CallWithOwnObjectOfElementInTuple(new Node { Nodes = [new Node()] }, 1), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObjectInStructInTuple), () => CallWithOwnObjectInStructInTuple(new Node(), 1), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObjectInBox), () => CallWithOwnObjectInBox(new Node()), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObjectInArray), () => CallWithOwnObjectInArray(new Node()), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObjectInLoop), () => CallWithOwnObjectInLoop(new Node()), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObjectAsOut), () => CallWithOwnObjectAsOut(new Node(), 3), Field("Node.Next").AsKey()),
        Null(nameof(CallWithOwnObjectAsOutOfElement), () => CallWithOwnObjectAsOutOfElement(new Node { Nodes = [null] }), Element("Node.Nodes[0]").AsKey()),
        Null(nameof(CallWithOwnObjectPassedOn), () => CallWithOwnObjectPassedOn(new Node(), 1), Field("Node.Next").AsKey()),
        Null(nameof(DelegateField), () => DelegateField(new Node()), Field("Node.Callback").AsKey()),
        Null(nameof(DelegateProperty), () => DelegateProperty(Order.Sample()), Field("Order.Price").AsKey()),
        Null(nameof(EventWithoutHandlers), () => EventWithoutHandlers(new Node()), Field("Node.Changed").AsKey()),
        Null(nameof(ToStringOfNull), () => ToStringOfNull(Order.Sample()), Field("Order.Tag").AsKey()),
        Null(nameof(GetTypeOfNull), () => GetTypeOfNull(Order.Sample()), Field("Order.Tag").AsKey()),
        Null(nameof(InterfaceProperty), () => InterfaceProperty(new Node { Show = new Shower() }), Return("IShow.get_Inner").Or(Return("Shower.get_Inner")), Field("Shower.Hidden").AsKey()),
        Null(nameof(ReturnedNull), () => ReturnedNull(new Node(), 2), Return("Node.Find").AsKey()),
        Null(nameof(ReturnedField), () => ReturnedField(new Box<Node>()), Return("Box<T>.Get"), Field("Box<T>.Value").AsKey()),
        Null(nameof(InsideVirtual), () => InsideVirtual(new Leaf()), Field("Leaf.Extra").AsKey()),
        Null(nameof(InsideGetter), () => InsideGetter(new Node()), Field("Node.Name").AsKey()),
        Null(nameof(InsideGeneric), () => InsideGeneric(new Box<Node>()), Field("Box<T>.Value").AsKey()),
        Null(nameof(InsideToString), () => InsideToString(new Customer { Name = "z" }), Field("Customer.Address").AsKey()),
        Null(nameof(AbstractResult), () => AbstractResult(new OrderRepository()), Return("Repository<T>.Get").Or(Return("Repository<T>.Load"), Return("OrderRepository.Load")).AsKey()),
        Null(nameof(InjectedNull), () => InjectedNull(new Service(null, new Settings())), Field("Service._log").AsKey()),
        Null(nameof(InjectedWithoutRegion), () => InjectedWithoutRegion(new Service(new Log(), new Settings())), Field("Settings.Region").AsKey()),
        Null(nameof(SecondInjectedNull), () => SecondInjectedNull(new Service(new Log(), null)), Field("Service._settings").AsKey()),
        Null(nameof(PrimaryConstructor), () => PrimaryConstructor(new Primary(null, "x")), Field("Primary.inner").Or(Captured("inner")).AsKey()),
        Null(nameof(ConstrainedCall), () => ConstrainedCall(new Node()), Argument("value", nameof(TextOf)).AsKey(), Field("Node.Next")),
        Null(nameof(EighthArgument), () => EighthArgument(new Node()), Argument("h", nameof(Eight)).AsKey(), Field("Node.Next")),
        Null(nameof(ArgumentOfComparer), () => ArgumentOfComparer(new Node()), Argument("right", nameof(Compare)).AsKey(), Field("Node.Next")),
        Null(nameof(SecondArgument), () => SecondArgument(new Customer(), null), Argument("other").AsKey()),
        Null(nameof(ArgumentFromCaller), () => ArgumentFromCaller(new Node(), new Node().Next), Argument("other").AsKey(), Field("Node.Next")),
        Null(nameof(ArgumentFromReturn), ArgumentFromReturn, Argument("node", nameof(NameOf)).AsKey(), Return("CallShapes.Nothing")),
        Null(nameof(ArgumentOfDelegate), () => ArgumentOfDelegate(new Node()), Argument("d", nameof(Two)).AsKey(), Field("Node.Next")),
        Null(nameof(ArgumentOfExtension), () => ArgumentOfExtension(new Line()), Argument("text", "Extensions.Shout"), Field("Line.Note").AsKey()),
        Null(nameof(ReferenceToField), ReferenceToNext, Argument("node").AsKey(), Field("Node.Next")),
        Null(nameof(Recursive), () => Recursive(new Tree { Left = new Tree() }), Argument("tree").AsKey(), Field("Tree.Left")),
        Null(nameof(RecursiveField), () => RecursiveField(new Tree { Left = new Tree { Value = 1 } }), Field("Tree.Right").AsKey()),
        NullArgument(nameof(GuardWithThrow), () => GuardWithThrow(new Node()), Argument("node", "Guard..ctor").AsKey(), Field("Node.Next")),
        NullArgument(nameof(GuardWithThrowIfNull), () => GuardWithThrowIfNull(new Node()), Argument("argument", "System.ArgumentNullException.ThrowIfNull"), Argument("node", "Guard..ctor").AsKey(), Field("Node.Next")),
        NullArgument(nameof(GuardWithIf), () => GuardWithIf(new Node()), Argument("node", "Guard..ctor").AsKey(), Field("Node.Next")),
        NullArgument(nameof(GuardOfTwo), () => GuardOfTwo(new Order()), Argument("customer", nameof(Check)).AsKey(), Field("Order.Customer")),
    ];

    [MethodImpl(OnTheStack)]
    private static string VirtualCall(Node node) => node.Next.Title();

    [MethodImpl(OnTheStack)]
    private static string PlainCall(Node node) => node.Next.Plain();

    [MethodImpl(OnTheStack)]
    private static string InterfaceCall(Node node) => node.Show.Show();

    [MethodImpl(OnTheStack)]
    private static string CallOnLast(Node node) => node.Next.Self().Name;

    [MethodImpl(OnTheStack)]
    private static string CallBetweenCalls(Node node) => node.Self().Next.Self().Name;

    // The method called gives back its own object, or another one. The compiler can leave the check of the object to what the
    // caller does with the result.
    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObject(Node node) => "" + node.Next.Find(1).Count;

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectOnElement(Node node) => node.Nodes[0].Find(1).Name;

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectOnLocal(Node node, int i)
    {
        Node last = node.Next;
        return last.Find(i).Name;
    }

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectOnReturned(Node node) => Dropped(node).Find(1).Name;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Node Dropped(Node node) => node.Count == 0 ? null : node;

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectTwice(Node node) => node.Next.Find(1).Next.Find(1).Find(1).Name;

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectOrOther(Node node, int i) => "" + node.Next.Pick(i > 3).Count;

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectChecked(Node node) => node.Next.Checked("a").Name;

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectWithin(Node node) => node.Next.Found(1).Name;

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectUsedWithin(Node node) => "" + node.Next.CountOfFound(1);

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectAsType(Stride stride) => "" + stride.Next.Named("a").Length;

    // The first method gives its object back on one way and null on the other, so that what the next one stores in can be either.
    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectOrNull(Node node, bool self) => "" + node.SelfOrNull(self).Marked("a").Count;

    // The JIT's map gives the code of the loop to what comes before it.
    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectOrNullInLoop(Node node, Node other, bool self)
    {
        string all = "";
        for (int i = 0; i < 2; i++)
        {
            all += "" + node.SelfOrNull(self).Marked("a").Count + other.Name.Substring(1);
        }

        return all;
    }

    // The check of the object is of the first of three calls that are made on it, and stands before the machine code's only one.
    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectMarked(Node node, int i) => "" + node.Next.From(i).Marked("a").Later(i).Count;

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectMarkedBefore(Node node, int i)
    {
        Node own = node.Next.From(i).Marked("a");
        return own.Later(i).Name + own.Count;
    }

    // The object of the calls is loaded from the element that is missing.
    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectMarkedOfElement(Node node, Node other, int i) =>
        "" + node.Nodes[0].Next.From(i).Marked("a").Later(i).Count + other.Next.Later(i).Count;

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectMarkedInEither(Node node, int i) => "" + (i > 3 ? node.Next.From(i).Marked("a") : node.Next.From(i).Marked("b")).Later(i).Count;

    // The compiler knows that the second method gives its own object back here, which its IL does not show.
    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectMarkedOrOther(Node node, Node other, int i) => "" + node.Next.From(i).MarkedOr(other, true).Later(i).Count;

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectMarkedInTuple(Node node, int i) => "" + node.Next.From(i).Marked("a").Paired(i).Node.Later(i).Count;

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectMarkedInStructInTuple(Node node, int i) => "" + node.Next.From(i).Marked("a").Packed(i).Holding.Node.Later(i).Count;

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectMarkedAndCast(Node node, int i) => "" + ((Node)(object)node.Next.From(i).Marked("a")).Later(i).Count;

    // The compiler knows that the object is not null once it was used, so that the other one is not in the machine code.
    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectPackedOrOther(Node node, Node other, int i)
    {
        Node own = node.Next.Packed(i).Holding.Node;
        return "" + (own ?? other).Marked("a").Later(i).Count;
    }

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectElseOther(Node node, Node other) => "" + (node.Next.Self() ?? other).Name;

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectPackedElseOther(Node node, Node other, int i) => "" + (node.Next.Packed(i).Holding.Node ?? other).Marked("a").Count;

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectInStruct(Node node) => "" + node.Next.Held().Node.Count;

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectInTuple(Node node, int i) => "" + node.Next.Paired(i).Node.Count;

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectOfElementInTuple(Node node, int i) => "" + node.Nodes[0].Next.Paired(i).Node.Count + node.Name + i;

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectInStructInTuple(Node node, int i) => "" + node.Next.Packed(i).Holding.Node.Count;

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectInBox(Node node) => "" + node.Next.InBox().Value.Count;

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectInArray(Node node) => "" + node.Next.Row()[0].Count;

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectAsOut(Node node, int i)
    {
        node.Next.Give(out Node own);
        return own.Name + i;
    }

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectAsOutOfElement(Node node)
    {
        node.Nodes[0].Give(out Node own);
        return $"{own.Name}";
    }

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectPassedOn(Node node, int i) => "" + node.Next.Held().Step(i).Node.Count;

    [MethodImpl(OnTheStack)]
    private static string CallWithOwnObjectInLoop(Node node)
    {
        int sum = 0;
        foreach (int number in node.Next.Each())
        {
            sum += number;
        }

        return "" + sum;
    }

    [MethodImpl(OnTheStack)]
    private static void DelegateField(Node node) => node.Callback();

    [MethodImpl(OnTheStack)]
    private static int DelegateProperty(Order order) => order.Price(order) + 1;

    [MethodImpl(OnTheStack)]
    private static void EventWithoutHandlers(Node node) => node.Raise();

    [MethodImpl(OnTheStack)]
    private static string ToStringOfNull(Order order) => order.Tag.ToString();

    [MethodImpl(OnTheStack)]
    private static string GetTypeOfNull(Order order) => order.Tag.GetType().Name;

    [MethodImpl(OnTheStack)]
    private static string InterfaceProperty(Node node) => node.Show.Inner.Show();

    [MethodImpl(OnTheStack)]
    private static string ReturnedNull(Node node, int i) => node.Find(i).Name;

    [MethodImpl(OnTheStack)]
    private static string ReturnedField(Box<Node> box) => box.Get().Name;

    [MethodImpl(OnTheStack)]
    private static string InsideVirtual(Node node) => node.Title();

    [MethodImpl(OnTheStack)]
    private static string InsideGetter(Node node) => node.Text;

    [MethodImpl(OnTheStack)]
    private static string InsideGeneric(Box<Node> box) => box.Text();

    [MethodImpl(OnTheStack)]
    private static string InsideToString(Customer customer) => $"customer {customer}";

    [MethodImpl(OnTheStack)]
    private static string AbstractResult(OrderRepository repository) => repository.Describe(1);

    [MethodImpl(OnTheStack)]
    private static void InjectedNull(Service service) => service.Work(1);

    [MethodImpl(OnTheStack)]
    private static void InjectedWithoutRegion(Service service) => service.Work(5);

    [MethodImpl(OnTheStack)]
    private static string SecondInjectedNull(Service service) => service.Region();

    [MethodImpl(OnTheStack)]
    private static string PrimaryConstructor(Primary primary) => primary.Go();

    [MethodImpl(OnTheStack)]
    private static string ConstrainedCall(Node node) => TextOf(node.Next);

    [MethodImpl(OnTheStack)]
    private static string TextOf<T>(T value) => value.ToString();

    [MethodImpl(OnTheStack)]
    private static string EighthArgument(Node node) => Eight(node, node, node, node, node, node, node, node.Next);

    [MethodImpl(OnTheStack)]
    private static string Eight(Node a, Node b, Node c, Node d, Node e, Node f, Node g, Node h) => a.Name + h.Name;

    [MethodImpl(OnTheStack)]
    private static void ArgumentOfComparer(Node node) => Compare(node, node.Next);

    [MethodImpl(OnTheStack)]
    private static int Compare(Node left, Node right) => left.Count.CompareTo(right.Count);

    [MethodImpl(OnTheStack)]
    private static int SecondArgument(Customer customer, Customer other) => customer.Level.CompareTo(other.Level);

    [MethodImpl(OnTheStack)]
    private static int ArgumentFromCaller(Node node, Node other) => node.Count + other.Count;

    [MethodImpl(OnTheStack)]
    private static void ArgumentFromReturn() => NameOf(Nothing());

    [MethodImpl(OnTheStack)]
    private static Node Nothing() => null;

    [MethodImpl(OnTheStack)]
    private static string NameOf(Node node) => node.Name;

    [MethodImpl(OnTheStack)]
    private static string ArgumentOfDelegate(Node node)
    {
        Func<Node, Node, string> two = Two;
        return two(node, node.Next);
    }

    [MethodImpl(OnTheStack)]
    private static string Two(Node c, Node d) => c.Name + d.Name;

    [MethodImpl(OnTheStack)]
    private static string ArgumentOfExtension(Line line) => line.Note.Shout();

    private static void ReferenceToNext()
    {
        var node = new Node();
        ReferenceToField(ref node.Next);
    }

    [MethodImpl(OnTheStack)]
    private static string ReferenceToField(ref Node node) => node.Name;

    [MethodImpl(OnTheStack)]
    private static int Recursive(Tree tree) => tree.Value + Recursive(tree.Left);

    [MethodImpl(OnTheStack)]
    private static int RecursiveField(Tree tree) => tree.Value switch
    {
        5 => 1,
        1 => tree.Right.Value,
        _ => RecursiveField(tree.Left),
    };

    [MethodImpl(OnTheStack)]
    private static Guard GuardWithThrow(Node node) => new(node.Next);

    [MethodImpl(OnTheStack)]
    private static Guard GuardWithThrowIfNull(Node node) => new(node.Next, 1);

    [MethodImpl(OnTheStack)]
    private static Guard GuardWithIf(Node node) => new(node.Next, 1L);

    [MethodImpl(OnTheStack)]
    private static void GuardOfTwo(Order order) => Check(order.Customer, 4);

    [MethodImpl(OnTheStack)]
    private static void Check(Customer customer, int count)
    {
        ArgumentNullException.ThrowIfNull(customer);
        if (count == 0)
        {
            throw new ArgumentNullException(nameof(count));
        }
    }
}

internal static class Extensions
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Shout(this string text) => text.ToUpperInvariant() + "!";
}
