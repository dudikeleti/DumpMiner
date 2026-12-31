// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Rules;
using DumpMiner.Tests.Analysis;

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

    /// <summary>A damaged dump can have an exception's trace and lack the record of the method that threw it.</summary>
    [Fact]
    public void A_frame_without_a_name_is_no_throwing_frame() =>
        Assert.Null(RuleSupport.ThrowingFrame(Exception(
            Frame(FrameKind.Managed, ExceptionFrame.Unnamed, null),
            Frame(FrameKind.Managed, "App.Importer.Run", "App.dll"))));

    [Theory]
    [InlineData(MissingValue.Null, false, "Thread 4 threw E: order.Customer was null.")]
    [InlineData(MissingValue.Zero, false, "Thread 4 threw E: order.Customer was zero.")]
    [InlineData(null, true, "Thread 4 threw E, caused by System.IO.IOException thrown in Shop.Disk.Write.")]
    [InlineData(MissingValue.Null, true, "Thread 4 threw E, caused by System.IO.IOException thrown in Shop.Disk.Write: order.Customer was null.")]
    [InlineData(null, false, "Thread 4 threw E.")]
    public void A_sentence_goes_on_to_say_what_the_exception_comes_down_to(MissingValue? missing, bool caused, string expected)
    {
        CompositeFormat known = CompositeFormat.Parse("Thread {0} threw {1}.");
        FaultingValue? value = missing is { } what ? Value(what) : null;
        var reason = new Reason(caused ? "System.IO.IOException thrown in Shop.Disk.Write" : null, value, []);

        CompositeFormat said = RuleSupport.WithReason(known, reason);

        MessageArgument[] arguments = RuleSupport.ReasonArguments(reason, "exception-1");
        Assert.All(arguments, static a => Assert.Equal("exception-1", a.EvidenceId));
        Assert.Equal(expected, string.Format(CultureInfo.InvariantCulture, said, ["4", "E", .. arguments.Select(static a => a.Text)]));
        // A rule declares every template that it can use.
        Assert.Contains(said.Format, RuleSupport.EachWithReason(known).Append(known).Select(static f => f.Format));
    }

    [Fact]
    public void An_exception_comes_down_to_the_innermost_one_that_it_holds()
    {
        ExceptionDetail innermost = Exception(Frame(FrameKind.Managed, "Shop.Orders+<Load>d__4.MoveNext", "Shop.dll")) with { Type = "System.NullReferenceException", FaultingValue = Value(MissingValue.Null) };
        ExceptionDetail wrapped = Exception() with { InnerException = Exception() with { InnerException = innermost } };

        var reason = Reason.Of(wrapped);

        Assert.Equal("System.NullReferenceException thrown in Shop.Orders.Load", reason.Cause);
        Assert.Equal("order.Customer", reason.Value?.Expression);
        Assert.Equal([Subject.Type("System.NullReferenceException"), Subject.Method("Shop.Orders.Load")], reason.Subjects);
        Assert.Equal((null, innermost.FaultingValue), (Reason.Of(innermost).Cause, Reason.Of(innermost).Value));
        Assert.Empty(Reason.Of(innermost).Subjects);
        Assert.Equal(
            "3 exceptions, the first System.NullReferenceException thrown in Shop.Orders.Load",
            Reason.Of(Exception() with { InnerException = innermost, InnerExceptionCount = 3 }).Cause);
    }

    [Fact]
    public void A_cause_whose_stack_is_text_is_told_with_the_method_that_the_text_names()
    {
        ExceptionDetail kept = Exception() with { Type = "System.OutOfMemoryException", KeptStack = SampleReport.KeptStack };

        var reason = Reason.Of(Exception() with { InnerException = kept });

        Assert.Equal("System.OutOfMemoryException thrown in Shop.Quotas.Read", reason.Cause);
        Assert.Equal([Subject.Type("System.OutOfMemoryException"), Subject.Method("Shop.Quotas.Read")], reason.Subjects);
        Assert.Equal("System.OutOfMemoryException", Reason.Of(Exception() with { InnerException = kept with { KeptStack = null } }).Cause);
    }

    private static FaultingValue Value(MissingValue missing) =>
        new() { Missing = missing, Expression = "order.Customer", Method = "Shop.Invoice.Print", Sources = [], Basis = [FaultingValueBasis.Read], SetSince = false };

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
