// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Text;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Shapes;

/// <summary>
/// Values that are missing next to others that are used the same way, or that the framework uses for the same statement: the
/// compiler joins their code, and only one of them was null.
/// </summary>
public sealed class MixedShapes : ShapeSet
{
    public override IReadOnlyList<CrashShape> All { get; }

    public MixedShapes() => All =
    [
        NoValue(nameof(ThirdOfThreeValues), () => ThirdOfThreeValues(new Terms { First = 1, Second = 2 }), Field("Terms.Third").AsKey()),
        NoValue(nameof(ValueAfterCheckedOne), () => ValueAfterCheckedOne(new Terms { First = 1 }, 3), Field("Terms.Third").AsKey()),
        Null(nameof(LengthAsText), () => LengthAsText(new Pen()), Field("Pen.Maker").AsKey()),
        Null(nameof(TextAfterNumbers), () => TextAfterNumbers(new Pen { Ink = 5 }, 7), Field("Pen.Maker").AsKey()),
        Null(nameof(FieldOfPicked), () => FieldOfPicked(new Pen(), 1), Return("MixedShapes.Picked").Or(Field("Pen.Spare")).AsKey()),
        Null(nameof(OwnTextOfField), () => OwnTextOfField(new Drawer()), Field("Drawer.Pen").AsKey()),
        Null(nameof(ItselfOfItem), () => ItselfOfItem(new Dictionary<string, Pen> { ["a"] = null }), Return("System.Collections.Generic.Dictionary<TKey, TValue>.get_Item").AsKey()),
        Null(nameof(ItselfOfField), () => ItselfOfField(new Drawer()), Field("Drawer.Pen").AsKey()),
        Null(nameof(FoundAsType), () => FoundAsType(new Shelf(), "none"), Return("Shelf.Find").Or(Cast("T")).AsKey()),
        Null(nameof(FoundAsTypeNextToText), () => FoundAsTypeNextToText(new Shelf(), new Pen(), "none"), Return("Shelf.Find").Or(Cast("T")).AsKey()),
        Null(nameof(OfDelegateNextToMethod), () => OfDelegateNextToMethod(new Shelf(), "none"), Return("System.Func<T, TResult>.Invoke").Or(Return("Shelf.<>c.<.ctor>b__5_0")).AsKey()),
        Null(nameof(OfInterfaceAsNumber), () => OfInterfaceAsNumber(new Rack(), "none"), Return("IRack<T>.Take").Or(Return("Rack.Take")).AsKey()),
        Null(nameof(OfInterfaceNextToDelegate), () => OfInterfaceNextToDelegate(new Rack(), static n => n + " pens ", "none"), Return("IRack<T>.Take").Or(Return("Rack.Take")).AsKey()),
        Null(nameof(AfterCheckedText), () => AfterCheckedText(new Drawer { Label = "top" }), Field("Drawer.Pen").AsKey()),
        Null(nameof(OfListAfterNumber), () => OfListAfterNumber(new Chest(), null, "none", 1), Local("best"), Field("Chest.Best").AsKey()),
        Null(nameof(AfterFailedCheck), () => AfterFailedCheck(new Drawer { Pen = new Pen() }, new Shelf(), "none"), Local("pen").Or(Return("Shelf.Find").Or(Cast("T"))).AsKey()),
        Null(nameof(InFinallyAfterFailedCheck), () => InFinallyAfterFailedCheck(new Drawer { Pen = new Pen() }, null), Argument("pen").AsKey()),
        Null(nameof(ReturnedAfterCatch), () => ReturnedAfterCatch(new Pen()), Return("MixedShapes.SpareOf").Or(Field("Pen.Spare")).AsKey()),
    ];

    // The compiler keeps one of the calls that throw when a value is missing, for all three.
    [MethodImpl(OnTheStack)]
    private static string ThirdOfThreeValues(Terms terms) => $"{terms.First.Value}, {terms.Second.Value}, {terms.Third.Value}";

    [MethodImpl(OnTheStack)]
    private static int ValueAfterCheckedOne(Terms terms, int times)
    {
        int sum = terms.Second is { } second ? second * times : terms.First.Value;
        return sum + terms.Third.Value;
    }

    // A number is written with the culture's own texts, which have a length as well.
    [MethodImpl(OnTheStack)]
    private static string LengthAsText(Pen pen) => "" + pen.Maker.Length;

    [MethodImpl(OnTheStack)]
    private static string TextAfterNumbers(Pen pen, int number) => "" + pen.Ink + number + pen.Maker.Trim();

    [MethodImpl(OnTheStack)]
    private static string FieldOfPicked(Pen pen, int which) => "" + which + Picked(pen, which).Maker;

    private static Pen Picked(Pen pen, int which) => which == 0 ? pen : pen.Spare;

    // Its class has no text of its own.
    [MethodImpl(OnTheStack)]
    private static string OwnTextOfField(Drawer drawer)
    {
        var text = new StringBuilder();
        text.Append(drawer.Pen.ToString());
        return text.ToString();
    }

