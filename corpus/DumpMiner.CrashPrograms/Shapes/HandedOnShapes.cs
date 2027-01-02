// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Shapes;

/// <summary>
/// Statements that use an object which something handed on that optimized code has nothing of: an object made for that, or a choice
/// whose outcome the compiler knows. The code finds only at the use that the first object is missing.
/// </summary>
public sealed class HandedOnShapes : ShapeSet
{
    public override IReadOnlyList<CrashShape> All { get; }

    public HandedOnShapes() => All =
    [
        Null(nameof(OutOfNewObject), () => OutOfNewObject(new Node(), new Node(), 1), Field("Node.Next").AsKey()),
        Null(nameof(OutOfNewObjectOnceMore), () => OutOfNewObjectOnceMore(new Node(), new Node(), 1), Field("Node.Next").AsKey()),
        Null(nameof(OwnElseOther), () => OwnElseOther(new Node { Prop = new Node() }, new Node(), 1), Field("Node.Next").AsKey()),
        Null(nameof(OwnElseOtherOfCall), () => OwnElseOtherOfCall(new Node { Prop = new Node() }, new Node(), 1), Field("Node.Next").AsKey()),
        Null(nameof(OwnElseOtherOfPattern), () => OwnElseOtherOfPattern(new Node { Prop = new Node() }, new Node(), 1), Field("Node.Next").AsKey()),
        Null(nameof(OwnElseOtherTwice), () => OwnElseOtherTwice(new Node { Prop = new Node() }, new Node(), 1), Field("Node.Next").AsKey()),
    ];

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

    // The method gives its own object back, so the compiler leaves the other one out. Before that, the statement does the same with
    // an object that is there and may be either.
    [MethodImpl(OnTheStack)]
    private static string OwnElseOther(Node node, Node other, int i) =>
        "" + node.Prop.Or(other, i == 1).Marked("a").Count + (node.Next.Or(other, true) ?? other).Marked("b").Count;

    [MethodImpl(OnTheStack)]
    private static string OwnElseOtherOfCall(Node node, Node other, int i) =>
        "" + node.Prop.Or(other, i == 1).Marked("a").Count + First(node.Next.Or(other, true), other).Marked("b").Count;

    private static Node First(Node node, Node other) => node ?? other;

    [MethodImpl(OnTheStack)]
    private static string OwnElseOtherOfPattern(Node node, Node other, int i) =>
        "" + node.Prop.Or(other, i == 1).Marked("a").Count + (node.Next.Or(other, true) is { } own ? own : other).Marked("b").Count;

    [MethodImpl(OnTheStack)]
    private static string OwnElseOtherTwice(Node node, Node other, int i) =>
        "" + node.Prop.Or(other, i == 1).Marked("a").Count + ((node.Next.Or(other, true) ?? other).Or(other, true) ?? other).Marked("b").Count;
}
