// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Shapes;

/// <summary>
/// Statements that read through a reference to an element. Optimized code needs no reference for that: it loads the element,
/// also where the statement has the reference from a field, another method or one of two places.
/// </summary>
public sealed class RefShapes : ShapeSet
{
    // The element of an array that only a variable has.
    private static readonly ValueSource s_second = ValueSource.Element("…[1]");

    public override IReadOnlyList<CrashShape> All { get; }

    public RefShapes() => All =
    [
        Null(nameof(ThroughRefField), () => ThroughRefField(["a", null], new(), 1), Field("RefShapes+Cursor<T>.Now").AsKey()),
        Null(nameof(OfStructThroughRefField), () => OfStructThroughRefField([new("a", "b"), new("c", null)], new(), 1), Field("RefShapes+Couple.Right").AsKey()),
        Null(nameof(OfStructThroughGivenField), () => OfCouples([new("a", "b"), new("c", null)], 1), Field("RefShapes+Couple.Right").AsKey()),
        Null(nameof(ThroughEither), () => ThroughEither(["a", null], new(), 1), Local("picked"), s_second.AsKey()),
        Null(nameof(ThroughSpanStart), () => ThroughSpanStart(["a", null], new(), 1), Local("first"), Return("System.Runtime.InteropServices.MemoryMarshal.GetReference").AsKey(), Field("System.Span<T>._reference")),
        Null(nameof(ThroughReturned), () => ThroughReturned(["a", null], new(), 1), Return("RefShapes.At").AsKey()),
        Null(nameof(OfStructThroughReturned), () => OfStructThroughReturned([new() { Ref = new() }, new()], new() { Nodes = [new(), new()] }, 1), Field("Big.Ref").AsKey()),
        Null(nameof(ThroughPassed), () => ThroughPassed(["a", null], new(), 1), Argument("text", nameof(LengthOf)), s_second.AsKey()),
    ];

    [MethodImpl(OnTheStack)]
    private static string ThroughRefField(string[] names, Spare spare, int at)
    {
        var cursor = new Cursor<string>(ref names[at]);
        return "" + cursor.Now.Length + spare.Names[1].Length;
    }

    [MethodImpl(OnTheStack)]
    private static string OfStructThroughRefField(Couple[] couples, Spare spare, int at)
    {
        var glance = new Glance(ref couples[0], ref couples[at]);
        return "" + glance.Now.Right.Length + spare.Names.Length;
    }

    private static string OfCouples(Couple[] couples, int at) => OfStructThroughGivenField(new(ref couples[0], ref couples[at]), new());

    [MethodImpl(OnTheStack)]
    private static string OfStructThroughGivenField(Glance glance, Spare spare) => "" + glance.Now.Right.Length + spare.Names.Length;

    [MethodImpl(OnTheStack)]
    private static string ThroughEither(string[] names, Spare spare, int at)
    {
        ref string picked = ref (at > 0 ? ref names[at] : ref spare.Names[0]);
        return "" + picked.Length + spare.Names[1].Length;
    }

    [MethodImpl(OnTheStack)]
    private static string ThroughSpanStart(string[] names, Spare spare, int at)
    {
        ref string first = ref MemoryMarshal.GetReference(names.AsSpan(at));
        return "" + first.Length + spare.Names[1].Length;
    }

    [MethodImpl(OnTheStack)]
    private static string ThroughReturned(string[] names, Spare spare, int at) => "" + At(names, at).Length + spare.Names[1].Length;

    [MethodImpl(OnTheStack)]
    private static string OfStructThroughReturned(Big[] bigs, Node spare, int at)
    {
        ref Big big = ref At(bigs, at);
        return "" + big.Ref.Count + spare.Nodes[1].Count;
    }

    [MethodImpl(OnTheStack)]
    private static string ThroughPassed(string[] names, Spare spare, int at) =>
        "" + LengthOf(ref at > 0 ? ref names[at] : ref spare.Names[0]) + spare.Names[1].Length;

    private static ref T At<T>(T[] all, int at) => ref all[at];

    private static int LengthOf(ref string text) => text.Length;

    private sealed class Spare
    {
        public string[] Names = ["b", "c"];
    }

    private ref struct Cursor<T>(ref T now)
    {
        public readonly ref T Now = ref now;
    }

    private ref struct Glance(ref Couple first, ref Couple now)
    {
        public readonly ref Couple First = ref first;
        public readonly ref Couple Now = ref now;
    }

    private readonly struct Couple(string left, string right)
    {
        public readonly string Left = left;
        public readonly string Right = right;
    }
}
