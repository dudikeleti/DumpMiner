// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.OrderContacts;

/// <summary>A property that some code checks in each of the usual ways, and some does not check.</summary>
public sealed class OrderContactsProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.OrderContacts";

    private Order _order;

    public override string Name => "order-contacts";

    public override string Title => "An order taken by phone has no contact, and the confirmation reads the contact's address.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".Mailer.Confirm", MissingValue.Null,
        ValueSource.Field(At + ".Order.Contact").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Mailer.Remind", static () => Mailer.Remind(Phoned())),
        new(At + ".Mailer.Domain", static () => Mailer.Domain(Phoned())),
        new(At + ".Mailer.Subject", static () => Mailer.Subject(Phoned())),
        new(At + ".Labels.IfNotNull", static () => Labels.IfNotNull(Phoned())),
        new(At + ".Labels.ReturnEarly", static () => Labels.ReturnEarly(Phoned())),
        new(At + ".Labels.Conditional", static () => Labels.Conditional(Phoned())),
        new(At + ".Labels.Coalesced", static () => Labels.Coalesced(Phoned())),
        new(At + ".Labels.Pattern", static () => Labels.Pattern(Phoned())),
        new(At + ".Labels.PropertyPattern", static () => Labels.PropertyPattern(Phoned())),
        new(At + ".Labels.Ternary", static () => Labels.Ternary(Phoned())),
        new(At + ".Labels.InCondition", static () => Labels.InCondition(Phoned())),
        new(At + ".Labels.OrElse", static () => Labels.OrElse(Phoned())),
        new(At + ".Labels.Copied", static () => Labels.Copied(Phoned())),
        new(At + ".Labels.CopiedUnchecked", static () => Labels.CopiedUnchecked(Phoned())),
        new(At + ".Labels.Asserted", static () => Try(static () => Labels.Asserted(Phoned()))),
        new(At + ".Archive.Copy", static () => Archive.Copy(Phoned())),
        new(At + ".Archive.SameContact", static () => Archive.SameContact(Phoned(), Phoned())),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".Desk.FromWeb", static () => Desk.FromWeb("ann@example.com").Contact),
        new(At + ".Desk.AtCounter", static () => Desk.AtCounter(8).Contact),
        new(At + ".Desk.Assign", static () => { Order order = Phoned(); Desk.Assign(order, new Contact()); return order.Contact; }),
        new(At + ".Archive.Copy", static () => Archive.Copy(Phoned()).Contact),
        new(At + ".Archive.Anonymize", static () => { Order order = Desk.FromWeb("bob@example.com"); Archive.Anonymize(order); return order.Contact; }),
    ];

    public override IReadOnlyList<MemberChange> Makes =>
    [
        new(At + ".Desk.FromWeb", static () => Desk.FromWeb("ann@example.com").Contact),
        new(At + ".Desk.ByPhone", static () => Desk.ByPhone(7).Contact),
        new(At + ".Desk.AtCounter", static () => Desk.AtCounter(8).Contact),
        new(At + ".Archive.Copy", static () => Archive.Copy(Phoned()).Contact),
    ];

    public override void Arrange() => _order = Phoned();

    public override void Repair() => _order.Contact = new Contact { Address = "ann@example.com" };

    public override void RepairDecoys() => _order.Note = "Ring twice";

    public override void Run() => Mailer.Confirm(_order);

    private static Order Phoned() => Desk.ByPhone(41);

    private static void Try(Action run)
    {
        try
        {
            run();
        }
        catch (ArgumentException)
        {
        }
    }
}

public sealed class Contact
{
    public string Address { get; set; } = "";

    public string Language { get; set; } = "en";
}

public sealed class Order
{
    public int Number { get; set; }

    public Contact Contact { get; set; }

    public string Note { get; set; }
}

public static class Desk
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Order FromWeb(string address) => new() { Number = 1, Contact = new Contact { Address = address } };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Order ByPhone(int number) => new() { Number = number, Note = "By phone" };

    // It leaves the contact out as well, and says so.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Order AtCounter(int number) => new() { Number = number, Contact = null, Note = "At the counter" };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Assign(Order order, Contact contact) => order.Contact = contact;
}

public static class Mailer
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Confirm(Order order) => $"To: {order.Contact.Address} ({order.Note})";

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Remind(Order order) => "Reminder for " + order.Contact.Address;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Domain(Order order)
    {
        string address = order.Contact.Address;
        return address[(address.IndexOf('@', StringComparison.Ordinal) + 1)..];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Subject(Order order)
    {
        string number = order.Number.ToString("D6", null);
        return order.Contact.Language == "de" ? "Bestellung " + number : "Order " + number;
    }
}

public static class Labels
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string IfNotNull(Order order)
    {
        if (order.Contact != null)
        {
            return order.Contact.Address;
        }

        return "";
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string ReturnEarly(Order order)
    {
        if (order.Contact is null)
        {
            return "";
        }

        string language = order.Contact.Language;
        return language + order.Contact.Address;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Conditional(Order order) => order.Contact?.Address;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Coalesced(Order order) => (order.Contact ?? new Contact()).Address;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Pattern(Order order) => order.Contact is { } contact ? contact.Address : "";

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool PropertyPattern(Order order) => order is { Contact.Language: "de" };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Ternary(Order order) => order.Contact == null ? "none" : order.Contact.Address;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool InCondition(Order order) => order.Number > 0 && order.Contact != null && order.Contact.Address.Length > 3;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool OrElse(Order order) => order.Contact == null || order.Contact.Language == "en";

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Copied(Order order)
    {
        Contact contact = order.Contact;
        if (contact == null)
        {
            return order.Note;
        }

        return contact.Address;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string CopiedUnchecked(Order order)
    {
        Contact contact = order.Contact;
        string language = contact.Language;
        return language + ":" + contact.Address;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Asserted(Order order)
    {
        ArgumentNullException.ThrowIfNull(order.Contact);
        return order.Contact.Address;
    }
}

public static class Archive
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Order Copy(Order order) => new() { Number = order.Number, Contact = order.Contact };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool SameContact(Order left, Order right) => ReferenceEquals(left.Contact, right.Contact);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Anonymize(Order order)
    {
        order.Note = "";
        order.Contact = null;
    }
}
