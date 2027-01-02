// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.CrashPrograms.Shapes;

/// <summary>One object with a member of each kind that a statement can use.</summary>
public class Node
{
    public string Name;
    public Node Next;
    public object Boxed;
    public IShow Show;
    public Task<Node> Loading;
    public Action Callback;
    public int Count;
    public long Long;
    public short Short;
    public uint Unsigned;
    public decimal Money;
    public double Rate;
    public bool Flag;
    public byte Small;
    public int? Maybe;
    public int[] Numbers;
    public Node[] Nodes;
    public Node[][] Grid;
    public Node[,] Table;
    public List<Node> List;
    public Dictionary<string, Node> Map = [];
    public Big Big;
    public Pair Pair;

    public event Action Changed;

    public Node Prop { get; set; }

    public string Text => Name.ToUpperInvariant();

    public Node Mapped => Map["a"];

    /// <summary>A node whose collections have nulls in them.</summary>
    public static Node Full() => new()
    {
        Name = "n",
        Numbers = new int[5],
        Nodes = new Node[4],
        List = [new Node { Name = "a" }, null, new Node()],
        Grid = [new Node[2], null],
        Table = new Node[2, 2],
    };

    public virtual string Title() => Name;

    public string Plain() => Name;

    public void Touch() => Count++;

    public Node Self() => this;

    public Node Find(int i)
    {
        if (i > 3)
        {
            return Next;
        }

        return i == 2 ? null : this;
    }

    public Node Pick(bool other) => other ? Others.Node : this;

    public Node Checked(string name) => name.Length > 0 ? this : throw new ArgumentException(name);

    public Node SelfOrNull(bool self) => self ? this : null;

    public Node Or(Node other, bool mine) => mine ? this : other;

    public Node Marked(object mark)
    {
        Boxed = mark;
        return this;
    }

    public Node From(int i)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(i);
        return this;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Node Later(int i) => i > 3 ? Next : this;

    public Node MarkedOr(Node other, bool mine)
    {
        Boxed = "b";
        return mine ? this : other;
    }

    public Node Found(int i) => Find(i);

    public int CountOfFound(int i) => Find(i).Count;

    public Holding Held() => new(this);

    public (Node Node, int Number) Paired(int number) => (this, number);

    public (Holding Holding, int Number) Packed(int number) => (new(this), number);

    public StrongBox<Node> InBox() => new(this);

    public StrongBox<Node> InBoxOrNext(int i) => new(i > 50 ? Next : this);

    public void Give(out Node own) => own = this;

    public Node[] Row() => [this, Others.Node];

    public Counting Each() => new(this);

    public void Raise() => Changed();
}

public readonly struct Holding(Node node)
{
    public Node Node { get; } = node;

    public Holding Step(int i) => i > 3 ? default : new(Node);
}

public struct Counting(Node node)
{
    public int Current { get; private set; }

    public readonly Counting GetEnumerator() => this;

    public bool MoveNext() => ++Current < node.Count;
}

public abstract class Fluent<T>
    where T : Fluent<T>
{
    public int Length;
    public T Next;

    public T Named(string name) => name.Length > 0 ? (T)this : null;
}

public sealed class Stride : Fluent<Stride>;

public static class Others
{
    public static Node Node { get; } = new();
}

public sealed class Leaf : Node
{
    public Node Extra;

    public override string Title() => Extra.Name;
}

public interface IShow
{
    IShow Inner { get; }

    string Show();
}

public sealed class Shower : IShow
{
    public IShow Hidden;

    public IShow Inner => Hidden;

    public string Show() => "s";
}

/// <summary>A struct that no register holds.</summary>
public struct Big
{
    public long A;
    public long B;
    public long C;
    public long D;
    public long E;
    public Node Ref;

    public readonly int Sum() => Ref.Count;
}

public struct Pair
{
    public Node Left;
    public Node Right;
}

