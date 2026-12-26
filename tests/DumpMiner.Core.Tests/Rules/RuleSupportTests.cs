// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Rules;

namespace DumpMiner.Tests.Rules;

public sealed class RuleSupportTests
{
    [Theory]
    [InlineData(new string[0], "")]
    [InlineData(new[] { "4" }, "4")]
    [InlineData(new[] { "4", "5" }, "4 and 5")]
    [InlineData(new[] { "4", "5", "6" }, "4, 5 and 6")]
    public void Lists_read_as_a_sentence(string[] items, string expected) => Assert.Equal(expected, RuleSupport.List(items));

    [Theory]
    [InlineData(1, "4")]
    [InlineData(3, "4, 5 and 6")]
    [InlineData(10, "4, 5, 6, 7, 8, 9, 10, 11, 12 and 13")]
    [InlineData(11, "4, 5, 6, 7, 8 and 6 others")]
    [InlineData(400, "4, 5, 6, 7, 8 and 395 others")]
    public void A_sentence_names_every_thread_only_when_they_are_few(int threads, string expected) =>
        Assert.Equal(expected, RuleSupport.Threads([.. Enumerable.Range(4, threads)]));

    [Theory]
    [InlineData(0, "0 threads")]
    [InlineData(1, "1 thread")]
    [InlineData(3_000_000_000, "3000000000 threads")]
    public void Counts_agree_with_their_noun(long count, string expected) => Assert.Equal(expected, RuleSupport.Count(count, "thread", "threads"));

    [Theory]
    [InlineData("Shop.Orders.Place", "Shop.dll", true)]
    [InlineData("System.Threading.Monitor.Enter", "System.Private.CoreLib.dll", false)]
    [InlineData("Interop+Sys.Read", "System.Net.Sockets.dll", false)]
    [InlineData("?.lambda_method12", null, false)]
    // A dynamic method, as stacks and ClrMD name it, whichever module the runtime keeps it in.
    [InlineData("DynamicClass.Regex1_Scan", null, false)]
    [InlineData("(dynamicClass).IL_STUB_PInvoke", "Shop.dll", false)]
    [InlineData("ILStubClass.IL_STUB_PInvoke", "?", false)]
    public void A_program_frame_runs_a_method_that_the_program_defines(string method, string? module, bool program) =>
        Assert.Equal(program, RuleSupport.IsProgramFrame(method, module));

    [Fact]
    public void The_throwing_frame_is_the_first_one_outside_the_core_library()
    {
        ExceptionDetail exception = Exception(
            Frame(FrameKind.Runtime, "SoftwareExceptionFrame", null),
            Frame(FrameKind.Managed, "System.Number.ThrowFormatException", "System.Private.CoreLib.dll"),
            Frame(FrameKind.Managed, "App.PriceParser.Parse", "App.dll"),
            Frame(FrameKind.Managed, "App.Importer.Run", "App.dll"));

        Assert.Equal("App.PriceParser.Parse", RuleSupport.ThrowingFrame(exception)?.Name);
    }

    [Fact]
    public void The_throwing_frame_is_the_first_managed_one_when_all_are_in_the_core_library()
    {
        ExceptionDetail exception = Exception(
            Frame(FrameKind.Managed, "System.ThrowHelper.ThrowArgumentException", "System.Private.CoreLib.dll"),
            Frame(FrameKind.Managed, "System.Collections.Generic.Dictionary.Add", "System.Private.CoreLib.dll"));

        Assert.Equal("System.ThrowHelper.ThrowArgumentException", RuleSupport.ThrowingFrame(exception)?.Name);
        Assert.Null(RuleSupport.ThrowingFrame(Exception()));
    }

    [Theory]
    [InlineData(MissingValue.Null, "Thread 4 threw E: order.Customer was null.")]
    [InlineData(MissingValue.Zero, "Thread 4 threw E: order.Customer was zero.")]
    public void A_sentence_goes_on_to_say_what_was_missing_when_that_is_known(MissingValue missing, string expected)
    {
        CompositeFormat known = CompositeFormat.Parse("Thread {0} threw {1}.");
        var value = new FaultingValue { Missing = missing, Expression = "order.Customer", Method = "Shop.Invoice.Print", Sources = [], Basis = [FaultingValueBasis.Read], SetSince = false };

        CompositeFormat said = RuleSupport.WithMissing(known, value);

        MessageArgument argument = Assert.Single(RuleSupport.MissingArgument(value, "exception-1"));
        Assert.Equal("exception-1", argument.EvidenceId);
        Assert.Equal(expected, string.Format(CultureInfo.InvariantCulture, said, "4", "E", argument.Text));
        // A rule declares every template that it can use.
        Assert.Contains(said.Format, RuleSupport.EachWithMissing(known).Select(static f => f.Format));

        Assert.Same(known, RuleSupport.WithMissing(known, null));
        Assert.Empty(RuleSupport.MissingArgument(null, "exception-1"));
    }

    private static Frame Frame(FrameKind kind, string name, string? module) => new() { Kind = kind, Name = name, Module = module, InstructionPointer = "0x0" };

    private static ExceptionDetail Exception(params Frame[] frames) => new()
    {
        Address = "0x1",
        Type = "System.FormatException",
        HResult = -2146233033,
        Frames = frames,
        FrameCount = frames.Length,
        FrameCountIsLowerBound = false,
    };
}
