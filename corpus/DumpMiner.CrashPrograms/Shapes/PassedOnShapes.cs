// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Shapes;

/// <summary>
/// Values that one method passes on to the next. Optimized code takes a method that ends with a call off the stack, and makes a
/// loop of one that calls itself, so a dump shows what was null and often not where it came from.
/// </summary>
public sealed class PassedOnShapes : ShapeSet
{
    private static Shuttle s_made;
    private static readonly Func<Customer, Customer, string> s_turned = ((Expression<Func<Customer, Customer, string>>)((first, second) => "" + Greeted(second, first))).Compile();

    public override IReadOnlyList<CrashShape> All { get; }

    public PassedOnShapes() => All =
    [
        Null(nameof(CarriedOn), () => CarriedOn(Relay.Of(2), Relay.Of(2), new Relay()), Argument("load", "Relay.Carry").AsKey(), Field("Relay.Next")),
        Null(nameof(HandedOn), () => HandedOn(new Relay { Next = new Relay { Next = new Courier() } }, new Relay(), new Relay()), Argument("load", "Courier.Hand").AsKey(), Argument("last", "Relay.Hand"), Field("Relay.Spare")),
        Null(nameof(CriedByDelegate), () => CriedByDelegate(new LoudCrier(), null), Argument("to", "Crier.Cry").AsKey(), Argument("to", "LoudCrier.Cry"), Argument("guest")),
        Null(nameof(TurnedInSecondRun), () => TurnedInSecondRun(new Dial(), Dial.Of(2)[1], null), Argument("first", "Dial.Turn"), Argument("second", "Dial.Turn"), Argument("second").AsKey()),
        Null(nameof(WalkedToEnd), () => WalkedToEnd(new Dial { Next = new Dial() }), Field("Dial.Next").AsKey()),
        Null(nameof(TracedToLast), () => TracedToLast(Dial.Row(), new Dial { Inner = new(), Outer = new() }, Dial.Row()), Field("Dial.Next").AsKey()),
        Null(nameof(SwungOnce), () => SwungOnce(Dial.Row(), null, new Dial { Next = new() }, 0), Argument("spare").AsKey(), Argument("near", "Dial.Swing")),
        Null(nameof(DrivenByOther), () => DrivenByOther(new Gear { Next = new BigGear() }, null, 2), Field("Gear.Next").AsKey(), Argument("near", "Gear.Drive"), Argument("near", "BigGear.Drive")),
        Null(nameof(LedByInterface), () => { var guide = new Guide(); LedByInterface(guide, guide.Next); }, Argument("from", "Guide.Lead").AsKey(), Argument("from", "PassedOnShapes.LedByInterface"), Field("Guide.Next")),
        Null(nameof(LedExplicitly), () => LedExplicitly(new Scout(), new Guide()), Argument("from", "Scout.DumpMiner.CrashPrograms.Shapes.IGuide.Lead").AsKey(), Field("Guide.Next")),
        Null(nameof(PassedToAndFro), () => { Shuttle[] row = Shuttle.Row(6); PassedToAndFro(row[1], row[3], 5); }, Argument("by", "Shuttle.Return"), Field("Shuttle.Next").AsKey()),
        Null(nameof(HandedInTurn), () => HandedInTurn(new Shuttle { Next = new() }, null, 1), Argument("by", "Shuttle.Turn").AsKey(), Argument("last", "Shuttle.Turn"), Argument("last")) with { Expression = "by" },
        Null(nameof(HandedOnward), () => HandedOnward(Shuttle.Row(3)[0], new(), new(), 1), Argument("last", "Shuttle.Onward"), Field("Shuttle.Next").AsKey()),
        Null(nameof(HandedByObject), () => HandedByObject(new BigGear { Next = new BigGear() }, new Gear(), null, 1), Argument("by", "BigGear.Swap").AsKey(), Argument("last", "BigGear.Swap"), Argument("last")) with { Expression = "by" },
        Null(nameof(LappedAfterCheck), () => LappedAfterCheck(Shuttle.Row(3)[0], 1, 100), Argument("from", "PassedOnShapes.Lap").AsKey(), Field("Shuttle.Next")) with { Expression = "from" },
        Null(nameof(GreetedByMade), () => GreetedByMade(null, null), Argument("first", nameof(Greeted)).AsKey(), Argument("last")),
        Null(nameof(GreetedByLead), () => GreetedByLead(new(), null, 1), Argument("customer", "Aide.Greet").AsKey(), Field("Lead._host"), Argument("host")),
        Null(nameof(GreetedByLambda), () => GreetedByLambda(new(), null, 1), Argument("customer", nameof(Greeting)).AsKey(), Captured("host"), Argument("host")),
        Null(nameof(GreetedByAnother), () => GreetedByAnother(GreeterOf(null), null, 1), Argument("customer", nameof(Greeting)).AsKey(), Argument("host", nameof(GreeterOf)), Captured("host")),
        Null(nameof(GreetedByChosen), () => GreetedByChosen(new() { Orders = { new() } }, 1), Argument("customer", nameof(Greeting)).AsKey(), Field("Order.Customer")),
        Null(nameof(TossedBack), () => { Juggler[] ring = Juggler.Ring(); TossedBack(ring[2], ring[1], null, 2); }, Argument("to", "Juggler.Toss").Or(Argument("last", "Juggler.Toss")).AsKey(), Argument("to", "Juggler.Catch"), Captured("third"), Argument("third")),
        Null(nameof(TossedBackInside), () => { Juggler[] ring = Juggler.Ring(); TossedBackInside(ring[2], ring[1], null, 2); }, Argument("to", "Juggler.TossInside").Or(Argument("last", "Juggler.TossInside")).AsKey(), Argument("to", "Juggler.CatchInside"), Captured("third"), Argument("third")),
        Null(nameof(TossedFromCase), () => { Juggler[] ring = Juggler.Ring(); TossedFromCase(ring[2], ring[1], new(), 2); }, Argument("to", "Juggler.TossOut").Or(Field("JugglerCase.Kept")).AsKey()),
        NullArgument(nameof(PricedByBase), () => PricedByBase(PriceDictionary.Row()[1], 1), Argument("dictionary", "System.Collections.Generic.CollectionExtensions.GetValueOrDefault"), Field("PriceDictionary.Base").AsKey()),
        NullArgument(nameof(CountedByInner), () => CountedByInner(CrowdCollection.Row()[1], 1), Argument("source", "System.Linq.Enumerable.Any"), Field("CrowdCollection.Inner").AsKey()),
        NullArgument(nameof(FoundByOther), () => FoundByOther(new CodeDictionary(), CodeDictionary.Codes()[1], 1), Argument("key", "System.Collections.Generic.Dictionary<TKey, TValue>.TryGetValue"), Field("CodeDictionary.Other").AsKey()),
        NullArgument(nameof(FilledByInner), () => FilledByInner(CrowdCollection.Row()[0], 1), Argument("collection", "System.Collections.Generic.List<T>.AddRange"), Field("CrowdCollection.Inner").AsKey()),
        Null(nameof(StrapInRack), () => StrapInRack(LuggageDictionary.Row()[1], 1), Field("LuggageDictionary.Strap").AsKey()),
    ];

