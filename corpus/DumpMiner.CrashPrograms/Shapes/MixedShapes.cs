// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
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
    private static Node s_latest;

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
        Null(nameof(OfStructInListItem), () => OfStructInListItem(new Node { List = [null, new Node()] }, 1), Local("found"), Field("Big.Ref").AsKey()),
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
        Null(nameof(InLoopAfterLength), () => InLoopAfterLength(new Stall(), null, "z", 1), Field("Stall.Last").AsKey()),
        Null(nameof(ItemBeforeTestedField), () => ItemBeforeTestedField(new Stall(), 0), Local("item"), Element("Stall.Other[0]").AsKey()),
        Null(nameof(ItemBeforeTestedItem), () => ItemBeforeTestedItem(new Stall(), "z", 1), Element("Stall.List[0]").AsKey()),
        Null(nameof(ArgumentBeforeTestedField), () => ArgumentBeforeTestedField(new Stall(), null, null, "z", 1), Argument("pen").AsKey()),
        Null(nameof(CastInEachCall), () => CastInEachCall(new Bin(), new Booklet(), "z", 1), Local("item"), Return("Bin.Take").AsKey()),
        Null(nameof(TypeAskedBeforeLoop), () => TypeAskedBeforeLoop(new Shelf(), new Pen(), "none"), Local("pen"), Return("Shelf.Seek").AsKey()),
        Null(nameof(FieldAfterFirstItem), () => FieldAfterFirstItem(WithTwoOrders(), new object(), 1), Field("Address.Country").AsKey()),
        Null(nameof(FieldBeforeSecondItem), () => FieldBeforeSecondItem(WithTwoOrders(), Order.Sample()), Field("Address.Country").AsKey()),
        Null(nameof(NameOfOneObjectTwice), () => NameOfOneObjectTwice(new()), Field("Customer.Name").AsKey()),
        NullArgument(nameof(LinkOfCustomer), () => LinkOfCustomer(new()), Argument("uriString", "System.Uri..ctor"), Field("Customer.Name").AsKey()),
        NullArgument(nameof(RefusedAfterAllowed), () => RefusedAfterAllowed(new Tray<Pen>(new()), new Till()), Argument("name", "MixedShapes.Refuse"), Field("Customer.Name").AsKey()),
        NullArgument(nameof(NamedByItsStart), () => NamedByItsStart(new Pen(), new Customer(), 1), Argument("source", "MixedShapes.Joined"), Field("Customer.Name").AsKey()),
        Null(nameof(CapturedNextToItem), () => CapturedNextToItem(WithoutTitle(), WithCountry()), Captured("title"), Field("Product.Title").AsKey()),
        Null(nameof(ItemOfNewList), () => ItemOfNewList(Node.Full(), 1), Element("MixedShapes.Blank()[0]").AsKey()),
        Null(nameof(CountBeforeProduct), () => CountBeforeProduct(new(), WithoutSecondLine(), new() { Lines = [new(), new()] }, 1), Element("Order.Lines[1]").AsKey()),
        Null(nameof(CountBeforeCount), () => CountBeforeCount(new(), WithoutSecondLine(), WithoutSecondLine(), 1), Element("Order.Lines[1]").AsKey()) with { Expression = "first.Lines[1]" },
        Null(nameof(NameOfReturnedStruct), () => NameOfReturnedStruct(new() { Seat = default }, 1), Field("Seat.Guest").AsKey()),
        Null(nameof(NoteOfNewLine), () => NoteOfNewLine(new() { Customer = new() }, new(), 1), Field("Line.Note").AsKey(), Field("Customer.Name")),
        Null(nameof(FirstOfNewArray), () => FirstOfNewArray(new(), new() { Name = "s" }, new(), 1), ValueSource.Element("…[0]"), Field("Order.Customer").AsKey()),
        Null(nameof(TitleOfTaken), () => TitleOfTaken(new() { Taken = Task.FromResult<Card>(new() { Owner = new() }) }, 1), Field("Card.Title").AsKey()),
        Null(nameof(TitleOfStatic), () => { Table.Last = new() { Owner = new() }; TitleOfStatic(new(), 1); }, Field("Card.Title").AsKey()),
        Null(nameof(NameAfterStoredText), () => NameAfterStoredText(new Customer[2], new(), 1), Field("Customer.Name").AsKey()),
        Null(nameof(OwnerAfterStoredText), () => OwnerAfterStoredText(new Customer[2], new Table().Guest, 1), Argument("guest").AsKey(), Field("Table.Guest")),
        Null(nameof(LevelInBooth), () => LevelInBooth(new() { Booth = new() }, 1), Field("Seat.Guest").AsKey()),
        Null(nameof(NameAfterGrid), () => NameAfterGrid(new Customer[,] { { new() }, { new() } }, new(), 1), Field("Order.Customer").AsKey()),
        Null(nameof(NameBesideNewGrid), () => NameBesideNewGrid(1), Field("Ledger.Above").AsKey()),
        Null(nameof(GuestBeforeCapitals), () => GuestBeforeCapitals(new() { Number = 1 }, new() { Note = "n" }, 1), Field("Seat.Guest").AsKey()),
        Null(nameof(NoteBeforeLevel), () => NoteBeforeLevel(new() { Customer = new() }, new() { Orders = { Order.Sample() } }, 1), Field("Line.Note").AsKey(), Field("Customer.Name")),
        Null(nameof(KeeperPassedOn), () => KeeperPassedOn(new(), 1), Argument("keeper", "Usher.Show").Or(Field("Cabin.Keeper")).AsKey()),
        Null(nameof(QuantityInSpan), () => QuantityInSpan(new() { Customer = new() { Orders = { null } } }, Order.Sample(), 1), Return("System.Span<T>.get_Item").Or(Element("Customer.Orders[0]")).AsKey()),
        Null(nameof(CountInPassedRow), () => CountInPassedRow(4, new() { Nodes = new Node[2] }, new() { Nodes = [null, new()] }, 1), Element("Node.Nodes[1]").AsKey()) with { Expression = "first.Nodes[1]" },
        Null(nameof(LengthBySeenClass), () => LengthBySeenClass(new() { Host = new FrontHost() }, 1), Field("FrontHost.Sign").AsKey()),
        Null(nameof(CityAfterSign), () => CityAfterSign(new() { Host = new FrontHost() }, new() { City = "c" }, 1), Field("FrontHost.Sign").AsKey()),
        Null(nameof(SignTrimmedAgain), () => SignTrimmedAgain(new() { Host = new FrontHost() }, 1), Field("FrontHost.Sign").AsKey()),
        Null(nameof(SignAfterTitle), () => SignAfterTitle(new() { Host = new FrontHost(), Title = "t" }, 1), Field("FrontHost.Sign").AsKey()),
        Null(nameof(CityAfterTitle), () => CityAfterTitle(new() { Lines = [new(), new() { Product = new() }] }, new() { City = "c" }, 1), Argument("text", nameof(Trimmed)), Field("Product.Title").AsKey()),
        Null(nameof(NameNextToClerk), () => NameNextToClerk(new Clerk(), new(), new(), 1), Field("Order.Customer").AsKey()),
        Null(nameof(TitleInHelper), () => TitleInHelper(new() { Lines = [new(), new() { Product = new() }] }, 1), Argument("product", nameof(LengthOfTitle)), Field("Product.Title").AsKey()),
        Null(nameof(HatInBooking), () => HatInBooking([new(), new() { Guest = new() }], new() { Customer = new() }, 1), Local("last"), Return("MixedShapes.BookingOf"), Field("Booking.Porter").AsKey()),
        Null(nameof(NameInLocalFunction), () => Drain(NameInLocalFunction(new() { Parent = new(), Orders = { new() } }, 1)), Captured("buyer"), Local("buyer"), Field("Order.Customer").AsKey()),
        Null(nameof(CityBeforeNote), () => CityBeforeNote(new() { Customer = new() { Home = new() }, Lines = [new(), new() { Note = "n" }] }, new(), 1).GetAwaiter().GetResult(), Local("city"), Field("Address.City").AsKey()) with { HeldAtThrow = true },
        Null(nameof(LineOverAwait), () => LineOverAwait(WithoutSecondLine(), new() { Parent = new() { Home = new() { City = "c" } } }, 1).GetAwaiter().GetResult(), Local("line"), Element("Order.Lines[1]").AsKey()) with { HeldAtThrow = true },
        Null(nameof(OrderOfAwaited), () => OrderOfAwaited(new() { Orders = { new() { Customer = new() { Orders = { null } } } } }).GetAwaiter().GetResult(), Element("Customer.Orders[0]").AsKey()) with { HeldAtThrow = true },
        Null(nameof(NoteOverAwaits), () => NoteOverAwaits(WithoutNote(), Order.Sample(), 1).GetAwaiter().GetResult(), Local("note"), Field("Line.Note").AsKey()) with { HeldAtThrow = true },
        Null(nameof(Pouch<int>.NoteInCapitals), () => new Pouch<int>().NoteInCapitals(1, Order.Sample(), new() { Product = new() { Title = "p" } }), Field("Line.Note").AsKey()),
        Null(nameof(Pouch<string>.FoundInStruct), () => new Pouch<string>().FoundInStruct(1, new() { Left = new() { Prop = new() } }, new Node[1, 1], new()), Field("Big.Ref").AsKey()),
        Null(nameof(NameInSpan), () => NameInSpan(new(), new() { Customer = new() }, 1), Return("System.Span<T>.get_Item").Or(Field("Customer.Name")).AsKey()),
        Null(nameof(LevelReadVolatile), () => LevelReadVolatile(new(), new()), Local("last"), Field("Order.Customer").AsKey()),
        Null(nameof(CapturedNextToKey), () => Drain(CapturedNextToKey(new(), 1)), Captured("last"), Field("Order.Customer").AsKey()),
        Null(nameof(StepsOfGuide), () => StepsOfGuide(new(), new(), 1, new() { Host = new() }, 1.5m, 2.5, null), Field("Trip.Guide").AsKey()),
        Null(nameof(WeightInLoop), () => WeightInLoop(new Crate().Filled(), new Crate().Filled(), 1), Argument("crate", "Crate.Weigh"), Field("Crate.Lid").AsKey()),
        Null(nameof(TitleAfterYield), () => TitleAfterYield(new() { Note = "n" }).GetAwaiter().GetResult(), Local("product"), Field("Line.Product").AsKey()) with { HeldAtThrow = true },
        Null(nameof(QuantityAfterText), () => QuantityAfterText(Order.Sample(), Order.Sample(), new() { Orders = { null } }, 1).GetAwaiter().GetResult(), Local("last"), Return("MixedShapes.Later").Or(Element("Customer.Orders[0]")).AsKey()) with { HeldAtThrow = true },
        Null(nameof(LevelOfExchanged), () => LevelOfExchanged(new(), new()), Local("last"), Return("System.Threading.Interlocked.Exchange").Or(Field("Order.Customer")).AsKey()),
        Null(nameof(AddressOfNewOrOwn), () => AddressOfNewOrOwn(new() { Customer = new() }, Order.Sample(), 1), Field("Customer.Address").AsKey()),
        Null(nameof(NameNothingNeeds), () => NameNothingNeeds(Ring(), 2), Local("last"), Field("Node.Prop").AsKey()),
        Null(nameof(FieldAfterSecondItem), () => FieldAfterSecondItem(WithTwoOrders(), new object(), 1), Field("Address.Country").AsKey()),
        Null(nameof(TypeOfKeptValue), () => TypeOfKeptValue(new Notebook(), 1), Field("Pouch<T>.Kept").AsKey()),
        Null(nameof(ReturnedAfterCatch), () => ReturnedAfterCatch(new Pen()), Return("MixedShapes.SpareOf").Or(Field("Pen.Spare")).AsKey()),
        Null(nameof(SecondOrBuild), () => SecondOrBuild(new("t"), "a", "long text"), Return("Filter.Or").AsKey()) with { Expression = "filter.Or(first).Or(second)" },
        Null(nameof(FirstOrBuild), () => FirstOrBuild(new("t"), "long text", "b"), Return("Filter.Or").AsKey()) with { Expression = "filter.Or(first)" },
        Null(nameof(SecondOrBuilt), () => SecondOrBuilt(new("t"), "a", "long text"), Return("Filter.Or").AsKey()) with { Expression = "filter.Or(first).Or(second)" },
        Null(nameof(FirstOrBuilt), () => FirstOrBuilt(new("t"), "long text", "b"), Return("Filter.Or").AsKey()) with { Expression = "filter.Or(first)" },
        Null(nameof(SecondAndBuild), () => SecondAndBuild(new("t"), "a", "long text"), Return("Filter.And").AsKey()) with { Expression = "filter.And(first).And(second)" },
        Null(nameof(FirstAndBuild), () => FirstAndBuild(new("t"), "long text", "b"), Return("Filter.And").AsKey()) with { Expression = "filter.And(first)" },
        Null(nameof(SecondAndBuilt), () => SecondAndBuilt(new("t"), "a", "long text"), Return("Filter.And").AsKey()) with { Expression = "filter.And(first).And(second)" },
        Null(nameof(FirstAndBuilt), () => FirstAndBuilt(new("t"), "long text", "b"), Return("Filter.And").AsKey()) with { Expression = "filter.And(first)" },
        Null(nameof(OrBesideHelper), () => OrBesideHelper(new("t"), "a", "long text"), Return("Filter.Or").AsKey()) with { Expression = "filter.Or(second)" },
        Null(nameof(OrAfterHelper), () => OrAfterHelper(new("t"), "a", "long text"), Return("Filter.Or").AsKey()) with { Expression = "filter.Or(second)" },
        Null(nameof(OrOfWrittenText), () => OrOfWrittenText(new("t")), Return("Filter.Or").AsKey()) with { Expression = "filter.Or(first).Or(\"long text\")" },
        Null(nameof(KeptOfWrittenText), () => KeptOfWrittenText(new("t")), Return("Filter.Keep").AsKey()) with { Expression = "filter.Keep(first).Keep(\"long text\")" },
        Null(nameof(OrOfOther), () => OrOfOther(new("t"), new("u"), "a", "long text"), Return("Filter.Or").AsKey()) with { Expression = "other.Or(second)" },
        NullArgument(nameof(RequiredHere), () => RequiredHere(new("a"), "none", "b"), Argument("argument", "System.ArgumentNullException.ThrowIfNull"), Return("Filter.Or").AsKey()) with { Expression = "filter.Or(first)" },
        NullArgument(nameof(RequiredInHelper), () => RequiredInHelper(new("a"), "b", "none"), Argument("argument", "System.ArgumentNullException.ThrowIfNull"), Return("Filter.Or").AsKey()) with { Expression = "filter.Or(more)" },
        NullArgument(nameof(RequiredInLambda), () => RequiredInLambda(new("a"), "b", "none"), Argument("argument", "System.ArgumentNullException.ThrowIfNull"), Return("Filter.Or").AsKey()) with { Expression = "filter.Or(second)" },
        Null(nameof(PastFirst), () => PastFirst(new(1)), Return("Walker.Past").AsKey()) with { Expression = "walker.Past(1)" },
        Null(nameof(PastSecond), () => PastSecond(new(2)), Return("Walker.Past").AsKey()) with { Expression = "walker.Past(1).Past(2)" },
        Null(nameof(PastThird), () => PastThird(new(3)), Return("Walker.Past").AsKey()) with { Expression = "walker.Past(1).Past(2).Past(3)" },
        Null(nameof(PastAgain), () => PastAgain(new(2)), Return("Walker.Past").AsKey()) with { Expression = "walker.Other.Past(2)" },
        Null(nameof(PastForLength), () => PastForLength(new(2)), Return("Walker.Past").AsKey()) with { Expression = "walker.Reach(1).Past(2)" },
        Null(nameof(PastInLambda), () => PastInLambda(new(2)).GetAwaiter().GetResult(), Return("Walker.Past").AsKey()) with { Expression = "walker.Past(1).Past(2)" },
        Null(nameof(PastBeforeLine), () => PastBeforeLine(new(2)).GetAwaiter().GetResult(), Return("Walker.Past").AsKey()) with { Expression = "one.Past(number).Past(2)" },
        Null(nameof(TurnedFirst), () => TurnedFirst(Pair(1)), Return("Walker.Turn").AsKey()) with { Expression = "walker.Turn(1)" },
        Null(nameof(TurnedThird), () => TurnedThird(Pair(3)), Return("Walker.Turn").AsKey()) with { Expression = "walker.Turn(1).Turn(2).Turn(3)" },
        Null(nameof(MarkedInLambda), () => MarkedInLambda(new(1)), Return("Walker.Mark").AsKey()) with { Expression = "walker.Mark(1)" },
        Null(nameof(PastOfPartner), () => PastOfPartner(Pair(2)), Return("Walker.Past").AsKey()) with { Expression = "walker.Partner.Past(2)" },
        Null(nameof(PastPartnerTwice), () => PastPartnerTwice(Pair(2)), Return("Walker.Past").AsKey()) with { Expression = "walker.Partner.Past(2)" },
        Null(nameof(SentFirst), () => SentFirst(new(1)), Return("Walker.Send").AsKey()) with { Expression = "walker.Send(1)" },
        Null(nameof(SentSecond), () => SentSecond(new(2)), Return("Walker.Send").AsKey()) with { Expression = "walker.Send(1).Send(2)" },
        Null(nameof(ReachedFirst), () => ReachedFirst(new(1)), Return("Walker.Reach").AsKey()) with { Expression = "walker.Reach(1)" },
        Null(nameof(ReachedSecond), () => ReachedSecond(new(2)), Return("Walker.Reach").AsKey()) with { Expression = "walker.Reach(1).Reach(2)" },
        Null(nameof(ReachedByWord), () => ReachedByWord(new(2)), Return("Walker.Reach").AsKey()) with { Expression = "walker.Reach(\"two\")" },
        Null(nameof(ReachedInLambda), () => ReachedInLambda(new(1)), Return("Walker.Reach").AsKey()) with { Expression = "walker.Other.Reach(1)" },
        Null(nameof(LedFirst), () => LedFirst(new(1)), Argument("walker", "Walker.Led"), Return("Walker.Led").AsKey()),
        Null(nameof(LedThird), () => LedThird(new(3)), Return("Walker.Led").AsKey()) with { Expression = "Walker.Led(Walker.Led(Walker.Led(walker, 1), 2), 3)" },
        Null(nameof(AfterMovedIndex), () => AfterMovedIndex(new Node { Nodes = [new Node { Name = "a" }, new Node()] }), Local("numbers"), Field("Node.Numbers").AsKey()),
        Null(nameof(AfterMovedIndexInHelper), () => AfterMovedIndexInHelper(new Node { Nodes = [new Node { Name = "a" }, new Node()] }), Local("numbers"), Field("Node.Numbers").AsKey()),
        Null(nameof(BeforeFilled), () => BeforeFilled(new Node { Next = new Node { Name = "a" } }), Local("name"), Field("Node.Name").AsKey()),
        Null(nameof(BeforeFilledOnce), () => BeforeFilledOnce(new Node { Next = new Node { Name = "a" } }), Local("name"), Field("Node.Name").AsKey()),
        Null(nameof(BeforeMissingItem), () => BeforeMissingItem(new Node { Nodes = [new Node { Next = new Node() }, null] }), Field("Node.Name").AsKey()),
        Null(nameof(AfterTakenAway), () => AfterTakenAway(new Node { Next = new Node() }), Return("MixedShapes.Same").Or(Field("Node.Name")).AsKey()),
        Null(nameof(AfterLastUse), () => AfterLastUse(new Stock(), null, "none", 1), Argument("pen").AsKey()),
        Null(nameof(PastThenCount), () => PastThenCount(new(1)), Return("Walker.Past").AsKey()) with { Expression = "walker.Past(1)" },
        Null(nameof(CountedInLoop), () => CountedInLoop(new Node { Next = new Node(), Nodes = [new Node()] }, 1), Local("given"), Local("last"), Field("Node.Next").AsKey()),
        Null(nameof(SpunByDelegate), () => SpunByDelegate(new Dial { Next = new Dial() }, null, new Dial(), 0), Argument("spare").AsKey(), Captured("spare"), Argument("near", "Dial.Spin")),
        Null(nameof(ToldByInterface), () => ToldByInterface(new Log(), new Dial(), null, null), Argument("quiet").AsKey(), Argument("log", "MixedShapes.Told")),
        Null(nameof(ToldAndThrownAgain), () => ToldAndThrownAgain(new Log(), new Dial(), null, null), Argument("quiet").AsKey(), Argument("quiet", "MixedShapes.ToldByInterface"), Argument("log", "MixedShapes.Told")),
        Null(nameof(TakenByReference), () => TakenByReference(new Node { Next = new Node() }, new Node { Nodes = [new Node()] }), Field("Node.Numbers").AsKey()),
        NullArgument(nameof(AskedOfSecond), () => AskedOfSecond(new Node { Pair = new Pair { Right = new Node() } }), Argument("value", nameof(Sure)), Field("Node.Prop").AsKey()),
        Null(nameof(ItemBeforeStruct), () => ItemBeforeStruct(new Node { Nodes = new Node[2] }, new Big { Ref = new Node { Name = "a" } }, 1), Element("Node.Nodes[1]").AsKey()),
        NullArgument(nameof(KeptByBadge), () => KeptByBadge(new Badge { Number = 1 }, new Node()), Argument("value", "System.String.Contains"), Field("Badge.Front").AsKey()),
        NullArgument(nameof(CountedByBadge), () => CountedByBadge(new Badge { Number = 1 }, new Node()), Argument("value", "System.String.Contains"), Field("Badge.Front").AsKey()),
        NullArgument(nameof(AskedForBadge), () => AskedForBadge(null, new Badge { Number = 1 }), Argument("value", "System.String.Contains"), Field("Badge.Front").AsKey()),
        NullArgument(nameof(SearchedAfterSet), () => SearchedAfterSet(new Node { Next = new Node() }, new Node()), Argument("value", "System.String.Contains"), Field("Node.Name").AsKey()),
        Null(nameof(KeptOverAwait), () => KeptOverAwait(new Node { Next = new Node(), Nodes = [new Node { Numbers = [1] }] }).GetAwaiter().GetResult(), Field("Node.Name").AsKey()),
        Null(nameof(ReadAfterAwait), () => ReadAfterAwait(new(2), [new Stall { Last = new() }]).GetAwaiter().GetResult(), Field("Walker.Partner").AsKey()),
        Null(nameof(ReachedFromGetter), () => ReachedFromGetter(new(2) { Partner = new(2) }), Return("Walker.Reach").AsKey()) with { Expression = "walker.Ahead.Reach(\"to\").Reach(\"the\")" },
        Null(nameof(FoundAfterGetter), () => FoundAfterGetter(new(2) { Partner = new(2) }), Return("Walker.Find").AsKey()) with { Expression = "found.Find(2)" },
        Null(nameof(KeptThenSteered), () => KeptThenSteered(new(2), 1), ValueSource.Return("DumpMiner.CrashContract.Lent.Kept").AsKey()),
        Null(nameof(PickedBeforeItem), () => PickedBeforeItem(new Node { Nodes = [new() { Nodes = [new(), new()] }] }, new Tray([new(), null])), Local("picked"), Return("Tray.TryPick").AsKey()),
        Null(nameof(KeptOnStack), () => KeptOnStack([new Scale()], 1, 2, 3, 4, 5), Field("Scale.Pans").AsKey()),
        Zero(nameof(DividedBefore), () => DividedBefore(new Scale { Width = 4 }), Return("Scale.Weighed"), Field("Scale.Weight").AsKey()),
        Null(nameof(BoxedAfterAwait), () => BoxedAfterAwait(new Node { List = [new Node { List = [new(), new()] }] }).GetAwaiter().GetResult(), Field("System.ValueTuple<T1, T2>.Item1").AsKey(), Field("Node.Prop")) with { HeldAtThrow = true },
        Null(nameof(OutOfBox), () => OutOfBox(new Node { Boxed = new Booking { Number = 1 } }, new Booking { Porter = new() }), Field("Booking.Host").AsKey()),
        Null(nameof(OutOfNullableBox), () => OutOfNullableBox(new Node { Boxed = new Booking { Number = 1 } }, new Booking { Porter = new() }), Field("Booking.Host").AsKey()),
        Null(nameof(OutOfBoxInArray), () => OutOfBoxInArray(new Node { List = [new()] }, [1, new Booking { Number = 1 }], 1), Field("Booking.Host").AsKey()),
        Zero(nameof(DividedByBoxed), () => DividedByBoxed(new Node { Count = 4, Boxed = 0 }), Field("Node.Boxed").AsKey()),
        Zero(nameof(DividedByMaybe), () => DividedByMaybe(new Node { Count = 4, Maybe = 0 }), Field("Node.Maybe").AsKey()),
        Null(nameof(OfStructInList), () => OfStructInList([new Node { Name = "a" }], [new Seat { Guest = new() }, new Seat { Number = 1 }]), Field("Seat.Guest").AsKey()),
        Null(nameof(OfStructInMap), () => OfStructInMap(new() { ["a"] = new Seat { Number = 1 } }, new Node { Map = { ["a"] = new() } }), Field("Seat.Guest").AsKey()),
        Null(nameof(OfStructPicked), () => OfStructPicked([new Node { Name = "a" }], [new Seat { Number = 1 }]), Field("Seat.Guest").AsKey()),
        Null(nameof(OfStructStocked), () => OfStructStocked([new Node { Name = "a" }], [new Seat { Number = 1 }]), Field("Seat.Guest").AsKey()),
        Null(nameof(ClimbedAgain), () => ClimbedAgain(new Ladder(118), 1), Return("Ladder.Climb").AsKey()) with { Expression = "ladder.Climb(\"118\")" },
        Null(nameof(NameInLaterRun), () => NameInLaterRun(new Baton { Name = "a", Next = new() }, new Baton { Next = new() { Name = "b", Next = new() { Note = "c" } } }, 1), Field("Baton.Name").AsKey()),
        Null(nameof(BehindOneOrNull), () => BehindOneOrNull(new Quay { Berth = new() }, 1), Field("Berth.Owner").AsKey()),
        Null(nameof(BehindOneOrNew), () => BehindOneOrNew(new Quay { Berth = new() }, 1), Field("Berth.Owner").AsKey()),
        Null(nameof(TestedBeforeRead), () => TestedBeforeRead(new Node(), "none"), Local("kept"), Field("Node.Prop").AsKey()),
        Null(nameof(ChosenInCase), () => ChosenInCase(new Node { Prop = new(), Nodes = [new()] }, 1), Field("Node.Next").AsKey()),
        Null(nameof(ReachedInSecondLambda), () => ReachedInSecondLambda(new(3)), Return("Walker.Reach").AsKey()) with { Expression = "walker.Other.Reach(3)" },
        Null(nameof(ReadAfterNumberText), () => ReadAfterNumberText(new Node { Next = new Node { Count = 5 } }), Field("Node.Prop").AsKey()),
        Null(nameof(ClimbedInGetter), () => ClimbedInGetter(new Step(6), new Climb(new Step(6))), Return("Step.Up").AsKey()),
        Null(nameof(WithinNextStair), () => WithinNextStair(new Stair(2)), Argument("from", "Stair.Past"), Return("Stair.get_Item").AsKey()),
        Null(nameof(WithinGetter), () => WithinGetter(new Closet(null)), Field("Closet._latch").AsKey()),
        Null(nameof(SummedInTry), () => SummedInTry(Wreath.Closed(), 1), Field("Wreath.Lost").AsKey()),
        Null(nameof(AfterEither), () => AfterEither(new Wreath { First = new Wreath(), Third = new Wreath() }, null, 1), Argument("other").AsKey()),
        Null(nameof(AfterEitherOfField), () => AfterEitherOfField(new Wreath { First = new Wreath(), Second = new Wreath() }, 1), Field("Wreath.Lost").AsKey()),
        Null(nameof(ItemOfInlineArray), () => ItemOfInlineArray(Trio.Of(new(), new()), 2), Return("System.Span<T>.get_Item").AsKey()) with { Expression = "trio[at]" },
        Null(nameof(LastOfInlineArray), () => LastOfInlineArray(Trio.Of(new(), new())), ValueSource.Return("<PrivateImplementationDetails>.InlineArrayElementRef").AsKey()) with { Expression = "trio[2]" },
        Null(nameof(ItemOfSegment), () => ItemOfSegment(new Order { Customer = new Customer() }), Return("System.ArraySegment<T>.get_Item").AsKey(), Field("Customer.Name")),
        Null(nameof(ItemOfKeptArray), () => ItemOfKeptArray(new Node()), Element("Node.Nodes[1]").AsKey(), Field("Node.Next")),
        Null(nameof(ItemOfArrayMadeWithin), () => ItemOfArrayMadeWithin(new Order { Customer = new Customer() }), Element("Bay.Row[1]").AsKey(), Field("Customer.Name")),
        Null(nameof(GroupedByNote), () => GroupedByNote(new Customer { Orders = { new Order { Lines = [new(), null] } } }), Element("Order.Lines[1]").AsKey()),
        Null(nameof(ItemKeptInTuple), () => ItemKeptInTuple(new() { Nodes = [new(), Lost()], Pair = new() { Left = new() }, Next = new() { Map = { ["a"] = new() } } }, new() { Quantity = 3 }, 3), Return("System.Collections.Generic.Dictionary<TKey, TValue>.get_Item").Or(Field("System.ValueTuple<T1>.Item1")).AsKey()),
        Null(nameof(ItemOfPropKeptInTuple), () => ItemOfPropKeptInTuple(new() { Prop = new() { Nodes = [new(), Lost()] }, Pair = new() { Left = new() }, Next = new() { Map = { ["a"] = new() } } }, new() { Quantity = 3 }, 3), Return("System.Collections.Generic.Dictionary<TKey, TValue>.get_Item").Or(Field("System.ValueTuple<T1>.Item1")).AsKey()),
        Null(nameof(FirstInLine), () => FirstInLine(new() { Lines = [new()] }, 2), Return("System.Collections.Generic.PriorityQueue<TElement, TPriority>.Dequeue").Or(Field("System.ValueTuple<T1, T2>.Item1")).AsKey()),
        Null(nameof(SecondInLine), () => SecondInLine(new() { Lines = [new()] }, 2), Return("System.Collections.Generic.PriorityQueue<TElement, TPriority>.Dequeue").Or(Field("System.ValueTuple<T1, T2>.Item1")).AsKey()),
        Null(nameof(NameAfterStep), () => NameAfterStep(1), Field("Node.Name").AsKey()),
        Null(nameof(ItemAfterStandIn), () => ItemAfterStandIn(new Node { List = [Lost()], Map = Lost().Map }), Return("System.Collections.Generic.Dictionary<TKey, TValue>.get_Item").AsKey()) with { Expression = "node.List[0].Map[\"a\"]" },
        Null(nameof(ItemAfterReplaced), () => ItemAfterReplaced(new Node { List = [Lost()], Map = Lost().Map }), Return("System.Collections.Generic.Dictionary<TKey, TValue>.get_Item").AsKey()) with { Expression = "node.List[0].Map[\"a\"]" },
        Null(nameof(CastOfListed), () => CastOfListed(new Order { Customer = new Customer() }, 1), Return("System.Collections.Generic.IReadOnlyList<T>.get_Item").Or(ValueSource.Element("new List<T>(…)[1]")).AsKey(), Field("Customer.Name")),
        Null(nameof(CastOfListedLater), () => CastOfListedLater(new Order { Customer = new Customer() }, 1).GetAwaiter().GetResult(), Return("System.Collections.Generic.IReadOnlyList<T>.get_Item").Or(ValueSource.Element("new List<T>(…)[1]")).AsKey(), Field("Customer.Name")) with { HeldAtThrow = true },
        Null(nameof(HeldByHook), () => HeldByHook(new Hook { Next = new() }, new Hook(), 1), Field("Hook.Below").AsKey()),
    ];

    // Of two calls of one method, one on what the other returned, either can return the null. The compiler can put And and Build
    // into their callers, and never Or and Built.
    [MethodImpl(OnTheStack)]
    private static string SecondOrBuild(Filter filter, string first, string second) => "" + filter.Or(first).Or(second).Build();

    [MethodImpl(OnTheStack)]
    private static string FirstOrBuild(Filter filter, string first, string second) => "" + filter.Or(first).Or(second).Build();

    [MethodImpl(OnTheStack)]
    private static string SecondOrBuilt(Filter filter, string first, string second) => "" + filter.Or(first).Or(second).Built();

    [MethodImpl(OnTheStack)]
    private static string FirstOrBuilt(Filter filter, string first, string second) => "" + filter.Or(first).Or(second).Built();

    [MethodImpl(OnTheStack)]
    private static string SecondAndBuild(Filter filter, string first, string second) => "" + filter.And(first).And(second).Build();

    [MethodImpl(OnTheStack)]
    private static string FirstAndBuild(Filter filter, string first, string second) => "" + filter.And(first).And(second).Build();

    [MethodImpl(OnTheStack)]
    private static string SecondAndBuilt(Filter filter, string first, string second) => "" + filter.And(first).And(second).Built();

    [MethodImpl(OnTheStack)]
    private static string FirstAndBuilt(Filter filter, string first, string second) => "" + filter.And(first).And(second).Built();

    // Without the program's file nothing shows that the helper, whose code is here as well, calls the same method.
    [MethodImpl(OnTheStack)]
    private static string OrBesideHelper(Filter filter, string first, string second) => "" + filter.Or(first).Build() + Narrowed(filter, second);

    [MethodImpl(OnTheStack)]
    private static string OrAfterHelper(Filter filter, string first, string second) => "" + Narrowed(filter, second) + filter.Or(first).Build();

    private static string Narrowed(Filter filter, string second) => filter.Or(second).Build();

    // Both checks pass the same name to what throws, and the compiler keeps one of the two calls to it.
    [MethodImpl(OnTheStack)]
    private static string RequiredHere(Filter filter, string first, string second)
    {
        ArgumentNullException.ThrowIfNull(filter.Or(first), "part");
        return Required(filter, second);
    }

    // The argument has the name that the helper has for it: the compiler can put the helper's code here, and does so in some runs only.
    [MethodImpl(OnTheStack)]
    private static string RequiredInHelper(Filter filter, string first, string more)
    {
        ArgumentNullException.ThrowIfNull(filter.Or(first), "part");
        return Required(filter, more);
    }

    // The check in the lambda, which the code does not tell, calls the method that the checks before it call.
    [MethodImpl(OnTheStack)]
    private static string RequiredInLambda(Filter filter, string first, string second)
    {
        Func<Filter, string, string> check = static (filter, second) =>
        {
            ArgumentNullException.ThrowIfNull(filter.Or(second), "part");
            return second;
        };
        ArgumentNullException.ThrowIfNull(filter.Or(first), "part");
        return check(filter, second);
    }

    private static string Required(Filter filter, string more)
    {
        ArgumentNullException.ThrowIfNull(filter.Or(more), "part");
        return more;
    }

    // What tells the calls apart is the text that each got, of which a dump can have the first characters only. The calls of the
    // delegate can be in this method's code too.
    [MethodImpl(OnTheStack)]
    private static string KeptOfWrittenText(Filter filter)
    {
        string first = s_total < 0 ? null : "a";
        Func<string> built = () => "" + filter.Keep("b").Keep("c").Build();
        var text = new StringBuilder();
        text.Append(filter.Keep(first).Keep("long text").Keep("lone text").Keep("d").Build().Length);
        text.Append(built());
        return text.ToString();
    }

    [MethodImpl(OnTheStack)]
    private static string OrOfWrittenText(Filter filter)
    {
        string first = s_total < 0 ? null : "a";
        return "" + filter.Or(first).Or("long text").Or("abc").Build();
    }

    // Only the object tells the two calls apart.
    [MethodImpl(OnTheStack)]
    private static string OrOfOther(Filter filter, Filter other, string first, string second) => "" + filter.Or(first).Build() + other.Or(second).Build();

    // Each call gives back the object that it was called on, or null. The compiler puts them into the statement, where the null is
    // then one that the code itself puts there.
    [MethodImpl(OnTheStack)]
    private static string PastFirst(Walker walker) => "" + walker.Past(1).Past(2).Past(3).Steps;

    [MethodImpl(OnTheStack)]
    private static string PastSecond(Walker walker) => "" + walker.Past(1).Past(2).Past(3).Steps;

    [MethodImpl(OnTheStack)]
    private static string PastThird(Walker walker) => "" + walker.Past(1).Past(2).Past(3).Steps;

    [MethodImpl(OnTheStack)]
    private static string PastAgain(Walker walker) => "" + walker.Past(1).Steps + walker.Other.Past(2).Steps;

    // The length of the first sign is worked out where its text is made, and the map gives that to the statement of the second.
    [MethodImpl(OnTheStack)]
    private static string PastForLength(Walker walker) => "" + walker.Reach(1).Past(2).Sign.Length + walker.Reach(3).Past(4).Sign;

    // The compiler puts the code of the lambda into the method, among calls of the framework that also give null or an object.
    [MethodImpl(OnTheStack)]
    private static async Task<string> PastInLambda(Walker walker)
    {
        Func<string> sign = () => "" + walker.Past(1).Past(2).Sign;
        await Task.Yield();
        return sign() + walker.Steps;
    }

    // The lambda gets the same walker, and the compiler puts its code here: only the last line names a call of Described.
    private static async Task<string> PastBeforeLine(Walker walker)
    {
        Func<Walker, int, string> first = static (one, number) => "" + one.Past(number).Past(2).Described();
        await Task.Yield();
        string text = first(walker, 1);
        return text + walker.Past(3).Past(4).Past(5).Described();
    }

    // Each turn comes from one of the same two walkers, so that the object which the null was read from is that of two of the calls.
    [MethodImpl(OnTheStack)]
    private static string TurnedFirst(Walker walker) => "" + walker.Turn(1).Turn(2).Turn(3).Turn(4).Steps;

    [MethodImpl(OnTheStack)]
    private static string TurnedThird(Walker walker) => "" + walker.Turn(1).Turn(2).Turn(3).Turn(4).Steps;

    private static Walker Pair(int end)
    {
        Walker walker = new(end);
        walker.Partner = new(end) { Partner = walker };
        return walker;
    }

    // The second lambda is made once, by code that the map does not tell of, and so it seems to be of the statement before.
    [MethodImpl(OnTheStack)]
    private static string MarkedInLambda(Walker walker)
    {
        Func<string> first = () => "" + walker.Mark(1).Mark(2).Steps;
        Walker later = walker.Mark(3).Mark(4);
        Func<Walker, string> second = static w => "" + w.Mark(5).Mark(6).Steps;
        return "" + first() + later.Sign.Length + second(walker);
    }

    // The code has the object that the call was on, or null, and only what the call runs tells where the null is from.
    [MethodImpl(OnTheStack)]
    private static string PastOfPartner(Walker walker) => "" + walker.Partner.Past(2).Count();

    // Where the code puts the null can be far from what reads the number.
    [MethodImpl(OnTheStack)]
    private static string PastPartnerTwice(Walker walker) => "" + walker.Partner.Past(2).Past(3).Count();

    // The map gives the code of the call to the rest of the line, where nothing but the text is made.
    // Each call that the compiler puts here either makes an object, by a call of the runtime, or gives back null.
    [MethodImpl(OnTheStack)]
    private static string LedFirst(Walker walker) => "" + Walker.Led(Walker.Led(Walker.Led(walker, 1), 2), 3).Described();

    [MethodImpl(OnTheStack)]
    private static string LedThird(Walker walker) => "" + Walker.Led(Walker.Led(Walker.Led(walker, 1), 2), 3).Described();

    // The dump shows the node that the index has come to since, which has no name, and numbers that were not there before.
    [MethodImpl(OnTheStack)]
    private static string AfterMovedIndex(Node node)
    {
        int[] numbers = node.Numbers;
        node.Numbers = [1, 2];
        return node.Nodes[node.Count++].Name.Length + " of " + numbers.Length + "," + node.Count;
    }

    [MethodImpl(OnTheStack)]
    private static string AfterMovedIndexInHelper(Node node)
    {
        int[] numbers = node.Numbers;
        return NextOf(node).Name.Length + " of " + numbers.Length + "," + node.Nodes[node.Count].Name.Length;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Node NextOf(Node node)
    {
        node.Numbers = [1, 2];
        return node.Nodes[node.Count++];
    }

    // The name comes from the node before it gets one, and the next node loses its own.
    [MethodImpl(OnTheStack)]
    private static string BeforeFilled(Node node)
    {
        string name = node.Name;
        node.Name = node.Next.Name;
        node.Next.Name = null;
        return name.Length + ", " + node.Next.Name.Length;
    }

    [MethodImpl(OnTheStack)]
    private static string BeforeFilledOnce(Node node)
    {
        string name = node.Name;
        node.Name ??= node.Next.Name;
        node.Next.Name = null;
        return name.Length + ", " + node.Next.Name.Length;
    }

    // Both methods name their parameter alike, and only one of them refuses null.
    [MethodImpl(OnTheStack)]
    private static string AskedOfSecond(Node node) => "" + Known(node.Next) + Sure(node.Pair.Right.Prop).Small;

    // A minidump can have the code from the check of the index on, but not what that loaded.
    [MethodImpl(OnTheStack)]
    private static string ItemBeforeStruct(Node node, Big big, int at) => "" + node.Nodes[at].Count + big.Ref.Name.Length;

    // The method that asks has a parameter of the same name, which may be null.
    [MethodImpl(OnTheStack)]
    private static string AskedForBadge(string value, Badge badge)
    {
        int code = badge.GetHashCode();
        return value + code;
    }

    // What asks the key for its hash code has a parameter named value as well, which may be null, or be zero.
    [MethodImpl(OnTheStack)]
    private static int KeptByBadge(Badge badge, Node node)
    {
        var kept = new Dictionary<Badge, Node> { { badge, node.Next } };
        return kept.Count;
    }

    [MethodImpl(OnTheStack)]
    private static int CountedByBadge(Badge badge, Node node)
    {
        var counts = new Dictionary<Badge, int> { { badge, node.Count } };
        return counts.Count;
    }

    // The code for a negative number is behind the rest, right after a call that only throws.
    [MethodImpl(OnTheStack)]
    private static string ReadAfterNumberText(Node node)
    {
        if (node.Next != null)
        {
            s_total += node.Next.Count.ToString().Length;
        }

        return "" + node.Prop.Name;
    }

    // The getter that is in this code is longer than the code itself.
    [MethodImpl(OnTheStack)]
    private static string ClimbedInGetter(Step step, Climb climb)
    {
        string text = "";
        text += Climbed(step);
        text += climb.Height;
        return text;
    }

    private static string Climbed(Step step) => "at " + step.Up(5).Count;

    // Optimized code has these methods in it, and fails there and not on what they returned.
    [MethodImpl(OnTheStack)]
    private static string WithinNextStair(Stair stair) => "" + Stair.Past(stair["to"], 7).Number;

    [MethodImpl(OnTheStack)]
    private static string WithinGetter(Closet closet) => "" + closet.Pin.Name;

    // Nothing is left of the first statement in optimized code, and the runtime's map gives it the code up to the end of the try.
    // What throws in the indexer is behind all of that, as if the second statement started there.
    [MethodImpl(OnTheStack)]
    private static string SummedInTry(Wreath ring, int at)
    {
        int total = 0;
        string text = "";
        Note("x", ring.Row[at].First.Sum());
        try
        {
            total += ring.First.Second.Lost.Sum();
            total += ring.Third.Sum();
        }
        finally
        {
            s_total++;
        }

        total = ring.Second.First.Third.Sum() + total;
        return text + total;
    }

    // The compiler copies what comes after a condition to the end of each way through it. Nothing is left of the way itself, and the
    // runtime's map gives the copy to it, as if the way failed.
    [MethodImpl(OnTheStack)]
    private static string AfterEither(Wreath ring, Wreath other, int at)
    {
        s_text = "" + (at > 5 || ring.First.Number == 7) + other.Sum() + ring.Third.Number;
        s_text = "" + ring.Lost.Sum();
        s_text = "" + ring.Lost.Sum();
        return s_text;
    }

    [MethodImpl(OnTheStack)]
    private static string AfterEitherOfField(Wreath ring, int at)
    {
        s_total += ring.Second.Number;
        s_text = "" + (at > 5 || ring.First.Number == 7) + ring.Lost.Sum() + ring.Second.Number;
        if (ring.Row is { Count: > 3 })
        {
            s_text = "" + ring.Third.Sum();
        }

        return s_text;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Note(string text, int number) => s_text = text + number;

    // The compiler reads an array that is a struct by methods that it makes for that, whose names are not the program's.
    [MethodImpl(OnTheStack)]
    private static string ItemOfInlineArray(Trio trio, int at) => "" + trio[at - 1].Count + trio[at].Count;

    [MethodImpl(OnTheStack)]
    private static string LastOfInlineArray(Trio trio) => "" + trio[0].Count + trio[1].Count + trio[2].Count;

    // A minidump can lack what the call of the cast leads to, so that it could be any call.
    [MethodImpl(OnTheStack)]
    private static string CastOfListed(Order order, int at)
    {
        IReadOnlyList<object> row = new List<string>(["abc", order.Customer.Name]);
        return "" + ((string)row[at]).ToUpperInvariant();
    }

    private static async Task<string> CastOfListedLater(Order order, int at)
    {
        await Task.Yield();
        IReadOnlyList<object> row = new List<string>(["abc", order.Customer.Name]);
        return "" + ((string)row[at]).ToUpperInvariant();
    }

    private static int Known(Node value) => value == null ? 0 : 1;

    private static Node Sure(Node value) => value ?? throw new ArgumentNullException(nameof(value));

    [MethodImpl(OnTheStack)]
    private static string SearchedAfterSet(Node node, Node other)
    {
        node.Prop = other.Next;
        return "" + "abc".Contains(node.Name) + node.Next.Count;
    }

    // Code that the runtime suspends keeps the address of the static field, and does not work it out again.
    [MethodImpl(OnTheStack)]
    private static async Task<string> KeptOverAwait(Node node)
    {
        Node first = node.Nodes[0];
        Func<string> tell = () => "" + first.Numbers[0];
        node.Count++;
        s_latest = node.Next;
        await Task.Yield();
        s_latest = node.Next;
        return "" + tell() + s_latest.Name.Length;
    }

    // Both variables are set before the method waits and used only afterwards, when they come from where the runtime kept them.
    // A minidump does not tell how far into either object the booklet and the partner are.
    [MethodImpl(OnTheStack)]
    private static async Task<string> ReadAfterAwait(Walker walker, Stall[] stalls)
    {
        Walker first = walker;
        Stall stall = stalls[0];
        await Task.Yield();
        return first.Partner.Described() + stall.Last.Show();
    }

    // The compiler of C# calls a getter, whose field the expression has in place of the call.
    [MethodImpl(OnTheStack)]
    private static string ReachedFromGetter(Walker walker)
    {
        Func<string> tell = () => "" + walker.Ahead.Reach("to").Reach("the").Reach("near").Reach("lake").Steps;
        return tell();
    }

    // Where the dump lacks which method gave the null, it is as likely the one that gives its own object back as the getter before it.
    [MethodImpl(OnTheStack)]
    private static string FoundAfterGetter(Walker walker)
    {
        Walker found = walker.Ahead.Find(1);
        return $"{found} {found.Find(2).Sign}";
    }

    // Two methods that can each give null by themselves. Where only the code of the second is there, the null can still be from the first.
    [MethodImpl(OnTheStack)]
    private static string KeptThenSteered(Walker walker, int mark) =>
        $"{Lent.Kept(walker.Partner, mark).Steer(mark switch { 1 => 2, _ => 3 }).Sign} {walker.Steps}";

    // A method puts null in the variable when it has nothing, and hands the variable on to another, which puts there what it has.
    [MethodImpl(OnTheStack)]
    private static string PickedBeforeItem(Node node, Tray tray)
    {
        tray.TryPick(out _);
        return tray.TryPick(out Node picked) ? "" + picked.Count + string.IsNullOrEmpty(node.Nodes[0].Nodes[0].Count + "") : "none";
    }

    // The compiler knows what the delegate runs, and calls it by its address: that one passed the next method what it did, and left
    // the stack.
    [MethodImpl(OnTheStack)]
    private static string SpunByDelegate(Dial dial, Dial spare, Dial last, int left)
    {
        Func<ISpinning, string> spin = on => on.Spin(left, spare, last);
        return "" + spin(dial);
    }

    // The runtime finds the method of an interface by a stub of its own after some calls. When that is refused for null, the
    // method seems to have stopped at the next instruction, which needs another null.
    [MethodImpl(OnTheStack)]
    private static string ToldByInterface(ILog log, Dial dial, ILog quiet, Dial none)
    {
        int told = 0;
        for (int i = 0; i < 40; i++)
        {
            told += Told(log, dial);
        }

        return "" + (told + Told(quiet, none));
    }

    [MethodImpl(OnTheStack)]
    private static string ToldAndThrownAgain(ILog log, Dial dial, ILog quiet, Dial none)
    {
        try
        {
            return ToldByInterface(log, dial, quiet, none);
        }
        catch (NullReferenceException e)
        {
            ExceptionDispatchInfo.Capture(e).Throw();
            throw;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Told(ILog log, Dial dial)
    {
        log.Write("told");
        return dial.Count;
    }

    // The code has the address of the field, which it both reads and writes.
    [MethodImpl(OnTheStack)]
    private static string TakenByReference(Node node, Node next)
    {
        Node last = node.Next;
        Func<string> tell = () => "" + last.Nodes[0];
        last = next;
        node.Name = "node";
        return "" + tell() + Taken(ref node.Next, next).Numbers[0];
    }

    private static Node Taken(ref Node from, Node next)
    {
        Node taken = from;
        from = next;
        return taken;
    }

    // What is the same in all rounds of a loop is read once before them, and the map gives that to the test of the loop.
    [MethodImpl(OnTheStack)]
    private static string CountedInLoop(Node node, int end)
    {
        Node given = node.Next.Next;
        Node last = null;
        int all = 0;
        for (int i = 0; i <= end; i++)
        {
            last = given;
            all += last.Count;
        }

        return "" + node.Nodes[0].Count + last.Count + all;
    }

    // The loop needs the registers that a call keeps, so the compiler stores the scale on the stack as soon as it is set, and its
    // register goes to what the last statement reads.
    [MethodImpl(OnTheStack)]
    private static long KeptOnStack(List<Scale> scales, int first, int second, int third, int fourth, int fifth)
    {
        Scale scale = scales[0];
        for (int i = 0; i < 3; i++)
        {
            first += Next(second);
            second += Next(third);
            third += Next(fourth);
            fourth += Next(fifth);
            fifth += Next(first);
        }

        return (scale.Pans.Pans.Weight / scale.Weight) + first + second + third + fourth + fifth;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Next(int number) => number + 1;

    // The map gives the first division to the next statement, where its code comes after a call, and that one divides as well.
    [MethodImpl(OnTheStack)]
    private static string DividedBefore(Scale scale) => "" + (100L / scale.Weighed()) + (7 % scale.Width);

    // The pair is in a box, which the method keeps in a field of its own: the pair starts behind the start of that object. Code
    // that is not optimized gets the address of the pair from the runtime.
    [MethodImpl(OnTheStack)]
    private static async Task<string> BoxedAfterAwait(Node node)
    {
        await Task.Yield();
        object kept = (node.List[0].List[1].Prop, node.Count);
        return "" + ((ValueTuple<Node, int>)kept).Item1.ToString() + node.List.Count;
    }

    // The host in the box is as far from the start of the object as the porter is from that of the struct.
    [MethodImpl(OnTheStack)]
    private static string OutOfBox(Node node, Booking other) => "" + other.Porter.ToString() + ((Booking)node.Boxed).Host.ToString();

    [MethodImpl(OnTheStack)]
    private static string OutOfNullableBox(Node node, Booking other) => "" + other.Porter.ToString() + ((Booking?)node.Boxed).Value.Host.ToString();

    [MethodImpl(OnTheStack)]
    private static string OutOfBoxInArray(Node node, object[] items, int number) => "" + node.List[0].Count + ((Booking)items[number]).Host.Level;

    [MethodImpl(OnTheStack)]
    private static int DividedByBoxed(Node node) => (node.Count / (int)node.Boxed) + node.Count;

    [MethodImpl(OnTheStack)]
    private static int DividedByMaybe(Node node) => (node.Count / node.Maybe.Value) + node.Count;

    // Both lists are read by the same method, whose code is another one for a list of structs.
    [MethodImpl(OnTheStack)]
    private static string OfStructInList(List<Node> nodes, List<Seat> seats) => "" + nodes[0].Text + seats[1].Guest.ToString();

    // Both maps are read by the same method too, and a dump can lack the name of the struct that one of them holds.
    [MethodImpl(OnTheStack)]
    private static string OfStructInMap(Dictionary<string, Seat> seats, Node node) => "" + seats["a"].Guest.ToString() + node.Map["a"].Count;

    // The same of a generic method, whose own types are in question, and of a static one in a generic type.
    [MethodImpl(OnTheStack)]
    private static string OfStructPicked(Node[] nodes, Seat[] seats) => "" + LastOf(nodes).Text + LastOf(seats).Guest.ToString();

    [MethodImpl(OnTheStack)]
    private static string OfStructStocked(Node[] nodes, Seat[] seats) => "" + Stock<Node>.Last(nodes).Text + Stock<Seat>.Last(seats).Guest.ToString();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static T LastOf<T>(T[] from) => from[^1];

    // The method calls itself, and the compiler can put two of its runs here: the second one failed, for what the first one got. A
    // text that the first run would only need on its other way is missing as well.
    [MethodImpl(OnTheStack)]
    private static string NameInLaterRun(Baton baton, Baton other, int count)
    {
        Func<int, Baton, Baton, string> hand = baton.Hand;
        return "" + hand(count, other, baton);
    }

    // The two fields are as far into their objects, and the code reads both from what a method gave or null. That it read there says
    // that it did not come by the null, so the null does not tell which of the methods it was.
    [MethodImpl(OnTheStack)]
    private static string BehindOneOrNull(Quay quay, int count) => "" + quay.OrNone(count).Berth.OrNone(count).Owner.OrNone(count).Number;

    [MethodImpl(OnTheStack)]
    private static string BehindOneOrNew(Quay quay, int count) => "" + OrNew(quay, count).Berth.OrNone(count).Owner.OrNone(count).Number;

    private static T OrNew<T>(T value, int count)
        where T : class, new()
    {
        if (count > 90)
        {
            value = new();
        }

        return value;
    }

    // What the last statement starts with does nothing, so the JIT's map has no word of it, and its code seems to be of the first
    // one. That calls the same method, whose code the compiler puts here each time.
    [MethodImpl(OnTheStack)]
    private static string ClimbedAgain(Ladder ladder, int number)
    {
        Ladder first = ladder.Climb("109").Climb("113");
        if (number > 90)
        {
            return "none";
        }

        string text = "";
        text += first.Text.Length;
        text += ladder.Climb("118").Text;
        text += ladder.Climb("125").Climb("129").Text.Length;
        return text;
    }

    // Two are null, and the code tested one of them before it would have read it. It reads both as far from their start.
    [MethodImpl(OnTheStack)]
    private static string TestedBeforeRead(Node node, string other)
    {
        Node kept = node.Prop;
        return "" + (node.Next != null ? node.Next.Name + "" : other) + kept.Plain() + node.Count;
    }

    // Without a branch between the two texts, the compiler makes the test a part of the statement that has the first one. The
    // next case reads as far into an array as this one into an object.
    [MethodImpl(OnTheStack)]
    private static string ChosenInCase(Node node, int number) => number switch
    {
        0 => "" + node.Prop.Plain(),
        1 => "" + (node.Prop.Next.Flag ? "y" : "n"),
        2 => "" + (node.Nodes[0].Long * 2),
        _ => "z",
    };

    // The iterator has moved on when it runs the code for an item: by its state, the item would be the next one, which is missing.
    [MethodImpl(OnTheStack)]
    private static string BeforeMissingItem(Node node) => string.Join(",", node.Nodes.Select(item => "" + item.Next.Name.Equals(node.ToString())));

    [MethodImpl(OnTheStack)]
    private static string AfterTakenAway(Node node) => Taken(node.Next, node);

    // What the caller passed is gone from where the caller had it from.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string Taken(Node given, Node from)
    {
        from.Next = null;
        return "" + Same(given.Name).Length;
    }

    // The register of a variable that is not read any more has another object by then.
    [MethodImpl(OnTheStack)]
    private static string AfterLastUse(Stock stock, Pen pen, string sign, int at)
    {
        s_text = (stock.Lent[at] ?? new Pen()).Maker + "";
        if (stock.Sold[at] is { } sold)
        {
            s_text = "" + sold.Drops();
        }

        Pen best = stock.Best[at];
        if (best == null || best.Maker.Length + "" == "zz")
        {
            return "z";
        }

        var text = new StringBuilder();
        text.Append(stock.Lent[at]?.Ink ?? at);
        text.Append("" + stock.Sold[at]?.Maker);
        text.Append(pen.Maker);
        text.Append(best is null || best.Ink + "" == sign ? "s" : "t");
        return text.ToString();
    }

    [MethodImpl(OnTheStack)]
    private static string PastThenCount(Walker walker) => "" + walker.Past(1).Count();

    // The native code calls another method than the one that the code names, which is only a part of this one.
    [MethodImpl(OnTheStack)]
    private static string SentFirst(Walker walker) => "" + walker.Send(1).Send(2).Send(3).Steps;

    [MethodImpl(OnTheStack)]
    private static string SentSecond(Walker walker) => "" + walker.Send(1).Send(2).Send(3).Steps;

    // The compiler works out the number where its text is made, and the map gives that whole code to the text.
    [MethodImpl(OnTheStack)]
    private static string ReachedFirst(Walker walker)
    {
        Walker later = walker.Reach(7);
        return "" + walker.Reach(1).Reach(2).Count() + later.ToString() + later.Reach(3).Steps;
    }

    [MethodImpl(OnTheStack)]
    private static string ReachedSecond(Walker walker)
    {
        Walker later = walker.Reach(7);
        return "" + walker.Reach(1).Reach(2).Count() + later.ToString() + later.Reach(3).Steps;
    }

    [MethodImpl(OnTheStack)]
    private static string ReachedByWord(Walker walker)
    {
        Walker later = walker.Reach("seven");
        return "" + walker.Reach("two").Reach("one").Count() + later.ToString() + later.Reach("three").Steps;
    }

    // The compiler puts the code of the lambdas into the method. That code reads the walker by way of the new delegate.
    [MethodImpl(OnTheStack)]
    private static string ReachedInLambda(Walker walker)
    {
        Func<string> first = () => "" + walker.Other.Reach(1).Reach(2).Steps;
        Func<string> second = () => "" + walker.Other.Reach(3).Reach(4).Reach(5).Steps;
        return first() + second();
    }

    [MethodImpl(OnTheStack)]
    private static string ReachedInSecondLambda(Walker walker)
    {
        Func<string> first = () => "" + walker.Other.Reach(1).Reach(2).Steps;
        Func<string> second = () => "" + walker.Other.Reach(3).Reach(4).Reach(5).Steps;
        return first() + second();
    }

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

    // The loop reads the booklet before its first round, which looks like a part of the line above it. That line needs the length
    // of a text, which is as far into it as the title is into a booklet, but only half as long.
    [MethodImpl(OnTheStack)]
    private static string InLoopAfterLength(Stall stall, Booklet main, string name, int number)
    {
        if (stall.Spare == null || stall.Spare.Maker + "" == "zz")
        {
            return "z";
        }

        Booklet first = stall.Find("a");
        Booklet best = stall.Best();
        if (best != null)
        {
            s_total += best.Cover.Ink.ToString().Length;
        }

        for (int i = 0; i < 2; i++)
        {
            s_text = "" + stall.Last.Title + (best?.Pages ?? number) + (main != null ? main.Title + "" : name) + ("" + first?.Title);
        }

        return s_text;
    }

    // Both are null, and the map gives the code of the line that needs the item to the test of the other one.
    [MethodImpl(OnTheStack)]
    private static string ItemBeforeTestedField(Stall stall, int at)
    {
        Booklet first = stall.Row[at];
        if (first is { } found)
        {
            s_text = "" + found.Title.Length;
        }

        Booklet item = stall.Other[at];
        for (int i = 0; i < 2; i++)
        {
            s_text = "" + item.Title.Length + (stall.Main?.Title ?? "none") + stall.Open;
        }

        return s_text;
    }

    // The same with one that the code reads again after it tested it.
    [MethodImpl(OnTheStack)]
    private static string ItemBeforeTestedItem(Stall stall, string name, int number)
    {
        if (stall.Pens[number - 1] == null)
        {
            s_total++;
        }
        else
        {
            s_text = stall.Pens[number - 1].Maker + "";
        }

        Booklet last = stall.Find("a");
        try
        {
            s_text = "" + stall.List[number - 1].Title.Length + (last == null ? "none" : last.Title + "") + (stall.Pens[number - 1] != null ? stall.Pens[number - 1].Maker.Length + "" : name) + stall.Name;
        }
        finally
        {
            s_total++;
        }

        return s_text;
    }

    // And in one of the cases of a choice, where the item came with the call.
    [MethodImpl(OnTheStack)]
    private static string ArgumentBeforeTestedField(Stall stall, Pen pen, Pen best, string name, int number)
    {
        if (best is null)
        {
            name += "e";
        }

        return number switch { 7 => name, 1 => "" + pen.Maker.Length + (stall.Main != null ? stall.Main.Title + "" : name), _ => "o" };
    }

    // Two variables have the customer, and the code keeps only the one that the line uses last.
    [MethodImpl(OnTheStack)]
    private static string NameOfOneObjectTwice(Customer customer)
    {
        Customer same = customer ?? throw new ArgumentException("none");
        return "" + string.Join(",", customer.Name.Split(',')) + same.ToString().Length;
    }

    // The name is as far into a customer as the text is into the link, whose constructor passes that on under the same name.
    [MethodImpl(OnTheStack)]
    private static string LinkOfCustomer(Customer customer) => "" + new Uri(customer.Name);

    // Both are null, passed under the same name and as far into an object, but only one of the methods refuses that.
    [MethodImpl(OnTheStack)]
    private static string RefusedAfterAllowed(IRack<Pen> pens, IRack<Customer> customers)
    {
        string text = Allow(pens.Take("p").Maker) + Refuse(customers.Take("c").Name);
        return text + pens.Take("p").Ink;
    }

    private static string Allow(string name) => name ?? "none";

    private static string Refuse(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name;
    }

    // Both are null, and the first characters of the parameter's name, which can be all that a dump has of it, name the other one.
    [MethodImpl(OnTheStack)]
    private static string NamedByItsStart(Pen pen, Customer customer, int number) => "" + Joined(pen.Maker, customer.Name, number);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string Joined(string s, string source, int number)
    {
        if (number > 9)
        {
            ArgumentNullException.ThrowIfNull(s);
        }

        ArgumentNullException.ThrowIfNull(source);
        return s + source;
    }

    // The compiler puts the lambda into the method, and reads what it captured out of the delegate.
    [MethodImpl(OnTheStack)]
    private static string CapturedNextToItem(Order order, Customer customer)
    {
        string title = order.Lines[1].Product.Title;
        Func<int, string> show = number => number + "" + title.Length;
        return show(customer.Address.Country.Code.Length) + customer.Name;
    }

    // Both items are null and the framework reads them with the same code, but only one of the lists can be found again.
    [MethodImpl(OnTheStack)]
    private static string ItemOfNewList(Node node, int number) => "" + Blank(number)[0].ToString() + node.List[1].ToString();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<Pen> Blank(int number) => [.. new Pen[number]];

    // Both the line and the product are null. The compiler reads the count of the line with the statement's next part.
    [MethodImpl(OnTheStack)]
    private static string CountBeforeProduct(Customer customer, Order first, Order second, int number)
    {
        Joined(number + (customer.Name ?? "none"), number);
        return "" + first.Lines[1].Count + second.Lines[1].Product.ToString();
    }

    // The same with two counts, so that the instruction fits both.
    [MethodImpl(OnTheStack)]
    private static string CountBeforeCount(Customer customer, Order first, Order second, int number)
    {
        Joined(number + (customer.Name ?? "none"), number);
        return "" + first.Lines[1].Count + second.Lines[1].Count;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string Joined(string text, int number) => text + number;

    private static Order WithoutSecondLine() => new() { Lines = [new(), null] };

    private static Order WithoutNote() => new() { Lines = [new(), new()] };

    private static Order WithoutTitle() => new() { Lines = [new(), new() { Product = new() }] };

    private static Customer WithCountry() => new() { Name = "c", Address = new() { Street = "s", Country = new() { Code = "d" } } };

    // Registers bring back a struct of two fields. A dump without the program's code does not say which call that was, and what the
    // getter of the name returns then looks the same.
    [MethodImpl(OnTheStack)]
    private static int NameOfReturnedStruct(Table table, int number) => table.Seat.Guest.Name.Length + table.Seat.Number + number;

    // What the code stored in the new line is still in a register, so that the compiler does not load it from there.
    [MethodImpl(OnTheStack)]
    private static int NoteOfNewLine(Order order, Table table, int number) =>
        new Line { Note = order.Customer.Name, Count = number }.Note.Substring(1).Length + table.Find(number).Title.Length;

    [MethodImpl(OnTheStack)]
    private static int FirstOfNewArray(Order order, Customer spare, Table table, int number) =>
        table.Taken.Result.Owner.Level + new[] { order.Customer, spare }[0].Level + number;

    // The compiler does not read back what it has just stored in the array, nor the array from the struct or the object that has it.
    [MethodImpl(OnTheStack)]
    private static string ItemOfSegment(Order order)
    {
        var names = new ArraySegment<string>(["abc", order.Customer.Name], 1, 1);
        return "" + names[0].ToUpperInvariant();
    }

    [MethodImpl(OnTheStack)]
    private static string ItemOfKeptArray(Node node)
    {
        node.Nodes = [new Node(), node.Next];
        return "" + node.Nodes[1].Name;
    }

    // By the profile, the compiler can put the delegate into the method that groups. That passes what the delegate returned on to
    // a method, and reads a field of what that one returned.
    [MethodImpl(OnTheStack)]
    private static string GroupedByNote(Customer customer) => string.Join(",", customer.Orders.GroupBy(static order => "" + order.Lines[1].Note)) + customer.Name;

    // Here a constructor makes the array, and what fails reads the length of the text, which is where an array has its own.
    [MethodImpl(OnTheStack)]
    private static string ItemOfArrayMadeWithin(Order order)
    {
        var aisle = new Aisle { Bay = new Bay("abc", order.Customer.Name) };
        return $"{aisle.Bay.Row[1].Substring(1)}.";
    }

    private static Node Lost() => new() { Map = { ["a"] = null } };

    // The map gives the last statement the code of both, and both look the same key up, each in another node.
    [MethodImpl(OnTheStack)]
    private static string ItemKeptInTuple(Node node, Order order, int i)
    {
        s_total += ("" + i).Length;
        var kept = (1, 2, "c", 4L, 5, 6.5, 7, node.Nodes[1].Map["a"]);
        return new StringBuilder().Append(node.Pair.Left.Count).Append(order.Quantity).Append(kept.Item8.GetHashCode()).Append(node.Next.Mapped.Count).ToString();
    }

    [MethodImpl(OnTheStack)]
    private static string ItemOfPropKeptInTuple(Node node, Order order, int i)
    {
        s_total += ("" + node.Name).Length + i;
        var kept = (1, 2, "c", 4L, 5, 6.5, 7, node.Prop.Nodes[1].Map["a"]);
        return new StringBuilder().Append(node.Pair.Left.Count).Append(order.Quantity).Append(kept.Item8.GetHashCode()).Append(node.Next.Mapped.Count).ToString();
    }

    // The queue has the product in its array, and reads a field of its own for the comparer before it gives the product back.
    [MethodImpl(OnTheStack)]
    private static string FirstInLine(Order order, int count)
    {
        var line = new PriorityQueue<Product, int>();
        line.Enqueue(order.Lines[0].Product, 1);
        line.Enqueue(new(), 2);
        string text = "";
        for (int i = 0; i < count; i++)
        {
            text += "" + Math.Max(i, order.Quantity) + line.Dequeue().Stock;
        }

        return text;
    }

    [MethodImpl(OnTheStack)]
    private static string SecondInLine(Order order, int count)
    {
        var line = new PriorityQueue<Product, int>();
        line.Enqueue(new(), 1);
        line.Enqueue(order.Lines[0].Product, 2);
        string text = "";
        for (int i = 0; i < count; i++)
        {
            text += line.Dequeue().Stock;
        }

        return text;
    }

    // The iterator goes on with the next node in the variable that it was given, and its caller stored in each node which is the
    // next.
    [MethodImpl(OnTheStack)]
    private static string NameAfterStep(int i)
    {
        var nodes = new Node[4];
        for (int n = 0; n < nodes.Length; n++)
        {
            nodes[n] = new() { Name = "t" };
        }

        for (int n = 0; n < nodes.Length; n++)
        {
            nodes[n].Next = nodes[(n + 1) % nodes.Length];
        }

        nodes[2].Prop = new() { Next = nodes[0], Prop = new() };
        nodes[3].Prop = new() { Next = nodes[0] };
        var other = new Node { Prop = nodes[2], Next = nodes[i], Nodes = [nodes[0], nodes[3]] };
        string text = "";
        foreach (string name in NamesOfStepped(nodes[0], other))
        {
            text += name;
        }

        return text;
    }

    [MethodImpl(OnTheStack)]
    private static IEnumerable<string> NamesOfStepped(Node node, Node other)
    {
        Node first = other.Next;
        node = node.Next;
        yield return first.Name.Length + NameOfSecond(other.Prop) + node.Name.Trim();
    }

    private static string NameOfSecond(Node node)
    {
        node.Count++;
        return "" + node.Prop.Next.Count + node.Prop.Prop.Name.Length;
    }

    // Nothing was found, so the code went on with the node, which is there. What was null came from the same method.
    [MethodImpl(OnTheStack)]
    private static string ItemAfterStandIn(Node node)
    {
        Node found = node.Map["a"];
        return "" + (found ?? node).Short + node.List[0].Map["a"].Small + (found == null);
    }

    [MethodImpl(OnTheStack)]
    private static string ItemAfterReplaced(Node node)
    {
        Node found = node.Map["a"];
        found ??= node;
        return "" + found.Short + node.List[0].Map["a"].Small + (found == node);
    }

    // The runtime compiles a task's code for each struct. Only the one of the cards returned the value.
    [MethodImpl(OnTheStack)]
    private static string TitleOfTaken(Table table, int number)
    {
        object taken = table.Taken.Result;
        return "" + table.Reserved.Result.Guest.ToString() + ((Card)taken).Title.Substring(1) + number;
    }

    // The runtime keeps a static struct in an object of its own.
    [MethodImpl(OnTheStack)]
    private static string TitleOfStatic(Table table, int number)
    {
        if (number > 90)
        {
            return "none";
        }

        return Both(Table.Last.Title.Substring(1), "" + table.Seat.Guest.ToString() + table.Find(number).Owner.Level);
    }

    private static string Both(object first, object second) => first + "" + second;

    // A struct in an object that a getter gives back.
    [MethodImpl(OnTheStack)]
    private static string LevelInBooth(Table table, int number) => "" + table.Booth.Seat.Guest.Level + table.Find(number).Title.Length;

    // The runtime makes a method that reads an array of two dimensions. A small dump does not say which method a call went to, so
    // that a value of the array and one of a getter look the same.
    [MethodImpl(OnTheStack)]
    private static string NameAfterGrid(Customer[,] guests, Order order, int number) => "" + guests[number, 0].Level + order.Customer.Name;

    // The field is as far into its object as the lengths are into an array of two dimensions, where one of the others has its first
    // element, and nothing uses the title that is read of it.
    [MethodImpl(OnTheStack)]
    private static void NameBesideNewGrid(int number) => Headed(Ledger.Opened(), new Page[,] { { new(), new() }, { new(), new() } }, number);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string Headed(Ledger ledger, Page[,] pages, int number)
    {
        Ledger.Count(pages[number, 0].Number);
        return "" + ledger.Above.Title;
    }

    // The library's own code gives itself null, which is not what the program had.
    [MethodImpl(OnTheStack)]
    private static string GuestBeforeCapitals(Seat seat, Line line, int number)
    {
        string text = "";
        for (int i = 0; i < 2; i++)
        {
            text += "" + seat.Guest.ToString() + line.Note.ToUpperInvariant();
        }

        return text + number;
    }

    // The compiler reads what the new object got from where it was. Without the program's code nothing says that, and then the
    // list that a getter gives back seems the only one that can have what is missing.
    [MethodImpl(OnTheStack)]
    private static string NoteBeforeLevel(Order order, Customer guest, int number) =>
        "" + new Line { Note = order.Customer.Name, Count = number }.Note.Substring(1) + guest.Orders[0].Customer.Level;

    // What a method gave back is not the object that the same line makes, though both have something at the same place. The
    // compiler knows whose method the interface's is, and the line does not say it.
    [MethodImpl(OnTheStack)]
    private static string KeeperPassedOn(Table table, int number) =>
        ((IUsher)new Usher()).Show(table.Cabin(number).Keeper, Filled(new()), number);

    private static Basket Filled(Basket basket)
    {
        basket.Names.Add("n");
        return basket;
    }

    // The compiler writes the read of a span in place of the call also where it does not optimize.
    [MethodImpl(OnTheStack)]
    private static string QuantityInSpan(Order first, Order second, int number)
    {
        Span<Order> orders = new[] { Order.Sample(), first.Customer.Orders[0] };
        return "" + orders[number].Quantity + second.Lines[1].ToString();
    }

    // A method gets the address of the caller's variable, and what the address leads to is not the object that has the row.
    [MethodImpl(OnTheStack)]
    private static string CountInPassedRow(int? level, in Node first, Node second, int number) =>
        "" + second.Nodes[1].Short + first.Nodes[1].Count + (level ?? number);

    // The line does not say whose method it is. The compiler has seen that and puts it here, next to the list that the line fills.
    [MethodImpl(OnTheStack)]
    private static string LengthBySeenClass(Booth booth, int number) => "" + booth.HostOf(number).Welcome(Filled(new()), number);

    // A class that is seen each time also calls the method that the statement calls.
    [MethodImpl(OnTheStack)]
    private static string CityAfterSign(Booth booth, Address address, int number) => "" + booth.HostOf(number).Shown(number) + address.City.Trim();

    [MethodImpl(OnTheStack)]
    private static string SignTrimmedAgain(Booth booth, int number) => "" + booth.HostOf(number).Shown(number).Trim() + number;

    // The host is as far into the porch as the sign into the host, so what the porch holds there fits the sign's place as well.
    [MethodImpl(OnTheStack)]
    private static string SignAfterTitle(Porch porch, int number)
    {
        string text = "";
        text += porch.Title.Trim();
        text += porch.Host.Shown(number);
        return text + porch.Title.Trim();
    }

    // Without the program's code, only one of the two calls is seen.
    [MethodImpl(OnTheStack)]
    private static string CityAfterTitle(Order order, Address address, int number) => "" + Trimmed(order.Lines[number].Product.Title) + address.City.Trim();

    private static string Trimmed(string text) => text.Trim();

    // A reference to where the value is, which the compiler reads through in place of the call that gave it.
    [MethodImpl(OnTheStack)]
    private static string NameInSpan(Customer guest, Order order, int number)
    {
        Span<string> names = new[] { "n", guest.Name };
        return "" + order.Customer.Level + names[number].Substring(1) + order.Customer.Address.City;
    }

    // The compiler can write this read in place of the call, and it can leave the call, also where it does not optimize.
    [MethodImpl(OnTheStack)]
    private static string LevelReadVolatile(Order order, Table table)
    {
        Customer last = order.Customer;
        return "" + Volatile.Read(ref last).Name + new[] { table.Guest.Name }.Length;
    }

    // A call gets the variable's address, and the variable has what the call gave back.
    [MethodImpl(OnTheStack)]
    private static string LevelOfExchanged(Order order, Table table)
    {
        Customer last = order.Customer;
        last = Interlocked.Exchange(ref last, new());
        return "" + last.Level + table.Guest.Level;
    }

    // The compiler puts the lambda there that most calls ran. Only the delegate tells which one it was, and not where it has moved.
    private static IEnumerable<string> CapturedNextToKey(Order order, int number)
    {
        s_text = "" + order.Quantity;
        Customer last = order.Customer;
        Func<int, string> show = at => at + "" + last.ToString();
        if (number > 90)
        {
            yield return "more";
        }

        yield return Longer("" + show(number), s_text);
    }

    private static void Drain(IEnumerable<string> lines)
    {
        foreach (string _ in lines)
        {
        }
    }

    private static string Longer(string text, string other) => other.Length > 100 ? text : text + other;

    // One method gives back what every task had, and the map can give the code after the second to the statement of the first.
    private static async Task<string> QuantityAfterText(Order first, Order second, Customer guest, int number)
    {
        number = await Later(number);
        Keep("" + (await Soon(second.Customer.Name)).Substring(1) + number, number);
        Order last = await Later(guest.Orders[0]);
        return "" + last.Quantity + first.Quantity;
    }

    // Only one class of the program has the method, so that what runs there is known although the interface does not tell.
    [MethodImpl(OnTheStack)]
    private static string NameNextToClerk(IClerk clerk, Order order, Customer guest, int number) => "" + clerk.Count(guest, number) + order.Customer.Name;

    // The call gets the address of the struct on the stack of this method, and not that of its second field, which no code here writes.
    [MethodImpl(OnTheStack)]
    private static string HatInBooking(Seat[] seats, Order order, int number)
    {
        Porter last = BookingOf(number).Porter;
        string buyer = order.Customer.Name;
        return "" + seats[number].Guest.Name + buyer + order.Customer.Level + last.Hat;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Booking BookingOf(int number) => new() { Host = new(), Number = number };

    // Without the program's file nothing tells what the helper does, whose code the compiler put here.
    [MethodImpl(OnTheStack)]
    private static string TitleInHelper(Order order, int number) => ", " + LengthOfTitle(order.Lines[1].Product, number) + "x";

    private static string LengthOfTitle(Product product, int number) => "" + product.Title.Length + number;

    private static IEnumerable<string> NameInLocalFunction(Customer guest, int number)
    {
        Customer buyer = guest.Orders[0].Customer;
        yield return "" + Shown(number) + guest.Parent.Level;

        string Shown(int count) => count + "" + buyer.Name;
    }

    // After a collection the variable is in an object that has moved, and the register has where the object was.
    private static async Task<string> CityBeforeNote(Order order, Customer guest, int number)
    {
        string city = order.Customer.Home.City;
        number = await Later(number);
        return "" + guest.Level + city.Trim() + order.Lines[1].Note.Trim() + number;
    }

    // What a method keeps over an await is what it still needs, and the other variables have nothing after it.
    private static async Task<string> LineOverAwait(Order order, Customer guest, int number)
    {
        var (line, other) = (order.Lines[1], guest);
        Keep("" + other.Level, number);
        return "" + (await Later(guest.Parent.Home)).City + line.ToString();
    }

    // The trip comes on the stack, as the umbrella does. A minidump does not tell how far into the trip its guide is, nor what the
    // umbrella was: the line only comes to that one after the guide.
    [MethodImpl(OnTheStack)]
    private static string StepsOfGuide(Seat first, Seat second, int number, Trip trip, decimal price, double share, Umbrella last) =>
        "" + trip.Guide.Steps + last.Color + price + share + first.Number + second.Number + number;

    // The compiler can make a second copy of the statement after the inner loop, which the map gives to that loop.
    [MethodImpl(OnTheStack)]
    private static string WeightInLoop(Crate first, Crate second, int number)
    {
        int total = 0;
        string text = "";
        Crate one = first.Many[number];
        text = text + total + Crate.Weigh(first.Inner.Top) + "m";
        int round = 0;
        do
        {
            foreach (Crate row in second.Rows)
            {
                text = Crate.Noted(text, Crate.Weigh(row.Inner.Side) + total);
                total += Crate.Weigh(first.Inner.Inner.Back);
            }

            total += Crate.Weigh(first.Many[number].Lid) + Crate.Weigh(first.Many[number].Front);
            round += 9;
        }
        while (round < Crate.Weigh(second.Many[number].Base));

        total = Crate.Weigh(first.Last) + total;
        return text + total;
    }

    // The runtime calls the method again after the await, without its argument, which is then not what was missing.
    private static async Task<string> TitleAfterYield(Line line)
    {
        Product product = line.Product;
        await Task.Yield();
        string note = line.Note;
        return "" + product.Title + note.Replace("a", "b");
    }

    private static async Task<string> OrderOfAwaited(Customer guest)
    {
        Order last = await Later(guest.Orders[0]);
        return "" + last.Customer.Orders[0].ToString();
    }

    // What the method kept is an object of its own, and what is loaded from there was not loaded from where the line says.
    private static async Task<string> NoteOverAwaits(Order first, Order second, int number)
    {
        string note = first.Lines[1].Note;
        await Later(number).ConfigureAwait(false);
        await Task.Yield();
        await Task.Yield();
        using var open = new MemoryStream();
        return "" + Same(second.Customer).ToString() + note.Substring(1) + second.Customer.ToString() + second.Lines[1].Note + open.Length;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static T Same<T>(T value) => value;

    private static async ValueTask<T> Soon<T>(T value)
    {
        if (s_total < 0)
        {
            await Task.Yield();
        }

        return value;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Keep(string text, int number) => s_text = text + number;

    private static async Task<T> Later<T>(T value)
    {
        await Task.Yield();
        return value;
    }

    // The code before the statement ends in a call that stores the text. The method came around it, with a register that has null
    // where that call gets the place to store at, so that the call looks refused.
    [MethodImpl(OnTheStack)]
    private static int NameAfterStoredText(Customer[] guests, Customer guest, int number)
    {
        Customer first = guests[number];
        if (first == null)
        {
            s_total++;
        }
        else
        {
            s_text = first.Level + "";
        }

        return guest.Name.Length + number;
    }

    [MethodImpl(OnTheStack)]
    private static int OwnerAfterStoredText(Customer[] guests, Customer guest, int number)
    {
        Customer first = guests[number];
        if (first == null)
        {
            s_total++;
        }
        else
        {
            s_text = first.Level + "";
        }

        return guest.Name.Length + number;
    }

    // The compiler puts the new customer on the stack, because nothing keeps it.
    [MethodImpl(OnTheStack)]
    private static int AddressOfNewOrOwn(Order first, Order second, int number) =>
        (first.Customer ?? new Customer()).Address.Street.Length + (second.Lines[1]?.Note ?? second.Lines[1].Product.Title).Length + number;

    // A byte is never below zero, so that the compiler has no use for the name, and reads only as much of it as tells that there
    // is an object.
    [MethodImpl(OnTheStack)]
    private static string NameNothingNeeds(Node node, int number)
    {
        for (int i = 0; i < number; i++)
        {
            s_text = "" + node.Small;
        }

        Node last = node.Pair.Left.List[1].Prop.Prop;
        if (node.Small >= 0 | last.Self().Name == null)
        {
            return node.Title();
        }

        return "";
    }

    private static Node Ring() => new() { Name = "n", Pair = new() { Left = new() { List = [new(), new() { Prop = new() }] } } };

    // The map gives the code of the last line to the test above it, and the country is as far into an address as the second item is
    // into the array of a list.
    [MethodImpl(OnTheStack)]
    private static string FieldAfterFirstItem(Customer customer, object any, int number)
    {
        if (customer.Name == null)
        {
            return "z";
        }

        Customer parent = customer.Parent;
        if (customer.Orders[0].Quantity > 1000 + number)
        {
            return "none";
        }

        return "" + any.ToString() + parent.Home.Country.Code;
    }

    [MethodImpl(OnTheStack)]
    private static string FieldAfterSecondItem(Customer customer, object any, int number)
    {
        if (customer.Name == null)
        {
            return "z";
        }

        Customer parent = customer.Parent;
        if (customer.Orders[1].Quantity > 1000 + number)
        {
            return "none";
        }

        return "" + any.ToString() + parent.Home.Country.Code;
    }

    // Here they are of one statement, and nothing but the code of the getters tells them apart.
    [MethodImpl(OnTheStack)]
    private static string FieldBeforeSecondItem(Customer customer, Order order)
    {
        s_text = "" + order.Customer.Level;
        if (customer.Address.Street == null)
        {
            return "none";
        }

        Customer parent = customer.Parent;
        return "" + customer.Level + parent.Home.Country.Code + customer.Level + order.Lines[1].Note;
    }

    private static Customer WithTwoOrders()
    {
        var customer = new Customer { Name = "c", Address = new() { Street = "s" }, Parent = new() { Home = new() } };
        customer.Orders.AddRange([new(), new()]);
        return customer;
    }

    // Each of the two methods casts what it finds, with the same code of the runtime.
    [MethodImpl(OnTheStack)]
    private static string CastInEachCall(Bin bin, Booklet other, string name, int number)
    {
        if (other == null)
        {
            return name;
        }

        Booklet item = bin.Take<Booklet>(name);
        string all = "";
        all += item.Pages;
        all += bin.Known(number).ToString();
        all += bin.Known(number).Show();
        return all;
    }

    // The code asks for the type of the value, as the code that makes the text does of an array of its own.
    [MethodImpl(OnTheStack)]
    private static string TypeOfKeptValue(Notebook book, int number)
    {
        if (number > 5)
        {
            return "" + book.Page.Kept.Label.Kept.Length;
        }

        return $"{book.Page.Kept.Ink}: {book.Cover().Kept.ToString()}";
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

    // Only the way in the middle reads a field, one of a struct in an object of a list. The dump does not tell which way it was.
    [MethodImpl(OnTheStack)]
    private static int OfStructInListItem(Node node, int way)
    {
        way += node.Count;
        Node found = way switch
        {
            > 90 => Nothing(),
            1 => node.List[1].Big.Ref,
            _ => Nothing(),
        };
        return found.Count;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Node Nothing() => null;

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

    // The same, where the runtime's map tells of the line that the code asks for the type of the pen in.
    [MethodImpl(OnTheStack)]
    private static string TypeAskedBeforeLoop(Shelf shelf, object any, string name)
    {
        Pen pen = shelf.Seek<Pen>(name);
        for (int i = 0; i < 2; i++)
        {
            s_text = pen.ToString();
            s_text += "" + i + any;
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

    // The compiler leaves the check of the first call to the second one, whose object is the same: only the first one needed it.
    [MethodImpl(OnTheStack)]
    private static string HeldByHook(Hook hook, Hook other, int count) => "" + hook.Next.Below.Held(count).Held.OrNone(count > 0).Weigh(count) + other.Weigh(count);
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

public sealed class Stock
{
    public readonly Pen[] Best = [new Pen { Maker = "a" }, new Pen { Maker = "b" }];
    public readonly Pen[] Lent = [null, null];
    public readonly Pen[] Sold = [null, null];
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

public class Booklet
{
    public string Title = "b";
    public int Pages = 7;
    public Pen Cover = new() { Ink = 3 };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public string Show() => Title + "!";

    public override string ToString() => Title;
}

public sealed class Stall
{
    public string Name = "s";
    public int Open = 4;
    public Pen Spare = new();
    public Booklet Main;
    public Booklet Last;
    public Booklet[] Row = [null, null];
    public Booklet[] Other = [null, null];
    public List<Booklet> List = [null, null];
    public List<Pen> Pens = [null, null];
    private readonly Booklet _best = new();
    private readonly Dictionary<string, Booklet> _all = new() { ["q"] = new() };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Booklet Best() => _best;

    public Booklet Find(string name) => _all.TryGetValue(name, out Booklet found) ? found : null;
}

public sealed class Bin
{
    private readonly Dictionary<string, object> _all = new() { ["a"] = new Booklet() };

    public T Take<T>(string name)
        where T : class => _all.TryGetValue(name, out object found) ? (T)found : null;

    public Booklet Known(int number) => (Booklet)_all["a"];
}

public sealed class Pouch<T>
{
    public T Kept { get; set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public string NoteInCapitals(int number, Order order, Line line)
    {
        MixedShapes.Keep("" + line.Product.Title.Replace("a", "b"), number);
        return typeof(T).Name + "" + order.Customer.Level + order.Customer.Address.City + line.Note.ToUpperInvariant();
    }

    // On Windows, the last argument comes as an address on the stack, to a place there. Where the code needs no frame pointer, it
    // can keep that address in the register for one.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public string FoundInStruct(float weight, Pair pair, Node[,] nodes, in Big big) =>
        typeof(T).Name + "" + pair.Left.Prop.Count + "" + big.Ref.Find(1).Count;
}

public sealed class Sheet
{
    public Pouch<int[]> Label = new() { Kept = [1, 2] };
    public int Ink = 7;
}

public sealed class Notebook
{
    private readonly Pouch<Sheet> _cover = new();

    public Pouch<Sheet> Page { get; set; } = new() { Kept = new() };

    public Pouch<Sheet> Cover() => _cover;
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

public sealed class Tray<T>(T item) : IRack<T>
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public T Take(string name) => item;
}

public sealed class Till : IRack<Customer>
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public Customer Take(string name) => new() { Level = name.Length };
}

public struct Seat
{
    public Customer Guest;
    public int Number;
}

public struct Booking
{
    public Customer Host;
    public Porter Porter;
    public int Number;
}

public struct Trip
{
    public Customer Host;
    public Walker Guide;
    public int Days;
}

public sealed class Umbrella
{
    public string Color { get; set; }
}

public sealed class Porter
{
    public string Hat { get; set; }
}

public struct Card
{
    public Customer Owner;
    public string Title;
}

public sealed class Cabin
{
    public Customer Keeper;
}

public sealed class Basket
{
    public List<string> Names { get; } = [];
}

public interface IUsher
{
    string Show(Customer keeper, Basket basket, int number);
}

public sealed class Usher : IUsher
{
    public string Show(Customer keeper, Basket basket, int number) => "" + basket.Names.Count + keeper.Level + number;
}

public interface IClerk
{
    int Count(Customer customer, int number);
}

public sealed class Clerk : IClerk
{
    int IClerk.Count(Customer customer, int number) => customer.Level + number;
}

public class Ladder(int broken)
{
    public int Broken = broken;

    public string Text = "ladder";

    public Ladder Climb(string to) => ClimbTo(to);

    private Ladder ClimbTo(string to) => int.Parse(to) == Broken ? null : this;
}

internal static class Stock<T>
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static T Last(T[] from) => from[^1];
}

public sealed class Scale
{
    public long Weight;

    public long Width { get; set; }

    public Scale Pans { get; set; }

    public List<Node> Marks { get; set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public long Weighed() => Weight;
}

public sealed class Tray(Node[] kept)
{
    private int _next;

    public bool TryPick(out Node picked)
    {
        if (TryNext(out picked))
        {
            return true;
        }

        picked = null;
        return false;
    }

    private bool TryNext(out Node next)
    {
        bool isLeft = _next < kept.Length;
        next = isLeft ? kept[_next++] : null;
        return isLeft;
    }
}

public class Walker(int end)
{
    private static int s_turns;

    private readonly int _end = end;

    public int Steps;

    public Walker Partner;

    public Walker Other => field ??= new(_end);

    public Walker Ahead => Partner;

    public string Sign { get; } = "to the lake";

    public static Walker Led(Walker walker, int mark) => mark == walker._end ? null : new Walker(walker._end) { Steps = walker.Steps };

    public Walker Steer(int mark)
    {
        switch (mark)
        {
            case 7: return null;
            case 8: return new(8);
            case 9: s_turns++; break;
        }

        return this;
    }

    public Walker Past(int mark) => mark == _end ? null : this;

    public Walker Find(object mark) => (mark is int number ? number : -1) == _end ? null : this;

    public Walker Turn(int mark) => mark == _end ? null : Partner;

    public Walker Send(int mark) => Reach(mark);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Walker Mark<T>(T mark) => mark is int number && number == _end ? null : this;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Walker Reach(int mark) => mark == _end ? null : this;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Walker Reach(string mark) => mark.Length == _end + 1 ? null : this;

    public virtual int Count() => Steps;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public string Described() => "walker " + Steps;

    public override string ToString() => "walker " + Steps;
}

public sealed class Filter(string text)
{
    private readonly string _text = text;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Filter Or(string more) => more.Length > 3 ? null : new(_text + "|" + more);

    public Filter And(string more) => more.Length > 3 ? null : new(_text + "&" + more);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Filter Keep(string more) => more.Length > 3 ? null : this;

    public string Build() => _text.Trim();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public string Built() => _text.Trim();
}

public abstract class Host
{
    public abstract int Welcome(Basket basket, int number);

    public abstract string Shown(int number);
}

public sealed class FrontHost : Host
{
    public string Sign;

    public override int Welcome(Basket basket, int number) => Sign.Length + basket.Names.Count + number;

    public override string Shown(int number) => Sign.Trim();
}

public sealed class NightHost : Host
{
    public override int Welcome(Basket basket, int number) => number;

    public override string Shown(int number) => "" + number;
}

public sealed class Booth
{
    public Seat Seat;
    public Host Host;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Host HostOf(int number) => number > 90 ? null : Host;
}

public sealed class Crate
{
    private Crate _inner;
    private Crate _back;
    private Crate _front;

    public Crate Top;
    public Crate Base;
    public int Weight = 7;

    public Crate Lid { get; set; }
    public Crate Side { get; set; }
    public Crate Last { get; set; }
    public List<Crate> Many { get; set; }
    public List<Crate> Rows { get; set; }

    public Crate Inner => _inner;
    public Crate Back => _back;
    public Crate Front => _front;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Weigh(Crate crate) => crate.Weight;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Noted(string text, int weight) => text + weight;

    // Everything but the lid is there.
    public Crate Filled()
    {
        _inner = _back = _front = Top = Base = Side = Last = this;
        Many = [this, this, this];
        Rows = [this, this];
        return this;
    }
}

public sealed class Porch
{
    public Host Host;
    public string Title;
}

public sealed class Table
{
    public static Card Last { get; set; }

    public Seat Seat { get; set; } = new() { Guest = new() { Name = "g" } };

    public Customer Guest { get; set; }

    public Booth Booth { get; set; }

    public Task<Card> Taken { get; set; } = Task.FromResult<Card>(new() { Owner = new(), Title = "taken" });

    public Task<Seat> Reserved { get; set; } = Task.FromResult<Seat>(new() { Guest = new() { Address = new() } });

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Card Find(int number) => new() { Owner = new(), Title = "card " + number };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Cabin Cabin(int number) => new() { Keeper = number > 90 ? Guest : null };
}

public interface ISpinning
{
    string Spin(int left, Dial near, Dial far);
}

public class Dial : ISpinning
{
    public Dial Next;

    public Dial Inner;

    public Dial Outer;

    public string Tag = "dial";

    public int Count = 1;

    public static int Passed;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Dial[] Of(int count) => [.. Enumerable.Range(0, count).Select(static _ => new Dial())];

    public string Turn(int left, Dial first, Dial second)
    {
        if (left > 0)
        {
            return Turn(left - 1, second, this);
        }

        return "" + Tag.Length + first.Count + Tag.Trim();
    }

    public static Dial Row()
    {
        Dial last = new() { Inner = new() };
        return new Dial { Inner = new(), Next = new Dial { Inner = new(), Next = last } };
    }

    public static string Trace(Dial from, int left, Dial near, Dial far)
    {
        if (left > 0)
        {
            Passed += from.Inner.Count;
            return Trace(from.Next, left - 1, from.Next, near);
        }

        return "" + near.Next.Inner.Count + from.Outer.Tag;
    }

    public string Swing(int left, Dial near, Dial far) => left > 0 ? far.Swing(left - 1, Next, far) : "" + near.Tag.Length + Next.Tag.Trim() + Tag.ToUpperInvariant();

    public string Spin(int left, Dial near, Dial far) => left > 0 ? Pass(far, left - 1, far, near) : "" + Tag[0] + near.Tag.Length;

    public static string Pass(Dial first, int left, Dial near, Dial far)
    {
        if (left > 0)
        {
            Passed += first.Tag.Length;
            return ((ISpinning)near.Next).Spin(left - 1, first, far);
        }

        return "" + first.Tag.Length + far.Tag.Length;
    }

    public static string Walk(Dial dial, int left)
    {
        if (left > 0)
        {
            Passed += dial.Count;
            return Walk(dial.Next, left - 1);
        }

        return "" + dial.Next.Count;
    }
}

public sealed class Climb(Step foot)
{
    public Step Foot = foot;

    public string Height => "at " + Foot.Up(1).Up(2).Up(3).Up(4).Up(5).Up(6).Count;
}

public class Step
{
    private readonly int _last;

    public Step(int last) => (_last, Next) = (last, this);

    public int Count;

    public Step Next;

    public virtual Step Up(int by) => by == _last ? null : Next;
}

public sealed class Stair(int number)
{
    public Stair Above;
    public int Number = number;

    public Stair this[string name]
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        get => name.Length == Number ? null : this;
    }

    public static Stair Past(Stair from, int number) => number == from.Number ? null : from.Above;
}

public sealed class Closet(Latch latch)
{
    private readonly Latch _latch = latch;

    public Pin Pin => _latch.Pin;
}

public sealed class Latch
{
    public Pin Pin;
}

public sealed class Pin
{
    public string Name;
}

public sealed class Badge
{
    public string Front;
    public string Back;
    public int Number;

    public override bool Equals(object obj) => ReferenceEquals(this, obj);

    public override int GetHashCode() => (Number > 0 ? "front".Contains(Front) : "back".Contains(Back)) ? 1 : 2;
}

public sealed class Wreath
{
    public Wreath Lost { get; set; }

    public Wreath First;
    public int Number = 1;

    public List<Wreath> Row { get; } = [];

    public Wreath Second { get; set; }

    public Wreath Third { get; set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Sum() => Number;

    public static Wreath Closed()
    {
        var ring = new Wreath();
        (ring.First, ring.Second, ring.Third) = (ring, ring, ring);
        ring.Row.AddRange([ring, ring]);
        return ring;
    }
}

public sealed class Aisle
{
    public Bay Bay;
}

public struct Bay(string first, string second)
{
    public string[] Row = [first, second];
}

[InlineArray(3)]
public struct Trio
{
    public Node First;

    public static Trio Of(Node first, Node second)
    {
        Trio trio = default;
        trio[0] = first;
        trio[1] = second;
        return trio;
    }
}

public sealed class Quay
{
    public string Name;
    public Berth Berth;
    public int Number;

    public Quay OrNone(int count) => count > 90 ? null : this;
}

public class Berth
{
    public string Name;
    public Quay Owner;

    public virtual Berth OrNone(int count) => count > 90 ? null : this;
}

public sealed class Mooring : Berth
{
    public override Berth OrNone(int count) => null;
}

public sealed class Page
{
    public int Number;
}

public sealed class Ledger
{
    private static int s_pages;

    public string Title;
    public Ledger Above;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Ledger Opened() => new() { Title = "ledger" };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Count(int pages) => s_pages += pages;
}

public sealed class Hook
{
    public Hook Next;
    public Hook Below;

    public Grip Held(int count) => new(this, count);

    public Hook OrNone(bool isFree) => isFree ? this : null;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Weigh(int count) => Below is null ? count : 2 * count;
}

public readonly struct Grip(Hook hook, int count)
{
    private readonly Hook _hook = hook;

    public readonly int Count = count;

    public Hook Held => _hook;
}

public sealed class Baton
{
    public Baton Next;
    public string Name;
    public string Note;

    public string Hand(int count, Baton last, Baton before)
    {
        if (count > 0)
        {
            return last.Next.Hand(count - 1, this, last);
        }

        return "" + before.Name.Length + Next.Note.Length;
    }
}
