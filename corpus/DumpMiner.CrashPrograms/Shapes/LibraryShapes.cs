// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Shapes;

/// <summary>Values that .NET's own library returned as null, or got as null.</summary>
public sealed class LibraryShapes : ShapeSet
{
    private const string Generic = "System.Collections.Generic.";
    private const string Enumerable = "System.Linq.Enumerable.";

    public override IReadOnlyList<CrashShape> All { get; }

    public LibraryShapes() => All =
    [
        Null(nameof(DictionaryItem), () => DictionaryItem(new() { ["k"] = null }), Return(Generic + "Dictionary<TKey, TValue>.get_Item").AsKey()),
        Null(nameof(DictionaryMiss), () => DictionaryMiss(new() { ["a"] = "b" }), Local("value"), Return(Generic + "Dictionary<TKey, TValue>.TryGetValue").AsKey()),
        Null(nameof(DictionaryDefault), () => DictionaryDefault(new() { ["a"] = "b" }), Return(Generic + "CollectionExtensions.GetValueOrDefault").AsKey()),
        Null(nameof(ConcurrentMiss), () => ConcurrentMiss([]), Local("order"), Return("System.Collections.Concurrent.ConcurrentDictionary<TKey, TValue>.TryGetValue").AsKey()),
        Null(nameof(Dequeued), () => Dequeued(new Queue<Order>([null])), Local("order"), Return(Generic + "Queue<T>.Dequeue").AsKey()),
        Null(nameof(ListFind), () => ListFind(Order.Sample()), Return(Generic + "List<T>.Find").AsKey()),
        Null(nameof(FirstOrDefault), () => FirstOrDefault(Order.Sample()), Local("first"), Return(Enumerable + "FirstOrDefault").Or(Return(Enumerable + "TryGetFirst")).AsKey()),
        Null(nameof(LastOrDefault), () => LastOrDefault(Order.Sample()), Return(Enumerable + "LastOrDefault").AsKey()),
        Null(nameof(LazyValue), () => LazyValue(new Order { Late = new Lazy<Customer>(static () => null) }), Return("System.Lazy<T>.get_Value").Or(Field("System.Lazy<T>._value")).AsKey()),
        Null(nameof(NoLazy), () => NoLazy(new Order()), Field("Order.Late").AsKey()),
        Null(nameof(DeadReference), () => DeadReference(new Order { Weak = new WeakReference<Customer>(null) }), Local("customer"), Return("System.WeakReference<T>.TryGetTarget").AsKey()),
        Null(nameof(ItemOfSelect), () => ItemOfSelect(Node.Full()), LambdaArgument("item").AsKey(), Element("Node.List[1]").Or(Return(Generic + "IEnumerator<T>.get_Current"))),
        Null(nameof(PropertyInSum), () => PropertyInSum(Order.Sample()), Field("Line.Product").AsKey()),
        Null(nameof(PropertyInOrderBy), () => PropertyInOrderBy(Order.Sample()), Field("Line.Product").AsKey()),
        Null(nameof(CompareTo), () => CompareTo(new Customer(), new Customer { Name = "x" }), Field("Customer.Name").AsKey()),
        NullArgument(nameof(SourceOfWhere), () => SourceOfWhere(new Node()), Argument("source", Enumerable + "Where"), Field("Node.List").AsKey()),
        NullArgument(nameof(SelectorOfSelect), () => SelectorOfSelect(Order.Sample()), Argument("selector", Enumerable + "Select"), Field("Order.Price").AsKey()),
        NullArgument(nameof(Parsed), () => Parsed(new Node()), Argument("s", "System.Int32.Parse"), Field("Node.Name").AsKey()),
        NullArgument(nameof(PathOfFile), () => PathOfFile(new Node()), Argument("path", "System.IO.File.ReadAllText"), Field("Node.Name").AsKey()),
        NullArgument(nameof(KeyOfDictionary), () => KeyOfDictionary(new Node()), Argument("key", Generic + "Dictionary<TKey, TValue>.ContainsKey"), Field("Node.Name").AsKey()),
        NullArgument(nameof(Joined), () => Joined(new Node()), Argument("values", "System.String.Join"), Field("Node.Nodes").AsKey()),
        NullArgument(nameof(Format), () => Format(new Line()), Argument("format", "System.String.Format"), Field("Line.Note").AsKey()),
        NullArgument(nameof(Contained), () => Contained(new Line()), Argument("value", "System.String.Contains"), Field("Line.Note").AsKey()),
        NullArgument(nameof(CopyToList), () => CopyToList(new Order()), Argument("collection", Generic + "List<T>..ctor"), Field("Order.Lines").AsKey()),
        NullArgument(nameof(AddedRange), () => AddedRange(new Order()), Argument("collection", Generic + "List<T>.AddRange"), Field("Order.Lines").AsKey()),
        NullArgument(nameof(Encoded), () => Encoded(new Address()), Argument("s", "System.Text.Encoding.GetBytes").Or(Argument("s", "System.Text.UTF8Encoding.GetBytes")), Field("Address.Street").AsKey()),
        NullArgument(nameof(TextOfUri), () => TextOfUri(new Address()), Argument("uriString", "System.Uri..ctor"), Field("Address.Street").AsKey()),
    ];

