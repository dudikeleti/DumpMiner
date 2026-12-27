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
    private static string s_text;
    private static int s_total;

    public override IReadOnlyList<CrashShape> All { get; }

    public MixedShapes() => All =
    [
        NoValue(nameof(ThirdOfThreeValues), () => ThirdOfThreeValues(new Terms { First = 1, Second = 2 }), Field("Terms.Third").AsKey()),
        NoValue(nameof(ValueAfterCheckedOne), () => ValueAfterCheckedOne(new Terms { First = 1 }, 3), Field("Terms.Third").AsKey()),
        NoValue(nameof(ValueBeforeCheckedOne), () => ValueBeforeCheckedOne(new Terms { First = 1 }, 3), Local("third"), Field("Terms.Third").AsKey()),
        NoValue(nameof(SecondOfTwoValues), () => SecondOfTwoValues(new Terms { First = 1 }), Field("Terms.Third").AsKey()),
        NoValue(nameof(SecondOfTwoDates), () => SecondOfTwoDates(new Loan { Until = null }, 3), Field("Loan.Until").AsKey()),
        NoValue(nameof(RateAfterDate), () => RateAfterDate(new Loan { Rate = null }, 3), Local("rate"), Field("Loan.Rate").AsKey()),
        NoValue(nameof(RateAfterFee), () => RateAfterFee(new Loan { Rate = null }), Field("Loan.Rate").AsKey()),
        NoValue(nameof(RateAfterLevel), () => RateAfterLevel(new Loan { Rate = null }), Field("Loan.Rate").AsKey()),
        NoValue(nameof(ReturnedAfterOther), () => ReturnedAfterOther(new Loan { Payments = null }, 1), Return("Loan.Paid").Or(Field("Loan.Payments")).AsKey()),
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
        Null(nameof(OfListAfterNumber), () => OfListAfterNumber(new Chest(), null, "none", 1), Local("best"), Element("Chest.Best[1]").AsKey()),
        Null(nameof(OfArrayInList), () => OfArrayInList(Rows(), new Customer { Parent = new Customer { Name = "a" } }, Order.Sample(), "a"), Element("Node.Nodes[1]").AsKey()),
        Null(nameof(SoughtBeforeLoop), () => SoughtBeforeLoop(new Shelf(), new Pen(), "none"), Local("pen"), Return("Shelf.Seek").AsKey()),
        NullArgument(nameof(CapturedNextToNumber), () => CapturedNextToNumber(new Pen { Ink = 5 }), Argument("s", "System.Text.Encoding.GetBytes").Or(Argument("s", "System.Text.UTF8Encoding.GetBytes")), Captured("maker").AsKey(), Local("maker"), Field("Pen.Maker")),
        NullArgument(nameof(UriAfterNumber), () => UriAfterNumber(new Pen { Ink = 5 }), Argument("uriString", "System.Uri..ctor"), Field("Pen.Maker").AsKey()),
        Null(nameof(ReturnedAfterCheck), () => ReturnedAfterCheck(new Drawer(), null, new Pen { Maker = "a" }), Return("Drawer.Kept").Or(Field("Drawer._kept")).AsKey()),
        Null(nameof(AfterFailedCheck), () => AfterFailedCheck(new Drawer { Pen = new Pen() }, new Shelf(), "none"), Local("pen").Or(Return("Shelf.Find").Or(Cast("T"))).AsKey()),
        Null(nameof(InFinallyAfterFailedCheck), () => InFinallyAfterFailedCheck(new Drawer { Pen = new Pen() }, null), Argument("pen").AsKey()),
        Null(nameof(FoundNextToSameKind), () => FoundNextToSameKind(new Cabinet<Stamp>(), "none", 3), Return("Cabinet<T>.Best").AsKey()),
        Null(nameof(AfterThrow), () => AfterThrow(new Pen { Spare = new Pen { Maker = "a" } }, new Pen(), "none", 1), Field("Pen.Spare").AsKey()) with { Expression = "second.Spare" },
        Null(nameof(InMovedThrow), () => InMovedThrow(new Pen { Spare = new Pen { Maker = "a" } }, new Pen(), "none", 1), Field("Pen.Spare").AsKey()) with { Expression = "second.Spare" },
        Null(nameof(BeforeTestedNumber), () => BeforeTestedNumber(new Pen { Spare = new Pen { Maker = "a" } }, new Pen(), "none", 1), Field("Pen.Spare").AsKey()) with { Expression = "second.Spare" },
        Null(nameof(InBodyLikeTest), () => InBodyLikeTest(Desk.With(note: null), new Desk()), Argument("text", nameof(LengthOf)).AsKey(), Field("Desk.Note")),
        Null(nameof(BeforeLineLikeBody), () => BeforeLineLikeBody(Desk.With(note: null), new Desk()), Argument("text", nameof(LengthOf)).AsKey(), Field("Desk.Note")),
        Null(nameof(KeptForNextLine), () => KeptForNextLine(Desk.With(note: null), new Desk(), 1), Argument("text", nameof(LengthOf)).AsKey(), Field("Desk.Note")),
        Null(nameof(OfItemInBody), () => OfItemInBody(Desk.With(note: null)), Field("Desk.Note").AsKey()),
        Null(nameof(FirstOfTwoAlike), () => FirstOfTwoAlike(Desk.With(pen: null), new Desk()), Field("Desk.Pen").AsKey()),
        Null(nameof(OwnCallInBody), () => OwnCallInBody(Desk.With(pen: null)), Field("Desk.Pen").AsKey()),
        Null(nameof(ReturnedAfterCatch), () => ReturnedAfterCatch(new Pen()), Return("MixedShapes.SpareOf").Or(Field("Pen.Spare")).AsKey()),
    ];

    // The map tells of the first code of each statement. The body's first does nothing that is not done again, so that the map
    // has nothing of the body, whose code then looks like a part of the loop's test.
    [MethodImpl(OnTheStack)]
    private static string InBodyLikeTest(Desk desk, Desk other)
    {
        int total = 0;
        for (int i = 0; i < LengthOf(other.Owner); i++)
        {
            total += LengthOf(desk.Row[1].Note);
        }

        return "" + total;
    }

    // The last line that calls becomes a part of the one that returns, so that the only such call seen in the loop's test is the body's.
    [MethodImpl(OnTheStack)]
    private static string BeforeLineLikeBody(Desk desk, Desk other)
    {
        int total = 0;
        for (int i = 0; i < CheckedLength(other.Itself.Owner); i++)
        {
            total += LengthOf(desk.Row[1].Note);
        }

        total += LengthOf(other.Itself.Itself.Place);
        return "" + total;
    }

    // The call becomes a part of the line after it, which has none itself.
    [MethodImpl(OnTheStack)]
    private static string KeptForNextLine(Desk desk, Desk other, int at)
    {
        int total = 0;
        string text = "";
        int length = LengthOf(desk.List[at].List[at].Note);
        total += length;
        int count = 0;
        do
        {
            text = text + total + LengthOf(other.Owner);
            count += 9;
        }
        while (count < LengthOf(other.Place));

        return text;
    }

    // The length of a text is as far into it as that of a list's array, which the loop reads.
    [MethodImpl(OnTheStack)]
    private static string OfItemInBody(Desk desk)
    {
        string text = "";
        foreach (Desk item in desk.List)
        {
            text += item.Row[1].Note.Length;
        }

        return text;
    }

    // The code calls the same method of both, and in a small dump nothing else tells which.
    [MethodImpl(OnTheStack)]
    private static string FirstOfTwoAlike(Desk desk, Desk other)
    {
        int total = 0;
        try
        {
            total += desk.Itself.Pen.Drops();
            total += other.List[1].Spare.Drops();
        }
        finally
        {
            s_total++;
        }

        total += desk.Itself.Spare.Drops();
        return "" + total;
    }

    [MethodImpl(OnTheStack)]
    private static string OwnCallInBody(Desk desk)
    {
        int total = 0;
        for (int i = 0; i < desk.Itself.Spare.Drops(); i++)
        {
            total += desk.Pen.Drops();
        }

        return "" + total;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int LengthOf(string text) => text.Length;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int CheckedLength(string text) => (text ?? throw new ArgumentNullException(nameof(text))).Length;

    // The compiler keeps one of the calls that throw when a value is missing, for all three.
    [MethodImpl(OnTheStack)]
    private static string ThirdOfThreeValues(Terms terms) => $"{terms.First.Value}, {terms.Second.Value}, {terms.Third.Value}";

    [MethodImpl(OnTheStack)]
    private static int ValueAfterCheckedOne(Terms terms, int times)
    {
        int sum = terms.Second is { } second ? second * times : terms.First.Value;
        return sum + terms.Third.Value;
    }

    // The compiler joins the calls that throw before it finds that the second one is never reached.
    [MethodImpl(OnTheStack)]
    private static string ValueBeforeCheckedOne(Terms terms, int times)
    {
        if (terms.First == null)
        {
            return "no";
        }

        int? third = terms.Third;
        int next = third.Value + 1;
        int product = terms.First.Value * times;
        return "" + next + product;
    }

    // The compiler of C# keeps both values in one local variable, one after the other.
    [MethodImpl(OnTheStack)]
    private static string SecondOfTwoValues(Terms terms) => "" + terms.First.Value + terms.Third.Value;

    [MethodImpl(OnTheStack)]
    private static string SecondOfTwoDates(Loan loan, int days)
    {
        for (int i = 0; i < 2; i++)
        {
            s_text = "" + loan.Due().Value.Day + loan.Since.Value.AddDays(days) + loan.Until.Value.AddDays(days) + ((DateTime)loan.Since).Month;
        }

        return s_text;
    }

    // The framework has long methods for the text of a date.
    [MethodImpl(OnTheStack)]
    private static string RateAfterDate(Loan loan, int days)
    {
        decimal? rate = loan.Rate;
        for (int i = 0; i < 2; i++)
        {
            s_text = "" + (loan.Asked().Value * 2m) + loan.Since.Value.AddDays(days) + Math.Round(rate.Value);
        }

        return s_text;
    }

    [MethodImpl(OnTheStack)]
    private static string RateAfterFee(Loan loan) => string.Concat(loan.Reader.CompareTo("b") + "", loan.Fee.Value + "", Math.Round(loan.Rate.Value) + "");

    [MethodImpl(OnTheStack)]
    private static string RateAfterLevel(Loan loan) => "" + (loan.Fee.Value * 2m) + Math.Round(loan.Asked().Value) + loan.Reader.Length + (loan.Rate.Value * 2m);

    [MethodImpl(OnTheStack)]
    private static string ReturnedAfterOther(Loan loan, int number) =>
        string.Concat(loan.Reader[number] + "", Math.Max(loan.Renewals.Value, number) + "", loan.Paid().Value.ToString() + "", loan.Reader + "");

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

    // The compiler puts the lambda into the method: the only call there passes a number, and the one in the lambda what it captured.
    [MethodImpl(OnTheStack)]
    private static string CapturedNextToNumber(Pen pen)
    {
        string maker = pen.Maker;
        Func<int, string> show = ink => ink + "" + Encoding.UTF8.GetBytes(maker).Length;
        return show(7) + pen.Ink;
    }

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

    [MethodImpl(OnTheStack)]
    private static string OfArrayInList(Node rows, Customer customer, Order order, string name) =>
        $"{rows.Map[name].List[1].Nodes[1].Plain()} {customer.Parent.Name} {order.Lines[1].Note}";

    private static Node Rows()
    {
        var row = new Node { Nodes = [new Node(), null] };
        return new Node { Map = { ["a"] = new Node { List = [row, row] } } };
    }

    // Optimized code reads what each round needs of the pen before the loop.
    [MethodImpl(OnTheStack)]
    private static string SoughtBeforeLoop(Shelf shelf, object any, string name)
    {
        Pen pen = shelf.Seek<Pen>(name);
        for (int i = 0; i < 2; i++)
        {
            s_text = "" + pen.ToString() + any;
        }

        return s_text;
    }

    // The constructor has fields of its own that are still null when it refuses the text.
    [MethodImpl(OnTheStack)]
    private static string UriAfterNumber(Pen pen) => $"{pen.Ink}: {new Uri(pen.Maker)}";

    // The runtime's map gives the first machine code of the last statement to the one in the if, where another null is needed.
    [MethodImpl(OnTheStack)]
    private static string ReturnedAfterCheck(Drawer drawer, Pen first, Pen last)
    {
        if (drawer.Pen != null)
        {
            s_total += drawer.Pen.Refills.ToString().Length;
        }

        return "" + drawer.Kept().Ink + (first == null ? "none" : first.Maker.Length + "") + (last == null ? "none" : last.Maker.Length + "") + (first ?? last ?? new Pen()).Ink;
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

    // The machine code of the throw is at the end of the method when it is optimized, and the last line then follows the test.
    [MethodImpl(OnTheStack)]
    private static string AfterThrow(Pen first, Pen second, string id, int at)
    {
        if (first.Spare.Maker == id)
        {
            throw new ArgumentException(id);
        }

        return "" + second.Spare.Maker + (at > 2 ? "none" : id);
    }

    // The throw is in the middle of a statement, and its machine code after that of the last line.
    [MethodImpl(OnTheStack)]
    private static string InMovedThrow(Pen first, Pen second, string id, int at)
    {
        string text = string.Concat(id, at > 2 ? "none" : throw new ArgumentException(second.Spare.Maker));
        return text + first.Spare.Maker;
    }

    // The runtime's map gives only the test of the number to the last line, and what runs before it to the line above.
    [MethodImpl(OnTheStack)]
    private static string BeforeTestedNumber(Pen first, Pen second, string id, int at)
    {
        string text = first.Spare.Maker;
        return text + second.Spare.Maker + (at > 2 ? "none" : id);
    }

    // The null that the look-up answers with and the stamp that is always there come out of the same table.
    [MethodImpl(OnTheStack)]
    private static string FoundNextToSameKind(Cabinet<Stamp> cabinet, string name, int number) =>
        string.Concat(cabinet.Label(number).Trim() + "", cabinet.Best(name).ToString() + "", cabinet.First(number).Code + "", cabinet.First(number).ToString() + "");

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

public sealed class Loan
{
    public DateTime? Since { get; init; } = new(2024, 2, 29);

    public DateTime? Until { get; init; } = new(2024, 3, 29);

    public decimal? Fee { get; init; } = 3.5m;

    public decimal? Rate { get; init; } = 2.5m;

    public int? Payments { get; init; } = 2;

    public int? Renewals { get; init; } = 1;

    public string Reader { get; init; } = "abc";

    [MethodImpl(MethodImplOptions.NoInlining)]
    public DateTime? Due() => Until ?? Since;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public decimal? Asked() => Fee;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int? Paid() => Payments;
}

public sealed class Pen
{
    public string Maker;
    public int Ink;
    public Pen Spare;

    public int Refills { get; init; }

    public Pen Itself() => this;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Drops() => Ink;
}

public sealed class Desk
{
    public Desk()
    {
        Itself = this;
        Row = [this, this];
        List = [this, this];
    }

    public string Note { get; private init; } = "n";

    public string Owner { get; } = "o";

    public Desk Itself { get; }

    public Pen Pen { get; private init; } = new() { Ink = 3 };

    public Pen Spare { get; } = new() { Ink = 3 };

    public List<Desk> List { get; }

    public Desk[] Row { get; }

    public string Place { get; } = "p";

    public static Desk With(string note) => new() { Note = note };

    public static Desk With(Pen pen) => new() { Pen = pen };
}

public sealed class Drawer
{
    private readonly Pen _kept;

    public string Label;
    public Pen Pen;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Pen Kept() => _kept;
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

public sealed class Cabinet<T>
    where T : class, new()
{
    private readonly Dictionary<string, T> _all = new() { ["a"] = new() };

    public T Best(string name) => _all.TryGetValue(name, out T found) ? found : null;

    public T First(int number) => _all[number > 0 ? "a" : ""];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public string Label(int number) => _all.Count + " of " + number;
}

public sealed class Stamp
{
    public string Code { get; init; } = "s";

    public override string ToString() => Code;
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

    public T Seek<T>(string name)
    {
        foreach (KeyValuePair<string, object> thing in _things)
        {
            if (thing.Key == name)
            {
                return (T)thing.Value;
            }
        }

        return default;
    }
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