public class Box<T>
{
    public T Value;

    public T Get() => Value;

    public string Text() => Value.ToString();
}

/// <summary>An object whose last fields are behind more bytes than the page at address zero has.</summary>
public class Huge
{
    public Block A;
    public Block B;
    public Node Far;
    public int FarCount;
}

[InlineArray(400)]
public struct Block
{
    private long _element;
}

public record Person(string First, Node Friend);

public record struct Spot(Node Here, int Zero);

/// <summary>The ways a constructor rejects a null.</summary>
public class Guard
{
    private readonly Node _node;

    public Guard(Node node) => _node = node ?? throw new ArgumentNullException(nameof(node));

    public Guard(Node node, int unused)
    {
        ArgumentNullException.ThrowIfNull(node);
        _node = node;
    }

    public Guard(Node node, long unused)
    {
        if (node == null)
        {
            throw new ArgumentNullException(nameof(node));
        }

        _node = node;
    }

    public string Name => _node.Name;
}

public class Primary(Node inner, string name)
{
    public string Go() => inner.Name + name;
}

public sealed class Holder : IDisposable
{
    public Node Item;

    public void Dispose() => Item.Count++;
}

public class Customer
{
    public int Level;

    public string Name { get; set; }

    public Address Address { get; init; }

    public Address Home { get; set; }

    public List<Order> Orders { get; } = [];

    public Customer Parent { get; set; }

    public decimal Limit { get; set; }

    public override string ToString() => Address.City + Name;
}

public class Address
{
    public string Street;

    public string City { get; set; }

    public Country Country { get; set; }
}

public class Country
{
    public string Code { get; set; }
}

public class Order
{
    public Lazy<Customer> Late;
    public WeakReference<Customer> Weak;

    public Customer Customer { get; set; }

    public Line[] Lines { get; set; }

    public int Quantity { get; set; }

    public DateTime? Due { get; set; }

    public Func<Order, int> Price { get; set; }

    public object Tag { get; set; }

    public IReadOnlyList<Line> View => Lines;

    /// <summary>An order with one whole line and one without a product.</summary>
    public static Order Sample() => new()
    {
        Customer = new Customer { Name = "c", Address = new Address { City = "x" } },
        Lines = [new Line { Product = new Product { Title = "t" } }, new Line()],
    };
}

public class Line
{
    public string Note;

    public Product Product { get; set; }

    public int Count { get; set; }
}

public class Product
{
    public int Stock;

    public string Title { get; set; }

    public Dictionary<string, string> Tags { get; set; }
}

public enum Status
{
    New,
    Done,
}

/// <summary>A generic base type whose abstract method finds nothing.</summary>
public abstract class Repository<T>
    where T : class
{
    protected T CachedValue;

    public abstract T Load(int id);

    public T Get(int id) => CachedValue ?? Load(id);

    public string Describe(int id) => Get(id).ToString();
}

public sealed class OrderRepository : Repository<Order>
{
    public Order Cached => CachedValue;

    public override Order Load(int id) => null;
}

public class Settings
{
    public string Region { get; set; }

    public Limits Limits { get; set; }
}

public class Limits
{
    public int Batch { get; set; }

    public long Max { get; set; }
}

public interface ILog
{
    void Write(string text);
}

public class Log : ILog
{
    public void Write(string text)
    {
    }
}

/// <summary>A service that was made without one of the objects it needs.</summary>
public class Service(ILog log, Settings settings)
{
    private readonly ILog _log = log;
    private readonly Settings _settings = settings;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Work(int count)
    {
        _log.Write("start");
        if (count > 2)
        {
            _log.Write(_settings.Region.Trim());
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public string Region() => _settings.Region;

    public async Task WorkLater(Order order)
    {
        await Task.CompletedTask;
        _log.Write(order.Customer.Name);
    }
}

public class Tree
{
    public Tree Left;
    public Tree Right;
    public int Value;
}
