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
    [InlineData("Thread 4 and 64 MB of cache are involved.", "E2", "E4")]
    [InlineData("Thread 4 and 3 other threads are blocked.", "E1")]
    [InlineData("Thread 4, 4096 frames deep, waits in Monitor.Enter.", "E1")]
    [InlineData("Shop.Cache holds 64 MB.", "F2")]
    [InlineData("Shop.Cache retains 67,108,864 bytes, about 64 MiB or 67.1 MB.", "E4")]
    [InlineData("The stack of thread 4 is more than 1,000 frames deep.", "E1")]
    [InlineData("Gen 0 holds 1 KB on .NET 11, in a 64-bit process, as of 2026-12-11 10:30.", "E5")]
    [InlineData("Thread 4 waits while 64 MB of cache stays alive.", "E1")]
    [InlineData("Threads 4 and 5 are both in Monitor.Enter, called from Shop.Ledger.Transfer (E1.frames, F1.subjects).", "E1", "F1")]
    [InlineData("Thread 4 waits in Monitor.Enter (E1.frames.Shop.Ledger.Transfer).", "E1")]
    public void Grounded_fact_is_accepted(string text, params string[] citations)
    {
        Statement statement = StatementCheck.Check(StatementKind.Fact, text, citations, Context);

        Assert.Equal(StatementStatus.Accepted, statement.Status);
        Assert.Null(statement.Rejection);
    }

    [Theory]
    [InlineData("Thread 4 is blocked.", new string[0], RejectionCode.NoCitation)]
    [InlineData("Thread 4 is blocked.", new[] { "E9" }, RejectionCode.UnknownCitation)]
    [InlineData("As E9 shows, thread 4 is blocked.", new[] { "E1" }, RejectionCode.UnknownCitation)]
    [InlineData("Thread 4 is blocked (E9.frames).", new[] { "E1" }, RejectionCode.UnknownCitation)]
    [InlineData("Thread 4 waits in Monitor.Enter (E1.frames.Shop.Ledger.Refund).", new[] { "E1" }, RejectionCode.UngroundedName)]
    [InlineData("Thread 4 waits in Monitor.Enter (E1.Shop.Ledger.Refund).", new[] { "E1" }, RejectionCode.UngroundedName)]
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
    [InlineData("Shop.Cache holds 512 MB.", new[] { "F2" }, RejectionCode.UngroundedNumber)]
    [InlineData("Shop.Cache holds 80% of the heap.", new[] { "F2" }, RejectionCode.UngroundedNumber)]
    [InlineData("The stack of thread 4 is 300 frames deep.", new[] { "E1" }, RejectionCode.UngroundedNumber)]
    [InlineData("Thread 99999999999999999999 waits.", new[] { "E1" }, RejectionCode.UngroundedNumber)]
    [InlineData("Shop.Cache and the LOH hold 128 MB together.", new[] { "E4", "E5" }, RejectionCode.UngroundedNumber)]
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
    [InlineData("Thread \uFF14\uFF10\uFF10 holds \uFF15\uFF10\uFF10 MB.")]
    public void Unusual_numbers_do_not_break_the_check(string text) =>
        Assert.Equal(StatementStatus.Accepted, StatementCheck.Check(StatementKind.Fact, text, ["E1"], Context).Status);

    [Fact]
    public void A_suggestion_may_state_numbers_the_evidence_does_not_hold() =>
        Assert.Equal(StatementStatus.Accepted, StatementCheck.Check(StatementKind.Suggestion, "Cap Shop.Cache at 100 MB, or 10% of the heap.", ["F2"], Context).Status);

    [Fact]
    public void Quantities_are_the_counts_sizes_and_percentages_that_stand_on_their_own() =>
        Assert.Equal(
            ["128,000", "25 MiB", "42%", "1.5 million", "12"],
            Mentions.Quantities("Thread 4 holds 128,000 objects (about 25 MiB, 42%) and 1.5 million strings in 12 arrays, on net11.0 and .NET 11 since 2026-12-11 10:30; O5, DM0003, Int32, x64, 0x7f10, a 64-bit heap and 3 locks show it.").Select(q => q.Text));

    [Theory]
    [InlineData("It holds 128,000 objects.", true)]
    [InlineData("It holds 127,500 objects.", false)]
    [InlineData("It holds about 120,000 objects.", true)]
    [InlineData("It holds over 100,000 objects.", true)]
    [InlineData("It holds 128k objects in 26.2 MB, 25 MiB or 25.0 MiB.", true)]
    [InlineData("It holds 28 MB.", false)]
    [InlineData("It holds 12 arrays, 31% of the heap.", true)]
    [InlineData("Its entries are 23% of the live heap.", true)]
    [InlineData("Its entries are 57% of the live heap.", false)]
    public void A_stated_number_holds_within_the_precision_it_is_written_with(string text, bool holds)
    {
        var facts = new GroundingFacts();
        facts.Collect(JsonNode.Parse("""{"count":128000,"liveBytes":26214400,"entryBytes":6144000,"share":0.31,"arrays":["a","b","c","d","e","f","g","h","i","j","k","l"]}"""));

        Assert.Equal(holds, Mentions.Quantities(text).All(q => facts.HasNumber(q) || facts.HasShare(q)));
    }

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
