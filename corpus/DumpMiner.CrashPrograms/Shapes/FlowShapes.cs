// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Shapes;

/// <summary>Code that the compiler moves elsewhere, such as async methods, iterators and lambdas, and exception handling.</summary>
public sealed class FlowShapes : ShapeSet
{
    public override IReadOnlyList<CrashShape> All { get; }

    public FlowShapes() => All =
    [
        Async(nameof(AfterAwait), () => AfterAwait(new Node()), Field("Node.Next").AsKey()),
        Async(nameof(BeforeAwait), () => BeforeAwait(new Node()), Field("Node.Next").AsKey()),
        Async(nameof(LocalOverAwait), () => LocalOverAwait(new Node()), Local("next"), Field("Node.Next").AsKey()),
        Async(nameof(ArgumentOverAwait), () => ArgumentOverAwait(new Node().Next), Argument("node").AsKey(), Field("Node.Next")),
        Async(nameof(AwaitedNull), () => AwaitedNull(new Node()), Local("next"), Return("FlowShapes.LoadNext").AsKey()),
        Async(nameof(NoTask), () => NoTask(new Node()), Argument("task", "System.Runtime.CompilerServices.AsyncHelpers.Await"), Field("Node.Loading").AsKey()),
        Async(nameof(NoTaskReturned), () => NoTaskReturned(new Node()), Return("FlowShapes.LoadNoTask").AsKey(), Field("Node.Loading")),
        Async(nameof(SecondAwaited), () => SecondAwaited(Order.Sample()), Local("parent"), Return("FlowShapes.LoadParent").AsKey()),
        Async(nameof(LoopOverAwait), () => LoopOverAwait(Order.Sample()), Field("Customer.Parent").AsKey()),
        Async("FieldOfThisAfterAwait", () => new Service(null, null).WorkLater(Order.Sample()), Field("Service._log").AsKey()),
        Null(nameof(Iterator), () => Drain(Iterator(new Node())), Field("Node.Next").AsKey()),
        Null(nameof(IteratorOfNull), () => Drain(IteratorOfNull(null)), Argument("node").AsKey()),
        Null(nameof(IteratorOverArray), () => Drain(IteratorOverArray(new Node { Nodes = new Node[2] })), Local("item"), Element("Node.Nodes[0]").AsKey()),
        Null(nameof(Lambda), () => Lambda(new Node()), Captured("next").AsKey(), Local("next"), Field("Node.Next")),
        Null(nameof(LambdaInLambda), () => LambdaInLambda(new Node()), Captured("next").AsKey(), Local("next"), Field("Node.Next")),
        Null(nameof(LocalFunction), () => LocalFunction(new Node().Next), Captured("node").AsKey(), Argument("node"), Field("Node.Next")),
        Null(nameof(InTry), () => InTry(new Node()), Field("Node.Next").AsKey()),
        Null(nameof(InCatch), () => InCatch(new Node()), Field("Node.Next").AsKey()),
        Null(nameof(InFinally), () => InFinally(new Node()), Field("Node.Next").AsKey()),
        Null(nameof(CalledFromCatch), () => CalledFromCatch(new Node()), Argument("node", nameof(NameOf)).AsKey(), Field("Node.Next")),
        Null(nameof(Disposed), () => Disposed(new Holder()), Field("Holder.Item").AsKey()),
        NullArgument(nameof(Locked), () => Locked(new Node()), Argument("obj", "System.Threading.Monitor.Enter"), Local("gate"), Field("Node.Boxed").AsKey()),
    ];

    /// <summary>An async method stores its exception in its task, so its dump is taken where it throws.</summary>
    private CrashShape Async(string method, Func<Task> run, params IReadOnlyList<ValueSource> sources) =>
        Null(method, () => run().GetAwaiter().GetResult(), sources) with { HeldAtThrow = true };

    private static async Task<string> AfterAwait(Node node)
    {
        await Task.CompletedTask;
        return node.Next.Name;
    }

    private static async Task<string> BeforeAwait(Node node)
    {
        string name = node.Next.Name;
        await Task.CompletedTask;
        return name;
    }

    private static async Task<string> LocalOverAwait(Node node)
    {
        Node next = node.Next;
        await Task.CompletedTask;
        Use(next);
        return next.Name;
    }

