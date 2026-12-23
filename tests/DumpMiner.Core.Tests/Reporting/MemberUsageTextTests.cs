// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Code;
using DumpMiner.Reporting;
using DumpMiner.Tests.Analysis;

namespace DumpMiner.Tests.Reporting;

public sealed class MemberUsageTextTests
{
    private const string Limits = "This is the code of the 6 modules that the dump or this machine has. Reflection, serializers and native code can set the field too, and a caller may have checked it.";

    private static readonly MemberUsage Sample = SampleReport.Usage;

    // A field whose code was all searched and does nothing.
    private static readonly MemberUsage Unused = Sample with
    {
        Sets = new MemberSets(0, 0, 0, false, []),
        Creations = new MemberCreations(0, 0, false, []),
        Uses = new MemberUses(0, 0, false, []),
        CountReaders = 0,
        NotFollowed = [],
        ModulesNotRead = [],
    };

    [Fact]
    public void It_lists_the_places_of_each_kind_and_what_was_not_searched() => Assert.Equal(
        $"""
        Neither the dump nor this machine has the code of Shop.Plugins.dll, so it was not searched, and there can be more places than these.

        Code that sets it:

        | Method | At | Stores |
        |---|---|---|
        | Shop.Ledger.Release | /src/Shop/Ledger.cs:88 | null |
        | Shop.Account.Account | /src/Shop/Account.cs:14 | owner, its parameter |

        Code that creates an object and leaves it null:

        | Method | At | Creates |
        |---|---|---|
        | Shop.Import.Read | IL_001a in Shop.Import.dll | Shop.Account, on some ways through the method |

        Code that uses it without a check for null in the same method, 2 of 14 places:

        | Method | At | Uses |
        |---|---|---|
        | Shop.Mail.Greet | /src/Shop/Mail.cs:23 | account.Owner, for Shop.Customer.Name |
        | Shop.Mail.Remind | /src/Shop/Mail.cs:31 | accounts\["acting owner"\].Owner, which it passes to Shop.Mail.Send |

        Not searched for a use without a check, as it has no code to read or too many ways through it: Shop.Rules.Evaluate.

        {Limits}
        """,
        Written(Sample));

    [Fact]
    public void Code_that_was_not_found_is_said_and_objects_that_are_always_given_a_value_are_not() => Assert.Equal(
        $"""
        No code was found that sets it.

        No code was found that uses it without a check for null in the same method.

        {Limits}
        """,
        Written(Unused));

    [Fact]
    public void What_a_method_returns_has_uses_only() => Assert.Equal(
        """
        No code was found that uses it without a check for null in the same method.

        This is the code of the module that the dump or this machine has. Reflection, serializers and native code can set the value too, and a caller may have checked it.
        """,
        Written(Unused with { Kind = MemberKind.Method, Parameters = [], Sets = null, Creations = null, CountModules = 1 }));

    [Fact]
    public void A_value_that_is_never_missing_needs_no_check() => Assert.Contains(
        "A System.Boolean is never null, so no code has to check it.",
        Written(Unused with { Type = "System.Boolean", Missing = null, Uses = null }),
        StringComparison.Ordinal);

    [Theory]
    [InlineData(null, "whatever a method stores that it passes the field's address to")]
    [InlineData(ExpressionText.Unnamed, "a computed value")]
    [InlineData("Find(id)", "Find(id)")]
    public void What_a_place_stores_is_said_in_words_when_it_has_no_expression(string? expression, string said) => Assert.Contains(
        $"| Shop.Ledger.Release | /src/Shop/Ledger.cs:88 | {said} |",
        Written(Unused with { Sets = new MemberSets(1, 0, 0, false, [Sample.Sets!.Items[0] with { Expression = expression, Clears = false }]) }),
        StringComparison.Ordinal);

    [Theory]
    [InlineData(MemberUseKind.Dereferenced, "Shop.Customer.Name", "order.Rate, for Shop.Customer.Name")]
    [InlineData(MemberUseKind.Dereferenced, null, "order.Rate, which has to be there")]
    [InlineData(MemberUseKind.Divided, null, "order.Rate, to divide by it")]
    [InlineData(MemberUseKind.Unwrapped, null, "order.Rate, for its value")]
    [InlineData(MemberUseKind.Passed, "Shop.Mail.Send", "order.Rate, which it passes to Shop.Mail.Send")]
    public void A_use_says_what_needs_the_value(MemberUseKind kind, string? target, string said) => Assert.Contains(
        $"""
        Code that uses it without a check for 0 in the same method:

        | Method | At | Uses |
        |---|---|---|
        | Shop.Mail.Greet | /src/Shop/Mail.cs:23 | {said} |
        """,
        Written(Unused with { Missing = MissingValue.Zero, Uses = new MemberUses(1, 0, false, [Sample.Uses!.Items[0] with { Expression = "order.Rate", Kind = kind, Target = target }]) }),
        StringComparison.Ordinal);

    [Fact]
    public void The_report_names_each_method_of_the_name_with_its_parameters()
    {
        MemberUsage method = Unused with { Member = "Shop.Ledger.Find", Kind = MemberKind.Method, Type = "Account", Sets = null, Creations = null, CountReaders = 1 };
        AnalysisReport sample = SampleReport.Create();
        var report = new MemberUsageReport
        {
            SchemaVersion = "1.3",
            Tool = sample.Tool,
            Dump = sample.Dump,
            Status = AnalysisStatus.Complete,
            ReasonCode = null,
            Target = "Shop.Ledger.Find",
            Members = [method with { Parameters = ["System.Int32"] }, method with { Parameters = ["System.String", "System.Boolean"], CountReaders = 1200 }],
        };
        using var writer = new StringWriter { NewLine = "\n" };

        MarkdownMemberUsageWriter.Write(report, writer);

        string text = writer.ToString();
        Assert.StartsWith("# Shop.Ledger.Find in the code of shop.dmp\n\n- Dump: /dumps/shop.dmp (Linux, X64)\n- Status: complete\n", text, StringComparison.Ordinal);
        Assert.Contains("\n## Shop.Ledger.Find(System.Int32)\n\nA method that returns Account, defined in Shop.dll. 1 method calls it.\n", text, StringComparison.Ordinal);
        Assert.Contains("\n## Shop.Ledger.Find(System.String, System.Boolean)\n\nA method that returns Account, defined in Shop.dll. 1,200 methods call it.\n", text, StringComparison.Ordinal);
        Assert.EndsWith("\nDumpMiner 2.0.0-test, report format 1.3.\n", text, StringComparison.Ordinal);
    }

    private static string Written(MemberUsage usage)
    {
        using var writer = new StringWriter { NewLine = "\n" };
        MemberUsageText.Write(usage, writer);
        return writer.ToString().Trim('\n');
    }
}