    // A method that ends with a call of itself by another object leaves the stack: the last run seems to have got what the first did.
    [MethodImpl(OnTheStack)]
    private static string CarriedOn(Relay first, Relay load, Relay last)
    {
        Func<int, Relay, Relay, string> carry = first.Carry;
        return "" + carry(3, load, last);
    }

    // So does one that ends with a call of what overrides it.
    [MethodImpl(OnTheStack)]
    private static string HandedOn(Relay relay, Relay load, Relay last) => "" + relay.Hand(load, last);

    // A delegate that the code makes of a method runs what the object has in its place.
    [MethodImpl(OnTheStack)]
    private static string CriedByDelegate(Crier crier, Crier guest)
    {
        Func<Crier, string> cry = crier.Cry;
        return "" + cry(guest);
    }

    // The compiler can put a second run of a method that calls itself into the code of the first, where a delegate led to that.
    [MethodImpl(OnTheStack)]
    private static string TurnedInSecondRun(Dial dial, Dial first, Dial second)
    {
        Func<int, Dial, Dial, string> turn = dial.Turn;
        return "" + turn(1, first, second);
    }

    // Two ways through the last run need what it lacks, and only the one that it does not take hands that on.
    [MethodImpl(OnTheStack)]
    private static string WalkedToEnd(Dial dial) => "" + Dial.Walk(dial, 1);