    [MethodImpl(OnTheStack)]
    private static int ItselfOfItem(Dictionary<string, Pen> pens) => pens["a"].Itself().Ink;

    [MethodImpl(OnTheStack)]
    private static int ItselfOfField(Drawer drawer) => drawer.Pen.Itself().Itself().Ink;

    [MethodImpl(OnTheStack)]
    private static string FoundAsType(Shelf shelf, string name) => "" + shelf.Find<Pen>(name).Ink;

    [MethodImpl(OnTheStack)]
    private static string FoundAsTypeNextToText(Shelf shelf, object any, string name) => any.ToString() + shelf.Find<Pen>(name).Maker + shelf.Known(name).Ink;

    [MethodImpl(OnTheStack)]
    private static string OfDelegateNextToMethod(Shelf shelf, string name) => "" + shelf.Known(name).Ink + shelf.Make(name).Ink;

    [MethodImpl(OnTheStack)]
    private static string OfInterfaceAsNumber(IRack<Pen> rack, string name) => "" + rack.Take(name).Ink;

    [MethodImpl(OnTheStack)]
    private static string OfInterfaceNextToDelegate(IRack<Pen> rack, Func<int, string> show, string name) => "" + rack.Take(name).Ink + show(1).Trim();

    [MethodImpl(OnTheStack)]
    private static string AfterCheckedText(Drawer drawer)
    {
        string label = drawer.Label;
        if (label == null)
        {
            return "";
        }

        return label + drawer.Pen.Maker + label.Length;
    }

    // The framework keeps the texts of small numbers in an array as well.
    [MethodImpl(OnTheStack)]
    private static string OfListAfterNumber(Chest chest, Pen extra, string id, int at)
    {
        Pen first = chest.First;
        if (first != null)
        {
            chest.Total += first.Ink.ToString().Length;
        }

        Pen spare = chest.Spare();
        Pen best = chest.Best[at];
        string text;
        try
        {
            text = "" + best.Maker + (extra == null ? "none" : extra.Maker.Length + "") + (spare != null ? spare.Maker + "" : id);
        }
        finally
        {
            chest.Total++;
        }

        return text;
    }

    // Only an exception leads past the check with the null.
    [MethodImpl(OnTheStack)]
    private static int AfterFailedCheck(Drawer drawer, Shelf shelf, string name)
    {
        Pen pen = shelf.Find<Pen>(name);
        try
        {
            Refuse(pen);
            if (pen == null)
            {
                return 0;
            }
        }
        catch (ArgumentException)
        {
            drawer.Label = "refused";
        }

        return pen.Ink + drawer.Pen.Ink;
    }

    [MethodImpl(OnTheStack)]
    private static int InFinallyAfterFailedCheck(Drawer drawer, Pen pen)
    {
        int ink = 0;
        try
        {
            try
            {
                Refuse(pen);
                if (pen == null)
                {
                    return 0;
                }
            }
            finally
            {
                ink = pen.Ink + drawer.Pen.Ink;
            }
        }
        catch (ArgumentException)
        {
            ink++;
        }

        return ink;
    }

    [MethodImpl(OnTheStack)]
    private static string ReturnedAfterCatch(Pen pen) => "" + SpareOf(pen).Maker;

    private static Pen SpareOf(Pen pen)
    {
        try
        {
            Fail(pen);
            return pen;
        }
        catch (ArgumentException)
        {
            pen.Ink++;
        }

        return pen.Spare;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Refuse(Pen pen)
    {
        if (pen == null)
        {
            throw new ArgumentException("There is no pen.");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Fail(Pen pen) => throw new ArgumentException($"A pen with {pen.Ink} drops.");
}

public sealed class Terms
{
    public int? First { get; init; }

    public int? Second { get; init; }

    public int? Third { get; init; }
}

public sealed class Pen
{
    public string Maker;
    public int Ink;
    public Pen Spare;

    public Pen Itself() => this;
}

public sealed class Drawer
{
    public string Label;
    public Pen Pen;
}

public sealed class Chest
{
    private readonly Pen _spare = new();

    public readonly Pen[] Best = [null, null];

    public int Total;

    public Pen First { get; } = new() { Ink = 3 };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Pen Spare() => _spare;
}

public sealed class Shelf
{
    private readonly Dictionary<string, object> _things = new() { ["pen"] = new Pen { Ink = 3 } };

    public readonly Func<string, Pen> Make = static name => name.Length > 9 ? new Pen() : null;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Pen Known(string name) => (Pen)_things[name == null ? "" : "pen"];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public T Find<T>(string name)
        where T : class => _things.GetValueOrDefault(name) as T;
}

public interface IRack<out T>
{
    T Take(string name);
}

public sealed class Rack : IRack<Pen>
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public Pen Take(string name) => name.Length > 9 ? new Pen() : null;
}
