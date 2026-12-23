// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Shapes;

/// <summary>Exceptions of the same types that no null or zero in the statement explains.</summary>
public sealed class TrapShapes : ShapeSet
{
    public override IReadOnlyList<CrashShape> All { get; }

    public TrapShapes() => All =
    [
        Trap(nameof(ThrownNullReference), CrashLabel.NullReference, () => ThrownNullReference(Order.Sample())),
        Trap(nameof(ThrownDivideByZero), CrashLabel.DivideByZero, () => ThrownDivideByZero(new Node())),
        Trap(nameof(ThrownArgumentNull), CrashLabel.ArgumentNull, () => ThrownArgumentNull(new Node())),
        Trap(nameof(ThrownWithMessage), CrashLabel.ArgumentNull, () => ThrownWithMessage(Order.Sample())),
        Trap(nameof(IndexTooLarge), CrashLabel.IndexOutOfRange, () => IndexTooLarge(new Node { Numbers = new int[1] })),
        Trap(nameof(FirstOfNone), CrashLabel.InvalidOperation, () => FirstOfNone(Order.Sample())),
        Trap(nameof(MaxOfNone), CrashLabel.InvalidOperation, () => MaxOfNone(Order.Sample())),
    ];

    [MethodImpl(OnTheStack)]
    private static void ThrownNullReference(Order order)
    {
        if (order.Lines[1].Product is null)
        {
            throw new NullReferenceException("The second line has no product.");
        }
    }

    [MethodImpl(OnTheStack)]
    private static void ThrownDivideByZero(Node node)
    {
        if (node.Count == 0)
        {
            throw new DivideByZeroException();
        }
    }

    // It blames an argument that is not null.
    [MethodImpl(OnTheStack)]
    private static void ThrownArgumentNull(Node node)
    {
        if (node.Count == 0)
        {
            throw new ArgumentNullException(nameof(node));
        }
    }

    [MethodImpl(OnTheStack)]
    private static void ThrownWithMessage(Order order)
    {
        if (order.Quantity == 0)
        {
            throw new ArgumentNullException(nameof(order), "The quantity must be set.");
        }
    }

    [MethodImpl(OnTheStack)]
    private static int IndexTooLarge(Node node) => node.Numbers[4];

    [MethodImpl(OnTheStack)]
    private static Order FirstOfNone(Order order) => order.Customer.Orders.First();

    [MethodImpl(OnTheStack)]
    private static int MaxOfNone(Order order) => order.Customer.Orders.Max(static o => o.Quantity);
}