    [MethodImpl(OnTheStack)]
    private static string DictionaryItem(Dictionary<string, Node> nodes) => nodes["k"].Name;

    [MethodImpl(OnTheStack)]
    private static int DictionaryMiss(Dictionary<string, string> texts)
    {
        texts.TryGetValue("missing", out string value);
        return value.Length;
    }

    [MethodImpl(OnTheStack)]
    private static int DictionaryDefault(Dictionary<string, string> texts) => texts.GetValueOrDefault("missing").Length;

    [MethodImpl(OnTheStack)]
    private static string ConcurrentMiss(ConcurrentDictionary<int, Order> orders)
    {
        orders.TryGetValue(4, out Order order);
        return order.Customer.Name;
    }

    [MethodImpl(OnTheStack)]
    private static string Dequeued(Queue<Order> orders)
    {
        Order order = orders.Dequeue();
        return order.Customer.Name;
    }

    [MethodImpl(OnTheStack)]
    private static string ListFind(Order order) => order.Customer.Orders.Find(static o => o.Quantity > 3).Customer.Name;

    [MethodImpl(OnTheStack)]
    private static string FirstOrDefault(Order order)
    {
        Line first = order.Lines.FirstOrDefault(static l => l.Count > 5);
        return first.Note;
    }

    [MethodImpl(OnTheStack)]
    private static string LastOrDefault(Order order) => order.Customer.Orders.LastOrDefault().Customer.Name;

    [MethodImpl(OnTheStack)]
    private static string LazyValue(Order order) => order.Late.Value.Name;

    [MethodImpl(OnTheStack)]
    private static string NoLazy(Order order) => order.Late.Value.Name;

    [MethodImpl(OnTheStack)]
    private static string DeadReference(Order order)
    {
        order.Weak.TryGetTarget(out Customer customer);
        return customer.Name;
    }

    [MethodImpl(OnTheStack)]
    private static int ItemOfSelect(Node node) => node.List.Select(static item => item.Name).Count(static name => name != null);

    [MethodImpl(OnTheStack)]
    private static int PropertyInSum(Order order) => order.Lines.Sum(static l => l.Product.Stock);

    [MethodImpl(OnTheStack)]
    private static string PropertyInOrderBy(Order order) => order.Lines.OrderBy(static l => l.Product.Title).First().Note;

    [MethodImpl(OnTheStack)]
    private static int CompareTo(Customer customer, Customer other) => customer.Name.CompareTo(other.Name);

    [MethodImpl(OnTheStack)]
    private static int SourceOfWhere(Node node) => node.List.Where(static n => n != null).Count();

    [MethodImpl(OnTheStack)]
    private static int SelectorOfSelect(Order order) => order.Customer.Orders.Select(order.Price).Count();

    [MethodImpl(OnTheStack)]
    private static int Parsed(Node node) => int.Parse(node.Name);

    [MethodImpl(OnTheStack)]
    private static string PathOfFile(Node node) => File.ReadAllText(node.Name);

    [MethodImpl(OnTheStack)]
    private static bool KeyOfDictionary(Node node) => node.Map.ContainsKey(node.Name);

    [MethodImpl(OnTheStack)]
    private static string Joined(Node node) => string.Join<Node>(",", node.Nodes);

    [MethodImpl(OnTheStack)]
    private static string Format(Line line) => string.Format(line.Note, 4);

    [MethodImpl(OnTheStack)]
    private static bool Contained(Line line) => "abc".Contains(line.Note);

    [MethodImpl(OnTheStack)]
    private static List<Line> CopyToList(Order order) => new(order.Lines);

    [MethodImpl(OnTheStack)]
    private static void AddedRange(Order order)
    {
        List<Line> lines = [];
        lines.AddRange(order.Lines);
    }

    [MethodImpl(OnTheStack)]
    private static byte[] Encoded(Address address) => Encoding.UTF8.GetBytes(address.Street);

    [MethodImpl(OnTheStack)]
    private static Uri TextOfUri(Address address) => new(address.Street);
}
