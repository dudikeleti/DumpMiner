// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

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