    // A method that ends with a call of itself becomes a loop: the last run and the ones before share its code.
    [MethodImpl(OnTheStack)]
    private static string TracedToLast(Dial dial, Dial near, Dial far) => "" + Dial.Trace(dial, 2, near, far);

    [MethodImpl(OnTheStack)]
    private static string SwungOnce(Dial dial, Dial spare, Dial far, int left) => "" + dial.Swing(left, spare, far);

    // The compiler puts the method there that the object is likely to have, for all but the objects of another type.
    [MethodImpl(OnTheStack)]
    private static string DrivenByOther(Gear gear, Gear spare, int left)
    {
        Gear same = gear;
        return "" + gear.Turn(left, same, spare);
    }

    // The method that runs calls itself as well, and passes something else then.
    [MethodImpl(OnTheStack)]
    private static string LedByInterface(IGuide guide, Guide from) => "" + guide.Lead(0, from);

    // The method that runs has the interface in its own name.
    [MethodImpl(OnTheStack)]
    private static string LedExplicitly(IGuide guide, Guide from) => "" + guide.Lead(0, from.Next);

    // Each of the two methods ends with a call of the other, and the compiler makes one loop of them. The code that goes back to
    // its start, with other values in the same registers, can stand right before what fails.
    [MethodImpl(OnTheStack)]
    private static string PassedToAndFro(Shuttle first, Shuttle by, int times) => "" + first.Pass(times, by, by);

    // Of a method that ends with a call of itself the compiler makes a loop, with a round of it before. What came in the register
    // of one parameter is the other one there.
    [MethodImpl(OnTheStack)]
    private static string HandedInTurn(Shuttle by, Shuttle last, int times) => "" + Shuttle.Turn(times, by, last);

    // The same with what another parameter has in a field: when it is used, that parameter is another object as well.
    [MethodImpl(OnTheStack)]
    private static string HandedOnward(Shuttle first, Shuttle by, Shuttle last, int times) => "" + first.Onward(times, by, last);

    // The same of a method that runs by the object, which the compiler has seen to be of one type always.
    [MethodImpl(OnTheStack)]
    private static string HandedByObject(Gear gear, Gear by, Gear last, int times) => "" + gear.Swap(times, by, last);