    private static async Task<string> ArgumentOverAwait(Node node)
    {
        await Task.CompletedTask;
        return node.Name;
    }

    private static async Task<string> AwaitedNull(Node node)
    {
        Node next = await LoadNext(node);
        return next.Name;
    }

    [MethodImpl(OnTheStack)]
    private static Task<Node> LoadNext(Node node) => Task.FromResult(node.Next);

    private static async Task<string> NoTask(Node node)
    {
        Node next = await node.Loading;
        return next.Name;
    }

    private static async Task<string> NoTaskReturned(Node node)
    {
        Node next = await LoadNoTask(node);
        return next.Name;
    }

    [MethodImpl(OnTheStack)]
    private static Task<Node> LoadNoTask(Node node) => node.Loading;

    private static async Task<string> SecondAwaited(Order order)
    {
        Customer customer = await LoadCustomer(order);
        Customer parent = await LoadParent(order);
        return customer.Name + parent.Name;
    }

    [MethodImpl(OnTheStack)]
    private static async Task<Customer> LoadCustomer(Order order)
    {
        await Task.CompletedTask;
        return order.Customer;
    }

    [MethodImpl(OnTheStack)]
    private static async Task<Customer> LoadParent(Order order)
    {
        await Task.CompletedTask;
        return order.Customer.Parent;
    }

    private static async Task<string> LoopOverAwait(Order order)
    {
        foreach (Line line in order.Lines)
        {
            await Task.CompletedTask;
            if (line.Product is null)
            {
                return order.Customer.Parent.Name + line.Count;
            }
        }

        return "";
    }

    private static IEnumerable<string> Iterator(Node node)
    {
        yield return "a";
        yield return node.Next.Name;
    }

    private static IEnumerable<string> IteratorOfNull(Node node)
    {
        yield return "a";
        yield return node.Name;
    }

    private static IEnumerable<string> IteratorOverArray(Node node)
    {
        foreach (Node item in node.Nodes)
        {
            yield return item.Name;
        }
    }

    private static void Drain(IEnumerable<string> names)
    {
        foreach (string name in names)
        {
            Use(name);
        }
    }

    [MethodImpl(OnTheStack)]
    private static string Lambda(Node node)
    {
        Node next = node.Next;
        Func<string> name = () => next.Name;
        return name();
    }

    [MethodImpl(OnTheStack)]
    private static string LambdaInLambda(Node node)
    {
        Node next = node.Next;
        int two = 2;
        Func<Func<string>> name = () =>
        {
            int copy = two;
            return () => next.Name + copy;
        };
        return name()();
    }

    [MethodImpl(OnTheStack)]
    private static string LocalFunction(Node node)
    {
        return Name();

        [MethodImpl(OnTheStack)]
        string Name() => node.Name;
    }

    [MethodImpl(OnTheStack)]
    private static string InTry(Node node)
    {
        try
        {
            Use(node);
            return node.Next.Name;
        }
        finally
        {
            Use(node.Name);
        }
    }

    [MethodImpl(OnTheStack)]
    private static string InCatch(Node node)
    {
        try
        {
            throw new NotSupportedException();
        }
        catch (NotSupportedException)
        {
            return node.Next.Name;
        }
    }

    [MethodImpl(OnTheStack)]
    private static string InFinally(Node node)
    {
        try
        {
            Use(node);
        }
        finally
        {
            Use(node.Next.Name);
        }

        return "";
    }

    [MethodImpl(OnTheStack)]
    private static string CalledFromCatch(Node node)
    {
        try
        {
            throw new NotSupportedException();
        }
        catch (NotSupportedException)
        {
            return NameOf(node.Next);
        }
    }

    [MethodImpl(OnTheStack)]
    private static string NameOf(Node node) => node.Name;

    [MethodImpl(OnTheStack)]
    private static void Disposed(Holder holder)
    {
        using (holder)
        {
            Use(holder);
        }
    }

    [MethodImpl(OnTheStack)]
    private static int Locked(Node node)
    {
        object gate = node.Boxed;
        lock (gate)
        {
            return node.Count;
        }
    }

    [MethodImpl(OnTheStack)]
    private static void Use(object value)
    {
    }
}
