// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Shapes;

/// <summary>Reads and writes through fields, properties, elements, structs and statics that are null.</summary>
public sealed class AccessShapes : ShapeSet
{
    private static readonly Node ReadonlyNode;
    private static readonly string[] Table = ["a", "b", null, "d"];
    private static Node s_node;
    private static Dictionary<string, Order> s_map;

    [ThreadStatic]
    private static Node t_node;

    public override IReadOnlyList<CrashShape> All { get; }

    public AccessShapes() => All =
    [
        Null(nameof(StringLength), () => StringLength(new Node()), Field("Node.Name").AsKey()),
        Null(nameof(StringIndex), () => StringIndex(new Node()), Field("Node.Name").AsKey()),
        Null(nameof(StringTrim), () => StringTrim(new Node()), Field("Node.Name").AsKey()),
        Null(nameof(ArrayLength), () => ArrayLength(new Node()), Field("Node.Numbers").AsKey()),
        Null(nameof(ArrayGet), () => ArrayGet(new Node(), 2), Field("Node.Numbers").AsKey()),
        Null(nameof(ArraySet), () => ArraySet(new Node(), 2), Field("Node.Numbers").AsKey()),
        Null(nameof(ObjectArraySet), () => ObjectArraySet(new Node(), 2), Field("Node.Nodes").AsKey()),
        Null(nameof(ArrayOfArrays), () => ArrayOfArrays(Node.Full(), 1), Element("Node.Grid[1]").AsKey()),
        Null(nameof(TableItem), () => TableItem(Node.Full(), 1), Element("Node.Table[1, 0]").AsKey()),
        Null(nameof(NoTable), () => NoTable(new Node(), 1), Field("Node.Table").AsKey()),
        Null(nameof(ListItem), () => ListItem(Node.Full(), 1), Element("Node.List[1]").AsKey()),
        Null(nameof(ListAdd), () => ListAdd(new Node()), Field("Node.List").AsKey()),
        Null(nameof(Property), () => Property(new Node()), Field("Node.Prop").AsKey()),
        Null(nameof(InheritedField), () => InheritedField(new Leaf()), Field("Node.Next").AsKey()),
        Null(nameof(ThirdOfFour), () => ThirdOfFour(new Node { Next = new Node() }), Field("Node.Next").AsKey()),
        Null(nameof(FourProperties), () => FourProperties(Order.Sample()), Field("Address.Country").AsKey()),
        Null(nameof(FieldOfElement), () => FieldOfElement(Order.Sample()), Field("Product.Tags").AsKey()),
        Null(nameof(PropertyOverField), () => PropertyOverField(new Order()), Field("Order.Lines").AsKey()),
        Null(nameof(GenericField), () => GenericField(new Box<Node>()), Field("Box<T>.Value").AsKey()),
        Null(nameof(GenericBaseField), () => GenericBaseField(new OrderRepository()), Field("Repository<T>.CachedValue").AsKey()),
        Null(nameof(FarField), () => FarField(new Huge()), Field("Huge.Far").AsKey()),
        Null(nameof(FarFromNull), () => FarFromNull(null), Argument("huge").AsKey()),
        Null(nameof(DoubleField), () => DoubleField(new Node()), Field("Node.Next").AsKey()),
        Null(nameof(AddTo), () => AddTo(new Node()), Field("Node.Next").AsKey()),
        Null(nameof(StoreReference), () => StoreReference(new Node(), new Node()), Field("Node.Next").AsKey()),
        Null(nameof(StoreInArgument), () => StoreInArgument(null, new Node()), Argument("parent").AsKey()),
        Null(nameof(StoreInProperty), () => StoreInProperty(new Order(), new Address()), Field("Order.Customer").AsKey()),
        Null(nameof(StoreInBoth), () => StoreInBoth(new Node { Prop = new Node() }, new Node()), Field("Node.Next").AsKey()),
        Null(nameof(StoreInElement), () => StoreInElement(Node.Full(), 1), Element("Node.List[1]").AsKey()),
        Null(nameof(StoreInStatic), () =>
        {
            s_node = null;
            StoreInStatic(new Node());
        }, Static("AccessShapes.s_node").AsKey()),
        Null(nameof(StoreDelegate), () => StoreDelegate(new Node()), Field("Node.Prop").AsKey()),
        Null(nameof(StoreStruct), () => StoreStruct(new Node(), new Pair { Left = new Node() }), Field("Node.Next").AsKey()),
        Null(nameof(CopyOfReferences), () => CopyOfReferences(new Node()), Field("Node.Next").AsKey()),
        Null(nameof(LastCondition), () => LastCondition(new Node { Flag = true, Prop = new Node() }), Field("Node.Next").AsKey()),
        Null(nameof(SecondOperand), () => SecondOperand(new Node { Prop = new Node() }), Field("Node.Next").AsKey()),
        Null(nameof(SameFieldTwice), () => SameFieldTwice(new Node { Prop = new Node() }), Field("Node.Next").AsKey()),
        Null(nameof(Interpolated), () => Interpolated(new Node { Next = new Node() }), Field("Node.Prop").AsKey()),
        Null(nameof(SwitchArm), () => SwitchArm(new Node(), 2), Field("Node.Next").AsKey()),
        Null(nameof(SwitchOnLength), () => SwitchOnLength(new Address()), Field("Address.City").AsKey()),
        Null(nameof(StructField), () => StructField(new Node { Pair = new Pair { Left = new Node() } }), Field("Pair.Right").AsKey()),
        Null(nameof(MethodOfStruct), () => MethodOfStruct(new Node()), Field("Big.Ref").AsKey()),
        Null(nameof(StructArgument), () => StructArgument(default), Field("Big.Ref").AsKey()),
        Null(nameof(CopyOfStruct), () => CopyOfStruct(new Node()), Field("Node.Next").AsKey()),
        Null(nameof(RecordProperty), () => RecordProperty(new Person("a", null)), Field("Person.Friend").AsKey()),
        Null(nameof(RecordStructProperty), () => RecordStructProperty(new Spot(null, 1)), Field("Spot.Here").AsKey()),
        Null(nameof(BoxedInt), () => BoxedInt(new Node()), Field("Node.Boxed").AsKey()),
        Null(nameof(BoxedEnum), () => BoxedEnum(Order.Sample()), Field("Order.Tag").AsKey()),
        Null(nameof(CastOfNull), () => CastOfNull(new Node()), Field("Node.Boxed").AsKey()),
        Null(nameof(OtherClass), () => OtherClass(new Node { Next = new Node() }), Cast("Leaf").AsKey()),
        Null(nameof(OtherInterface), () => OtherInterface(new Node { Boxed = "x" }), Cast("IShow").AsKey()),
        Null(nameof(AsOfNull), () => AsOfNull(new Node()), Field("Node.Boxed").AsKey()),
        NoValue(nameof(NoIntValue), () => NoIntValue(new Node()), Field("Node.Maybe").AsKey()),
        NoValue(nameof(NoIntToCast), () => NoIntToCast(new Node()), Field("Node.Maybe").AsKey()),
        NoValue(nameof(NoDateValue), () => NoDateValue(Order.Sample()), Field("Order.Due").AsKey()),
        Null(nameof(StaticField), () =>
        {
            s_node = null;
            StaticField();
        }, Static("AccessShapes.s_node").AsKey()),
        Null(nameof(ThreadStaticField), ThreadStaticField, Static("AccessShapes.t_node").AsKey()),
        Null(nameof(ReadonlyStaticField), ReadonlyStaticField, Static("AccessShapes.ReadonlyNode").AsKey()),
        Null(nameof(StaticProperty), StaticProperty, Static("AccessShapes.StaticNode").AsKey()),
        Null(nameof(StaticMap), () =>
        {
            s_map = null;
            StaticMap("k");
        }, Static("AccessShapes.s_map").AsKey()),
        Null(nameof(ElementOfStatic), () => ElementOfStatic(2), Element("AccessShapes.Table[2]").AsKey()),
        Null(nameof(Pointer), PointerToNothing, Argument("pointer").AsKey()),
    ];