    // The loop gets its first object in the register that the parameter has, so the place of the parameter ends where the loop
    // starts. What goes back to there, with the object of the next round in that register, is far from it. The new object keeps
    // the parameter in one register from the start of the method.
    [MethodImpl(OnTheStack)]
    private static string LappedAfterCheck(Shuttle by, int size, int end) => "" + ((s_made = new Shuttle()).Size + by.Size + Lap(by, size, end));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Lap(Shuttle from, int size, int end)
    {
        do
        {
            size += from.Size;
            Count(size, 1);
            Count(size, 2);
            Count(size, 3);
            Count(size, 4);
            Count(size, 5);
            Count(size, 6);
            from = from.Next;
        }
        while (size < end);
        return size;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Count(int size, int step) => size + step;

    // The program makes the method in between as it runs, and that passes the two on in the other order. A dump does not tell its
    // code, and a minidump not even its name.
    [MethodImpl(OnTheStack)]
    private static string GreetedByMade(Customer quiet, Customer last) => "" + s_turned(quiet, last);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string Greeted(Customer first, Customer second) => first.Name + second?.Name;

    // The method that the line calls becomes a part of this one, and calls one like it with something else.
    [MethodImpl(OnTheStack)]
    private static string GreetedByLead(Customer guest, Customer host, int number)
    {
        IGreeter greeter = new Lead(host, new());
        return "" + greeter.Greet(guest, number) + number;
    }

    // The same with a lambda.
    [MethodImpl(OnTheStack)]
    private static string GreetedByLambda(Customer guest, Customer host, int number)
    {
        Func<Customer, string> greet = _ => Greeting(host);
        return "" + greet(guest) + number;
    }

    // Only the delegate itself tells that its method is a lambda, which ends with the call and leaves the stack before it.
    [MethodImpl(OnTheStack)]
    private static string GreetedByAnother(Func<Customer, string> greet, Customer guest, int number) => "" + greet(guest) + number;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Func<Customer, string> GreeterOf(Customer host) => _ => Greeting(host);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string Greeting(Customer customer) => "Hello " + customer.Level;

    // Both lambdas end with the call, and only the program that runs tells which of them it was.
    [MethodImpl(OnTheStack)]
    private static string GreetedByChosen(Customer guest, int number)
    {
        Func<Customer, string> greet = number > 1 ? static c => Greeting(c.Parent) : static c => Greeting(c.Orders[0].Customer);
        return "" + greet(guest) + number;
    }

    // The compiler puts the first run here, with what the delegate in it ran, which calls the method again: the code calls it once
    // as well, but for the second run, which got the other one.
    [MethodImpl(OnTheStack)]
    private static string TossedBack(Juggler first, Juggler second, Juggler third, int count)
    {
        Func<Juggler, string> toss = juggler => juggler.Toss(count, second, third);
        return "" + toss(first);
    }

    // The same of runs that do more after the call.
    [MethodImpl(OnTheStack)]
    private static string TossedBackInside(Juggler first, Juggler second, Juggler third, int count)
    {
        Func<Juggler, string> toss = juggler => juggler.TossInside(count, second, third);
        return "" + toss(first);
    }

    // One of .NET's own methods comes back to the program by an interface, too.
    [MethodImpl(OnTheStack)]
    private static string PricedByBase(PriceDictionary prices, int item) => "" + prices.GetValueOrDefault(item, 1);

    [MethodImpl(OnTheStack)]
    private static string CountedByInner(IEnumerable<int> crowd, int number) => "" + crowd.Any() + number;

    [MethodImpl(OnTheStack)]
    private static string FoundByOther(CodeDictionary catalog, string code, int number) => "" + catalog.GetValueOrDefault(code, number);

    [MethodImpl(OnTheStack)]
    private static string FilledByInner(CrowdCollection crowd, int number)
    {
        List<int> all = [];
        all.AddRange(crowd);
        return "" + all.Count + number;
    }

    // What the program's own method needs is as far into its object as what the caller needs of the one that it gives.
    [MethodImpl(OnTheStack)]
    private static string StrapInRack(IReadOnlyDictionary<int, Luggage> rack, int number) => "" + rack.GetValueOrDefault(number).Strap.Length;

    // What the second run got was read as far into its object as what the first one did, from an object of another type.
    [MethodImpl(OnTheStack)]
    private static string TossedFromCase(Juggler first, Juggler second, JugglerCase third, int count)
    {
        Func<Juggler, string> toss = juggler => juggler.TossOut(count, second.Next, third);
        return "" + toss(first);
    }
}

public sealed class Shuttle
{
    public int Size = 3;

    public Shuttle Next;

    public Shuttle Other;

    public string Tag = "tag";

    public string Shown => "shuttle " + Size;

    public static Shuttle[] Row(int count)
    {
        var row = new Shuttle[count];
        for (int i = count - 1; i >= 0; i--)
        {
            row[i] = new Shuttle { Next = i + 1 < count ? row[i + 1] : null, Other = new Shuttle() };
        }

        return row;
    }

    public string Pass(int left, Shuttle by, Shuttle last)
    {
        if (left > 0)
        {
            return Return(by.Next, left - 1, Next, Next);
        }

        string text = "";
        text += by.Other.ToString();
        text += last.Tag.ToUpperInvariant();
        return text;
    }

    public string Onward(int left, Shuttle by, Shuttle last)
    {
        if (left > 0)
        {
            return by.Onward(left - 1, Next, by.Next);
        }

        string text = "";
        text += last.Tag.Length;
        text += by.Other.Next.Size;
        return text;
    }

    public static string Turn(int left, Shuttle by, Shuttle last)
    {
        if (left > 0)
        {
            return Turn(left - 1, last, by);
        }

        string text = "";
        text += by.Tag.ToUpperInvariant();
        text += last.Next.Size;
        return text;
    }

    public override string ToString() => "shuttle " + Size;

    private static string Return(Shuttle from, int left, Shuttle by, Shuttle last)
    {
        if (left > 0)
        {
            return by.Next.Pass(left - 1, by, by.Next);
        }

        return "" + by.Other.Shown + from.Tag.ToUpperInvariant();
    }
}

public interface IGuide
{
    string Lead(int left, Guide from);
}

public sealed class Guide : IGuide
{
    public Guide Next;

