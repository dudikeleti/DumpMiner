// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Shapes;

/// <summary>Divisions by zero, by the type of the number and by where it was.</summary>
public sealed class ArithmeticShapes : ShapeSet
{
    private static readonly ValueSource ListCount = Field("System.Collections.Generic.List<T>.Count").Or(Field("System.Collections.Generic.List<T>._size")).AsKey();

    public override IReadOnlyList<CrashShape> All { get; }

    public ArithmeticShapes() => All =
    [
        Zero(nameof(ByInt), () => ByInt(new Node()), Field("Node.Count").AsKey()),
        Zero(nameof(ByLong), () => ByLong(new Node()), Field("Node.Long").AsKey()),
        Zero(nameof(ByShort), () => ByShort(new Node()), Field("Node.Short").AsKey()),
        Zero(nameof(RemainderOfUnsigned), () => RemainderOfUnsigned(new Node()), Field("Node.Unsigned").AsKey()),
        Zero(nameof(ByDecimal), () => ByDecimal(new Node()), Argument("d2", "System.Decimal.op_Division"), Field("Node.Money").AsKey()),
        Zero(nameof(ByIntAsDecimal), () => ByIntAsDecimal(new Node()), Argument("d2", "System.Decimal.op_Division"), Field("Node.Count").AsKey()),
        Zero(nameof(ByDecimalProperty), () => ByDecimalProperty(Order.Sample()), Argument("d2", "System.Decimal.op_Division"), Field("Customer.Limit").AsKey()),
        Zero(nameof(ByProperty), () => ByProperty(Order.Sample()), Field("Order.Quantity").AsKey()),
        Zero(nameof(ByPropertyUsedTwice), () => ByPropertyUsedTwice(new Settings { Limits = new Limits { Max = 7 } }, 10), Field("Limits.Batch").AsKey()),
        Zero(nameof(BySecondOfTwo), () => BySecondOfTwo(new Node { Long = 4 }), Field("Node.Count").AsKey()),
        Zero(nameof(ByArgument), () => ByArgument(10, new Node().Count), Argument("by").AsKey(), Field("Node.Count")),
        Zero(nameof(ByArrayLength), () => ByArrayLength(new Node { Numbers = [] }), Field("System.Array.Length").AsKey()),
        Zero(nameof(BySecondLength), () => BySecondLength(new Node { Numbers = [2, 5] }, new Node { Numbers = [] }), Field("System.Array.Length").AsKey()) with { Expression = "second.Numbers.Length" },
        Zero(nameof(ByListCount), () => ByListCount(Order.Sample()), ListCount),
        Zero(nameof(ByListCountInLocal), () => ByListCountInLocal(Order.Sample()), Local("orders"), ListCount),
        Zero(nameof(ByCountOfMatches), () => ByCountOfMatches(new Node { List = [] }), Return("System.Linq.Enumerable.Count").AsKey()),
        Zero(nameof(ByCountedLocal), () => ByCountedLocal(new Node { Nodes = new Node[3] }), Local("found").AsKey()),
        Zero(nameof(ByDifference), () => ByDifference(5, 5)) with { Expression = "(first - second)" },
        Zero(nameof(RemainderOfDifference), () => RemainderOfDifference(new Limits { Max = 7 })) with { Expression = "(limits.Max - 7)" },
        Null(nameof(NullBeforeDivision), () => NullBeforeDivision(new Settings(), 10), Field("Settings.Limits").AsKey()),
    ];

    [MethodImpl(OnTheStack)]
    private static int ByInt(Node node) => 100 / node.Count;

    [MethodImpl(OnTheStack)]
    private static long ByLong(Node node) => 100L / node.Long;

    [MethodImpl(OnTheStack)]
    private static int ByShort(Node node) => 100 / node.Short;

    [MethodImpl(OnTheStack)]
    private static uint RemainderOfUnsigned(Node node) => 100u % node.Unsigned;

    [MethodImpl(OnTheStack)]
    private static decimal ByDecimal(Node node) => 100m / node.Money;

    [MethodImpl(OnTheStack)]
    private static decimal ByIntAsDecimal(Node node) => 100m / node.Count;

    [MethodImpl(OnTheStack)]
    private static decimal ByDecimalProperty(Order order) => 100m / order.Customer.Limit;

    [MethodImpl(OnTheStack)]
    private static double ByProperty(Order order) => (double)(1000 / order.Quantity) * 1.5;

    [MethodImpl(OnTheStack)]
    private static int ByPropertyUsedTwice(Settings settings, int count) => (count + settings.Limits.Batch - 1) / settings.Limits.Batch;

    [MethodImpl(OnTheStack)]
    private static long BySecondOfTwo(Node node) => (100 / node.Long) + (50 / node.Count);

    [MethodImpl(OnTheStack)]
    private static int ByArgument(int all, int by) => all / by;

    [MethodImpl(OnTheStack)]
    private static int ByArrayLength(Node node) => 100 / node.Numbers.Length;

    [MethodImpl(OnTheStack)]
    private static int BySecondLength(Node first, Node second) => (100 / first.Numbers.Length) + (90 / second.Numbers.Length);

    [MethodImpl(OnTheStack)]
    private static int ByListCount(Order order) => 100 / order.Customer.Orders.Count;

    [MethodImpl(OnTheStack)]
    private static int ByListCountInLocal(Order order)
    {
        int orders = order.Customer.Orders.Count;
        int lines = order.Lines.Length;
        return (100 / lines) + (100 / orders);
    }

    [MethodImpl(OnTheStack)]
    private static int ByCountOfMatches(Node node) => 100 / node.List.Where(static n => n != null).Count();

    [MethodImpl(OnTheStack)]
    private static int ByCountedLocal(Node node)
    {
        int found = 0;
        foreach (Node item in node.Nodes)
        {
            if (item != null)
            {
                found++;
            }
        }

        return 100 / found;
    }

    [MethodImpl(OnTheStack)]
    private static int ByDifference(int first, int second) => 100 / (first - second);

    [MethodImpl(OnTheStack)]
    private static long RemainderOfDifference(Limits limits) => 100 % (limits.Max - 7);

    [MethodImpl(OnTheStack)]
    private static int NullBeforeDivision(Settings settings, int count) => count / settings.Limits.Batch;
}