    private static Node StaticNode { get; set; }

    [MethodImpl(OnTheStack)]
    private static int StringLength(Node node) => node.Name.Length;

    [MethodImpl(OnTheStack)]
    private static char StringIndex(Node node) => node.Name[0];

    [MethodImpl(OnTheStack)]
    private static string StringTrim(Node node) => node.Name.Trim().ToLowerInvariant();

    [MethodImpl(OnTheStack)]
    private static int ArrayLength(Node node) => node.Numbers.Length;

    [MethodImpl(OnTheStack)]
    private static int ArrayGet(Node node, int i) => node.Numbers[i];

    [MethodImpl(OnTheStack)]
    private static void ArraySet(Node node, int i) => node.Numbers[i] = 3;

    [MethodImpl(OnTheStack)]
    private static void ObjectArraySet(Node node, int i) => node.Nodes[i] = node;

    [MethodImpl(OnTheStack)]
    private static Node ArrayOfArrays(Node node, int i) => node.Grid[i][0];

    [MethodImpl(OnTheStack)]
    private static string TableItem(Node node, int i) => node.Table[i, 0].Name;

    [MethodImpl(OnTheStack)]
    private static Node NoTable(Node node, int i) => node.Table[i, 0];

    [MethodImpl(OnTheStack)]
    private static string ListItem(Node node, int i) => node.List[i].Name;

