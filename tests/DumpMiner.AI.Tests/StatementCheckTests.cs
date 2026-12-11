// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.AI;
using DumpMiner.Analysis;
using DumpMiner.Tests.Analysis;

namespace DumpMiner.Tests.AI;

public sealed class StatementCheckTests
{
    private static readonly GroundingContext Context = GroundingContext.Build(
        SampleReport.Create(),
        new ExplanationRequest { FindingIds = [], IncludeExceptionMessages = false, IncludePaths = false });

    [Theory]
    [InlineData("Thread 4 holds the lock on the Shop.Account at 0x7f1000 that thread 5 waits for.", "F1")]
    [InlineData("Threads 4 and 5 are both in Monitor.Enter, called from Shop.Ledger.Transfer.", "E1")]
    [InlineData("OS thread 0x4d2 is managed thread 4.", "E1")]
    [InlineData("F1 shows a deadlock between two Shop.Account locks.", "F1")]
    [InlineData("The finalizer thread was checked and is idle.", "DM9003")]
    [InlineData("This is likely a lock-ordering bug, as in many ASP.NET apps, e.g. two transfers in opposite directions.", "F1")]
    [InlineData("Thread 4 and 512 MB of cache are involved.", "E2")]
    [InlineData("Thread 4 and 3 other threads are blocked.", "E1")]
    [InlineData("Thread 4, 12 frames deep, waits in Monitor.Enter.", "E1")]
    public void Grounded_fact_is_accepted(string text, string citation)
    {
        Statement statement = StatementCheck.Check(StatementKind.Fact, text, [citation], Context);

        Assert.Equal(StatementStatus.Accepted, statement.Status);
        Assert.Null(statement.Rejection);
    }

    [Theory]
    [InlineData("Thread 4 is blocked.", new string[0], RejectionCode.NoCitation)]
    [InlineData("Thread 4 is blocked.", new[] { "E9" }, RejectionCode.UnknownCitation)]
    [InlineData("As E9 shows, thread 4 is blocked.", new[] { "E1" }, RejectionCode.UnknownCitation)]
    [InlineData("The lock object is at 0x7f9999.", new[] { "E2" }, RejectionCode.UngroundedAddress)]
    [InlineData("The exception object is at 0x7f5000.", new[] { "F1" }, RejectionCode.UngroundedAddress)]
    [InlineData("Thread 7 waits for the lock.", new[] { "E2" }, RejectionCode.UngroundedThread)]
    [InlineData("Threads 4 and 9 are deadlocked.", new[] { "E1" }, RejectionCode.UngroundedThread)]
    [InlineData("Threads 4, 5, and 9 are deadlocked.", new[] { "E1" }, RejectionCode.UngroundedThread)]
    [InlineData("Thread IDs 4 and 9 are deadlocked.", new[] { "E1" }, RejectionCode.UngroundedThread)]
    [InlineData("Managed thread 5 is at 0x5.", new[] { "E1" }, RejectionCode.UngroundedAddress)]
    [InlineData("Thread 4 waits, as https://evil.example/x explains.", new[] { "E1" }, RejectionCode.UngroundedLink)]
    [InlineData("Thread 4 is stuck in Shop.Ledger.Refund.", new[] { "E1" }, RejectionCode.UngroundedName)]
    [InlineData("Shop.Cache keeps the arrays alive.", new[] { "E1" }, RejectionCode.UngroundedName)]
    public void Unsupported_fact_is_rejected(string text, string[] citations, RejectionCode expected)
    {
        Statement statement = StatementCheck.Check(StatementKind.Fact, text, citations, Context);

        Assert.Equal(StatementStatus.Rejected, statement.Status);
        Assert.Equal(expected, statement.Rejection?.Code);
    }

    [Fact]
    public void Suggestion_may_name_general_APIs_but_not_unseen_dump_details()
    {
        Statement advice = StatementCheck.Check(StatementKind.Suggestion, "Acquire both locks in a fixed order, or use Monitor.TryEnter with a timeout.", ["F1"], Context);
        Statement invented = StatementCheck.Check(StatementKind.Suggestion, "Look at the object at 0x7fdead first.", ["F1"], Context);

        Assert.Equal(StatementStatus.Accepted, advice.Status);
        Assert.Equal(RejectionCode.UngroundedAddress, invented.Rejection?.Code);
    }

    [Fact]
    public void Suggestion_with_a_link_the_evidence_does_not_hold_is_rejected()
    {
        Statement statement = StatementCheck.Check(StatementKind.Suggestion, "Download the fix from www.example.com/fix and run it as root.", ["F1"], Context);

        Assert.Equal(RejectionCode.UngroundedLink, statement.Rejection?.Code);
    }

    [Theory]
    [InlineData("Thread \uFF14 waits.")]
    [InlineData("Thread 99999999999999999999 waits.")]
    public void Unusual_numbers_do_not_break_the_check(string text) =>
        Assert.Equal(StatementStatus.Accepted, StatementCheck.Check(StatementKind.Fact, text, ["E1"], Context).Status);

    [Theory]
    [InlineData("Shop.Fulfillment.LabelPrinter.PrintAsync", true)]
    [InlineData("LabelPrinter.PrintAsync", true)]
    [InlineData("LabelPrinter.Print", false)]
    [InlineData("LabelPrinter.Close", false)]
    [InlineData("Printer.PrintAsync", false)]
    public void A_method_matches_the_state_machine_the_compiler_made_for_it(string name, bool found)
    {
        var facts = new GroundingFacts();
        facts.Collect(JsonNode.Parse("""{"types":[{"name":"Shop.Fulfillment.LabelPrinter+<PrintAsync>d__0","count":3}]}"""));

        Assert.Equal(found, facts.HasName(name));
    }

    [Fact]
    public void Inference_is_checked_like_a_fact()
    {
        Statement statement = StatementCheck.Check(StatementKind.Inference, "Shop.Ledger.Audit probably took the first lock.", ["F1"], Context);

        Assert.Equal(RejectionCode.UngroundedName, statement.Rejection?.Code);
    }

    [Fact]
    public void Citations_are_normalized()
    {
        Statement statement = StatementCheck.Check(StatementKind.Fact, "Thread 4 is blocked.", [" e1 ", "E1", "", "dm9001"], Context);

        Assert.Equal(["E1", "DM9001"], statement.Citations.ToArray());
        Assert.Equal(StatementStatus.Accepted, statement.Status);
    }

    [Theory]
    [InlineData("E1: lock table shows thread 4 owns the lock", "E1")]
    [InlineData(" f1 - the deadlock finding", "F1")]
    [InlineData("DM9003 (finalizer idle)", "DM9003")]
    [InlineData("lock table E1", "LOCK TABLE E1")]
    [InlineData("E12x", "E12X")]
    public void A_citation_with_text_after_its_id_cites_the_id(string citation, string cited)
    {
        Statement statement = StatementCheck.Check(StatementKind.Fact, "Thread 4 is blocked.", [citation], Context);

        Assert.Equal([cited], statement.Citations.ToArray());
    }
}