    public string Tag = "guide";

    [MethodImpl(MethodImplOptions.NoInlining)]
    public string Lead(int left, Guide from) => left > 0 ? "" + Next.Lead(left - 1, this) : Tag + from.Tag;
}

public sealed class Scout : IGuide
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    string IGuide.Lead(int left, Guide from) => from.Tag + left;
}

public interface IGreeter
{
    string Greet(Customer customer, int number);
}

public sealed class Aide : IGreeter
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public string Greet(Customer customer, int number) => "" + customer.Level + number;
}

public sealed class Lead(Customer host, Aide aide) : IGreeter
{
    private readonly Customer _host = host;

    public string Greet(Customer customer, int number) => aide.Greet(_host, number);
}

public class Relay
{
    public Relay Next;

    public Relay Spare;

    public string Tag = "relay";

    /// <summary>A relay that leads over others to one with nothing after it.</summary>
    public static Relay Of(int count) => count == 0 ? null : new() { Next = Of(count - 1) };

    public string Carry(int steps, Relay load, Relay last)
    {
        if (steps > 0)
        {
            return load.Carry(steps - 1, Next, this);
        }

        return "" + Weigh() + load.Weigh() + last.Tag[0] + Tag.Length;
    }

    public virtual string Hand(Relay load, Relay last) => Next.Hand(last, Spare);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public virtual int Weigh() => Tag.Length;
}

public sealed class Courier : Relay
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public override string Hand(Relay load, Relay last) => "" + Weigh() + load.Tag.Length + last.Tag.Length;
}

public class Crier
{
    public Crier Spare;

    public int Left;

    public string Tag = "crier";

    public virtual string Cry(Crier to) => Left > 0 ? "" + Again(Spare) + Left : "" + to.Tag.Length;

    public string Again(Crier next)
    {
        Left--;
        return "" + Cry(next) + Left;
    }
}

public sealed class LoudCrier : Crier
{
    public override string Cry(Crier to) => "" + base.Cry(to) + Tag.Length;
}

public class Gear
{
    public Gear Next;

    public string Tag = "gear";

    public int[] Teeth = [1];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public string Turn(int left, Gear near, Gear far) => left > 0 ? Pass(Next, left - 1, this, far) : "" + Tag.ToUpperInvariant() + far.Teeth[0];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Pass(Gear first, int left, Gear near, Gear far) => left > 0 ? near.Drive(left - 1, first.Next, near) : "" + far.Tag.Trim() + far.Teeth.Length;

    public virtual string Swap(int left, Gear by, Gear last) => "" + left + by.Tag + last.Tag;

    public virtual string Drive(int left, Gear near, Gear far) => left > 0 ? near.Next.Turn(left - 1, Next, near.Next) : $"{near.Teeth[0]} {far.Tag.ToUpperInvariant()}";
}

public sealed class BigGear : Gear
{
    public override string Drive(int left, Gear near, Gear far) => base.Drive(left, near, far);

    public override string Swap(int left, Gear by, Gear last)
    {
        if (left > 0)
        {
            return Next.Swap(left - 1, last, by);
        }

        string text = "";
        text += by.Tag.ToUpperInvariant();
        text += last.Teeth.Length;
        return text;
    }
}

public sealed class Juggler
{
    public Juggler Next;

    public string Name = "juggler";

    public int[] Held = [1];

    public Func<int, Juggler, Juggler, string> Throw, ThrowInside;

    public Func<int, JugglerCase, Juggler, string> ThrowOut;

    public static Juggler[] Ring()
    {
        Juggler[] ring = [new(), new(), new()];
        for (int i = 0; i < ring.Length; i++)
        {
            ring[i].Next = ring[(i + 1) % ring.Length];
            ring[i].Throw = ring[i].Catch;
            ring[i].ThrowInside = ring[i].CatchInside;
            ring[i].ThrowOut = ring[i].CatchOut;
        }

        return ring;
    }