    [MethodImpl(OnTheStack)]
    private static void ListAdd(Node node) => node.List.Add(node);

    [MethodImpl(OnTheStack)]
    private static string Property(Node node) => node.Prop.Name;

    [MethodImpl(OnTheStack)]
    private static string InheritedField(Leaf leaf) => leaf.Next.Name;

    [MethodImpl(OnTheStack)]
    private static string ThirdOfFour(Node node) => node.Next.Next.Next.Name;

    [MethodImpl(OnTheStack)]
    private static string FourProperties(Order order) => order.Customer.Address.Country.Code.ToUpperInvariant();

    [MethodImpl(OnTheStack)]
    private static string FieldOfElement(Order order) => order.Lines[0].Product.Tags["a"];

    [MethodImpl(OnTheStack)]
    private static int PropertyOverField(Order order) => order.View.Count;

    [MethodImpl(OnTheStack)]
    private static string GenericField(Box<Node> box) => box.Value.Name;

    [MethodImpl(OnTheStack)]
    private static Customer GenericBaseField(OrderRepository repository) => repository.Cached.Customer;

    [MethodImpl(OnTheStack)]
    private static string FarField(Huge huge) => huge.Far.Name;

    [MethodImpl(OnTheStack)]
    private static int FarFromNull(Huge huge) => huge.FarCount;

    [MethodImpl(OnTheStack)]
    private static double DoubleField(Node node) => node.Next.Rate * 2;

    [MethodImpl(OnTheStack)]
    private static void AddTo(Node node) => node.Next.Count += 5;

    [MethodImpl(OnTheStack)]
    private static void StoreReference(Node node, Node value) => node.Next.Boxed = value;

    [MethodImpl(OnTheStack)]
    private static void StoreInArgument(Node parent, Node child)
    {
        child.Count++;
        parent.Next = child;
    }

    [MethodImpl(OnTheStack)]
    private static void StoreInProperty(Order order, Address address) => order.Customer.Home = address;

    [MethodImpl(OnTheStack)]
    private static void StoreInBoth(Node node, Node value) => node.Next.Boxed = node.Prop.Boxed = value;

    [MethodImpl(OnTheStack)]
    private static void StoreInElement(Node node, int i) => node.List[i].Next = node;

    [MethodImpl(OnTheStack)]
    private static void StoreInStatic(Node value) => s_node.Prop = value;

    [MethodImpl(OnTheStack)]
    private static void StoreDelegate(Node node) => node.Prop.Callback = node.Touch;

