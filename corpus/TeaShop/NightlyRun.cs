// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace TeaShop;

/// <summary>What happens to the orders of a day once the shop has closed.</summary>
public sealed class NightlyRun(IReadOnlyList<Order> orders)
{
    public IReadOnlyList<Order> Orders { get; } = orders;

    public ReceiptMailer Mailer { get; } = new();

    public void MailReceipts()
    {
        foreach (Order order in Orders)
        {
            Mailer.Send(order);
        }
    }
}

public sealed record Mail(string To, string Subject, string Text);

public sealed class ReceiptMailer
{
    /// <summary>The mails that went out.</summary>
    public List<Mail> Sent { get; } = [];

    public void Send(Order order)
    {
        string subject = $"Your order {order.Number}";
        string thanks = order.Coupon is null ? "Thank you." : $"Thank you. Your coupon {order.Coupon} was used.";
        Sent.Add(new Mail(order.Customer.Email, subject, thanks));
    }
}

/// <summary>A point for every euro, once a month.</summary>
public static class Loyalty
{
    public static void AddPoints(Order order) => order.Customer.Points += (int)order.Total;
}

/// <summary>The label on a parcel, printed when it is packed.</summary>
public static class ParcelLabel
{
    public static string For(Order order)
    {
        Address address = order.Customer.Address;
        return $"{address.Street}, {address.City}";
    }
}

public static class OrderSearch
{
    public static IEnumerable<Order> OfCustomer(IEnumerable<Order> orders, int id) => orders.Where(o => o.Customer?.Id == id);

    public static string Describe(Order order) => order.Customer is null ? $"{order.Number}" : $"{order.Number}, for {order.Customer.Name}";
}