    public string Toss(int count, Juggler to, Juggler last)
    {
        if (count > 0)
        {
            return to.Throw(count - 1, last, this);
        }

        string text = "";
        text += Next.Name.ToUpperInvariant();
        text += to.Held[0];
        text += Next.Name[0];
        return text;
    }

    public string Catch(int count, Juggler to, Juggler last) => count > 0 ? last.Toss(count - 1, to, this) : "" + Name.Length + to.Name.ToUpperInvariant() + Held.Length;

    public string TossInside(int count, Juggler to, Juggler last) => count > 0 ? "toss " + to.ThrowInside(count - 1, last, this) : "" + Next.Name.ToUpperInvariant() + to.Held[0];

    public string TossOut(int count, Juggler to, JugglerCase from) => count > 0 ? "toss " + to.ThrowOut(count - 1, from, this) : "" + Next.Name.ToUpperInvariant() + to.Held[0];

    public string CatchOut(int count, JugglerCase from, Juggler last) => count > 0 ? "catch " + last.TossOut(count - 1, from.Kept, from) : "" + Name.Length + from.Kept.Name.ToUpperInvariant();

    public string CatchInside(int count, Juggler to, Juggler last) => count > 0 ? "catch " + last.TossInside(count - 1, to, this) : "" + Name.Length + to.Name.ToUpperInvariant();
}

public sealed class PriceDictionary : IReadOnlyDictionary<int, int>
{
    public PriceDictionary Base;

    public Dictionary<int, int> Own = [];

    public static PriceDictionary[] Row() => [new(), new()];

    public int Count => Own.Count;

    public IEnumerable<int> Keys => Own.Keys;

    public IEnumerable<int> Values => Own.Values;

    public int this[int key] => Own[key];

    public bool ContainsKey(int key) => Own.ContainsKey(key);

    public bool TryGetValue(int key, out int value)
    {
        value = Base.GetValueOrDefault(key, 2);
        return true;
    }

    public IEnumerator<KeyValuePair<int, int>> GetEnumerator() => Own.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public sealed class CodeDictionary : IReadOnlyDictionary<string, int>
{
    public Dictionary<string, int> Own = [];

    public string Other;

    public static string[] Codes() => ["first", "second"];

    public int Count => Own.Count;

    public IEnumerable<string> Keys => Own.Keys;

    public IEnumerable<int> Values => Own.Values;

    public int this[string key] => Own[key];

    public bool ContainsKey(string key) => Own.ContainsKey(key);

    public bool TryGetValue(string key, out int value) => Own.TryGetValue(Other, out value);

    public IEnumerator<KeyValuePair<string, int>> GetEnumerator() => Own.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public sealed class CrowdCollection : ICollection<int>
{
    public IEnumerable<int> Inner;

    public List<int> Added;

    public static CrowdCollection[] Row() => [new() { Added = [] }, new()];

    public bool IsReadOnly => true;

    public int Count
    {
        get
        {
            if (Added is { } added)
            {
                added.AddRange(Inner);
                return 1;
            }

            return Inner.Any() ? 1 : 0;
        }
    }

    public void Add(int item) => Count.ToString();

    public void Clear() => Inner = null;

    public bool Contains(int item) => false;

    public void CopyTo(int[] array, int arrayIndex) => array[arrayIndex] = 1;

    public bool Remove(int item) => false;

    public IEnumerator<int> GetEnumerator() => Enumerable.Empty<int>().GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public sealed class Luggage
{
    public Strap Strap = new();
}

public sealed class LuggageDictionary : IReadOnlyDictionary<int, Luggage>
{
    public Strap Strap;

    public Dictionary<int, Luggage> Own = [];

    public Luggage Last = new();

    public static LuggageDictionary[] Row() => [new() { Strap = new() }, new()];

    public int Count => Own.Count;

    public IEnumerable<int> Keys => Own.Keys;

    public IEnumerable<Luggage> Values => Own.Values;

    public Luggage this[int key] => Own[key];

    public bool ContainsKey(int key) => Own.ContainsKey(key);

    public bool TryGetValue(int key, out Luggage value)
    {
        value = Last;
        return Strap.Length < key;
    }

    public IEnumerator<KeyValuePair<int, Luggage>> GetEnumerator() => Own.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public sealed class Strap
{
    public int Length;
}

public sealed class JugglerCase
{
    public Juggler Kept;
}
