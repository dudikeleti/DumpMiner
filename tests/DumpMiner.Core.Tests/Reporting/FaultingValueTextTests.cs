// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Reporting;

namespace DumpMiner.Tests.Reporting;

public sealed class FaultingValueTextTests
{
    [Fact]
    public void It_says_what_was_null_where_and_how_the_dump_shows_it()
    {
        string text = Written(Value([FaultingValueBasis.Read, FaultingValueBasis.Instruction]) with
        {
            Source = new SourceLocation("Invoice.cs", 41, 9),
        });

        Assert.Equal(
            "**order.Customer** was null in Shop.Invoice.Print, Invoice.cs:41: the dump still shows it null, and the instruction that failed read its null from there.",
            text);
    }

    [Fact]
    public void A_divisor_was_zero()
    {
        string text = Written(Value([FaultingValueBasis.Instruction]) with
        {
            Missing = MissingValue.Zero,
            Expression = "count",
            Sources = [new ValueSource { Kind = ValueSourceKind.Argument, Name = "count", Method = "Shop.Invoice.Average" }],
        });

        Assert.Equal(
            """
            **count** was zero in Shop.Invoice.Print: the instruction that failed read its zero from there.

            The zero came from:

            - the argument count of Shop.Invoice.Average
            """,
            text);
    }

    [Fact]
    public void A_value_that_is_there_by_now_was_set_after_the_exception()
    {
        string text = Written(Value([FaultingValueBasis.Instruction]) with { SetSince = true });

        Assert.EndsWith("read its null from there. It has a value in the dump, so the program set one after the exception was thrown.", text);
    }

    [Fact]
    public void Each_kind_of_place_is_named_as_what_it_is()
    {
        string text = Written(Value([FaultingValueBasis.OnlyCandidate]) with
        {
            Sources =
            [
                new ValueSource { Kind = ValueSourceKind.Local, Name = "customer", Method = "Shop.Invoice.Print" },
                new ValueSource { Kind = ValueSourceKind.Captured, Name = "order", Method = "Shop.Invoice.Print" },
                new ValueSource { Kind = ValueSourceKind.Cast, Name = "Shop.Company" },
                new ValueSource { Kind = ValueSourceKind.Return, Name = "Shop.Orders.Find" },
                new ValueSource { Kind = ValueSourceKind.Element, Name = "Shop.Orders.Items[4]" },
                new ValueSource { Kind = ValueSourceKind.Static, Name = "Shop.Orders.s_last", Property = "Last" },
                new ValueSource
                {
                    Kind = ValueSourceKind.Field,
                    Name = "Shop.Order._customer",
                    Property = "Customer",
                    Holder = new ObjectRef { Address = "0x7f0010", Type = "Shop.Order" },
                },
            ],
        });

        Assert.EndsWith(
            """
            - the local variable customer of Shop.Invoice.Print
            - the captured variable order of Shop.Invoice.Print
            - an object that is no Shop.Company
            - what Shop.Orders.Find gave back
            - the element Shop.Orders.Items\[4\]
            - the static field Shop.Orders.s\_last, which the property Last returns
            - the field Shop.Order.\_customer, which the property Customer returns, of the Shop.Order at 0x7f0010
            """,
            text);
    }

    [Fact]
    public void An_expression_whose_missing_part_is_not_known_is_named_whole()
    {
        string text = Written(Value([FaultingValueBasis.Exception]) with { From = "orders.Find(id)" });

        Assert.EndsWith("That is the result of orders.Find(id); the dump does not show which part of it was null.", text);
    }

    private static FaultingValue Value(IReadOnlyList<FaultingValueBasis> basis) => new()
    {
        Missing = MissingValue.Null,
        Expression = "order.Customer",
        Method = "Shop.Invoice.Print",
        Sources = [],
        Basis = basis,
        SetSince = false,
    };

    private static string Written(FaultingValue value)
    {
        using var writer = new StringWriter { NewLine = "\n" };
        FaultingValueText.Write(value, writer);
        return writer.ToString().Trim();
    }
}