    [MethodImpl(OnTheStack)]
    private static void StoreStruct(Node node, Pair pair) => node.Next.Pair = pair;

    [MethodImpl(OnTheStack)]
    private static Node CopyOfReferences(Node node)
    {
        Pair pair = node.Next.Pair;
        return pair.Right ?? pair.Left;
    }

    [MethodImpl(OnTheStack)]
    private static int LastCondition(Node node)
    {
        if (node.Flag && node.Prop.Small == 0 && node.Next.Flag)
        {
            return 1;
        }

        return 2;
    }

    [MethodImpl(OnTheStack)]
    private static string SecondOperand(Node node) => node.Prop.Name + "/" + node.Next.Name;

    [MethodImpl(OnTheStack)]
    private static bool SameFieldTwice(Node node) => node.Prop.Count == node.Next.Count;

    [MethodImpl(OnTheStack)]
    private static string Interpolated(Node node) => $"{node.Next.Count}:{node.Prop.Count}:{node.Name}";

    [MethodImpl(OnTheStack)]
    private static string SwitchArm(Node node, int i) => i switch
    {
        1 => node.Name,
        2 => node.Next.Name,
        _ => node.Prop.Name,
    };

    [MethodImpl(OnTheStack)]
    private static int SwitchOnLength(Address address) => address.City.Length switch
    {
        1 => 2,
        _ => 3,
    };

    [MethodImpl(OnTheStack)]
    private static string StructField(Node node) => node.Pair.Right.Name + node.Pair.Left.Name;

    [MethodImpl(OnTheStack)]
    private static int MethodOfStruct(Node node) => node.Big.Sum();

    [MethodImpl(OnTheStack)]
    private static int StructArgument(Big big) => big.Ref.Count;

    [MethodImpl(OnTheStack)]
    private static long CopyOfStruct(Node node)
    {
        Big big = node.Next.Big;
        return big.A + big.E;
    }

    [MethodImpl(OnTheStack)]
    private static string RecordProperty(Person person) => person.First + person.Friend.Name;

    [MethodImpl(OnTheStack)]
    private static string RecordStructProperty(Spot spot) => spot.Here.Name;

    [MethodImpl(OnTheStack)]
    private static int BoxedInt(Node node) => (int)node.Boxed;

    [MethodImpl(OnTheStack)]
    private static Status BoxedEnum(Order order) => (Status)order.Tag;

    [MethodImpl(OnTheStack)]
    private static string CastOfNull(Node node) => ((Node)node.Boxed).Name;

    [MethodImpl(OnTheStack)]
    private static Node OtherClass(Node node) => (node.Next as Leaf).Extra;

    [MethodImpl(OnTheStack)]
    private static string OtherInterface(Node node) => (node.Boxed as IShow).Show();

    [MethodImpl(OnTheStack)]
    private static string AsOfNull(Node node) => (node.Boxed as IShow).Show();

    [MethodImpl(OnTheStack)]
    private static int NoIntValue(Node node) => node.Maybe.Value;

    [MethodImpl(OnTheStack)]
    private static int NoIntToCast(Node node) => (int)node.Maybe + 1;

    [MethodImpl(OnTheStack)]
    private static int NoDateValue(Order order) => order.Due.Value.Year;

    [MethodImpl(OnTheStack)]
    private static string StaticField() => s_node.Name;

    [MethodImpl(OnTheStack)]
    private static void ThreadStaticField() => t_node.Count++;

    [MethodImpl(OnTheStack)]
    private static void ReadonlyStaticField() => ReadonlyNode.Count++;

    [MethodImpl(OnTheStack)]
    private static void StaticProperty() => StaticNode.Count++;

    [MethodImpl(OnTheStack)]
    private static bool StaticMap(string key) => s_map.ContainsKey(key);

    [MethodImpl(OnTheStack)]
    private static int ElementOfStatic(int i) => Table[i].Length;

    private static unsafe void PointerToNothing() => Pointer(null);

    [MethodImpl(OnTheStack)]
    private static unsafe int Pointer(int* pointer) => *pointer;
}
