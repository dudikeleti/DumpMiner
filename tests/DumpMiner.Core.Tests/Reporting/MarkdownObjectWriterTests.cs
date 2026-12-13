// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;
using HeapObject = DumpMiner.Analysis.HeapObject;

namespace DumpMiner.Tests.Reporting;

public sealed class MarkdownObjectWriterTests
{
    [Fact]
    public void Struct_and_reference_elements_are_rows_and_the_shown_range_is_said()
    {
        ArrayElement[] items =
        [
            new() { Index = 1, Kind = ObjectValueKind.Struct, Value = null, EnumMember = null, Address = null, ObjectType = null, Fields = [Field("key", ObjectValueKind.Reference, address: "0x10", objectType: "System.String"), Field("value", ObjectValueKind.Value, value: "42")] },
            new() { Index = 2, Kind = ObjectValueKind.Reference, Value = null, EnumMember = null, Address = null, ObjectType = null, Fields = null },
        ];

        string markdown = Write(Report(new HeapObject("0x20", "Entry[]", 4096, ObjectGeneration.Large)) with { Elements = new ArrayElements(4, "Entry", Truncated: true, items) });

        Assert.Contains("- Size: 4.0 KiB (4,096 bytes), in the large object heap", markdown, StringComparison.Ordinal);
        Assert.Contains("4 elements of Entry, 1 to 2 shown.", markdown, StringComparison.Ordinal);
        Assert.Contains("| 1 | key = 0x10 (System.String); value = 42 |", markdown, StringComparison.Ordinal);
        Assert.Contains("| 2 | null |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Withheld_elements_say_none_shown()
    {
        string markdown = Write(Report(new HeapObject("0x20", "System.Byte[]", 2072, ObjectGeneration.Gen2)) with { Elements = new ArrayElements(2048, "System.Byte", Truncated: false, []) });

        Assert.Contains("2,048 elements of System.Byte, none shown.", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("| Index |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Text_is_fenced_past_its_backticks_and_cannot_send_controls_to_the_terminal()
    {
        string text = "a ``` b \u001B]52;c;eA==\u0007 \u202Egnp.exe\nline two";

        string markdown = Write(Report(new HeapObject("0x30", "System.String", 64, ObjectGeneration.Gen0)) with { Text = new StringText(text.Length, text, Truncated: false) });

        Assert.Contains("````\na ``` b U+001B]52;c;eA==U+0007 U+202Egnp.exe\nline two\n````", markdown.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.DoesNotContain('\u001B', markdown);
    }

    [Fact]
    public void Type_header_monitor_and_offsets_are_listed()
    {
        var header = new ObjectHeader
        {
            Value = "0x08000002",
            Content = HeaderContent.SyncBlock,
            HashCode = null,
            HashCodeKnown = false,
            SyncBlockIndex = 2,
            FinalizerSuppressed = true,
            Monitor = new ObjectMonitor(7, new ThreadRef { ManagedThreadId = 7, OSThreadId = 0x505 }, 2, "0x40"),
        };

        string markdown = Write(Report(new HeapObject("0x20", "Shop.Account", 48, ObjectGeneration.Gen2)) with
        {
            MethodTable = "0x7f10",
            TypeModule = "Shop.dll",
            TypeToken = "0x020000d5",
            Header = header,
            Fields = [Field("_balance", ObjectValueKind.Value, value: "5") with { Offset = 0x18 }],
        });

        Assert.Contains("- Type: method table 0x7f10, defined in Shop.dll, token 0x020000d5", markdown, StringComparison.Ordinal);
        Assert.Contains("- Header: 0x08000002, sync block 2, hash code unknown (dumps of .NET 10 and earlier do not describe sync blocks), finalizer suppressed", markdown, StringComparison.Ordinal);
        Assert.Contains("- Monitor: held by thread 7 (OS 0x505), entered 2 times, through System.Threading.Lock 0x40", markdown, StringComparison.Ordinal);
        Assert.Contains("| 0x18 | \\_balance | ? | 5 |", markdown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "0x30", null, "- Retains: 1.0 KiB (1,024 bytes) in 3 objects, kept alive through 0x30 (Shop.Cart)")]
    [InlineData(true, null, RootKind.Multiple, "- Retains: 1.0 KiB (1,024 bytes) in 3 objects, kept alive by several roots, none alone")]
    [InlineData(true, null, RootKind.StaticField, "- Retains: 1.0 KiB (1,024 bytes) in 3 objects, kept alive by the static field root Shop.Cache.Items")]
    [InlineData(false, null, null, "- Retains: nothing: no root reaches it, so the garbage collector will free it")]
    public void Retained_says_what_keeps_the_object_alive(bool live, string? dominator, RootKind? root, string expected)
    {
        var retained = new ObjectRetained(
            live,
            live ? 1024 : 0,
            live ? 3 : 0,
            dominator is null ? null : new ObjectRef { Address = dominator, Type = "Shop.Cart" },
            root is { } kind ? new OwnerRoot(kind, kind == RootKind.Multiple ? null : "Shop.Cache.Items") : null);

        string markdown = Write(Report(new HeapObject("0x20", "Shop.Order", 48, ObjectGeneration.Gen2)) with { Retained = retained });

        Assert.Contains(expected, markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void An_exception_that_was_never_thrown_says_so()
    {
        var exception = new ExceptionDetail { Address = "0x20", Type = "System.OutOfMemoryException", Message = null, HResult = unchecked((int)0x8007000E), Frames = [], FrameCount = 0, FrameCountIsLowerBound = false };

        string markdown = Write(Report(new HeapObject("0x20", "System.OutOfMemoryException", 128, ObjectGeneration.Frozen)) with { Exception = exception });

        Assert.Contains("System.OutOfMemoryException: (no message) (HRESULT 0x8007000e), never thrown or its stack was cleared", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_delegate_lists_each_method_it_calls_and_the_object_it_calls_it_on()
    {
        var handler = new MethodRef { Name = "Shop.Widget.OnPriceChanged", Signature = null, Module = "Shop.dll", MetadataToken = "0x06000012", MethodDesc = "0x7f40" };
        var calls = new DelegateCalls(20_000, true,
        [
            new DelegateInvocation(0, "0x100", handler, new ObjectRef { Address = "0x200", Type = "Shop.Widget" }),
            new DelegateInvocation(1, "0x140", null, null),
        ]);

        string markdown = Write(Report(new HeapObject("0x20", "System.EventHandler<System.Decimal>", 56, ObjectGeneration.Gen2)) with { Delegate = calls });

        Assert.Contains("Calls 20,000 methods, in this order, 0 to 1 shown.", markdown, StringComparison.Ordinal);
        Assert.Contains("| 0 | Shop.Widget.OnPriceChanged (Shop.dll) | 0x200 (Shop.Widget) |", markdown, StringComparison.Ordinal);
        Assert.Contains("| 1 | not named by the runtime (a dynamic method or a stub) | no object (static) |", markdown, StringComparison.Ordinal);
    }

    // Lone surrogates cannot be attribute arguments, so the cases are built here.
    [Fact]
    public void Half_of_a_surrogate_pair_becomes_the_replacement_character()
    {
        const char High = '\uD83D', Low = '\uDE00', Replacement = '\uFFFD';

        Assert.Equal("plain", ObjectReader.Sanitize("plain"));
        Assert.Equal($"a{High}{Low}b", ObjectReader.Sanitize($"a{High}{Low}b"));
        Assert.Equal($"a{Replacement}b", ObjectReader.Sanitize($"a{High}b"));
        Assert.Equal($"{Replacement}{Replacement}", ObjectReader.Sanitize($"{Low}{High}"));
        Assert.Equal($"end{Replacement}", ObjectReader.Sanitize($"end{High}"));
    }

    private static ObjectField Field(string name, ObjectValueKind kind, string? value = null, string? address = null, string? objectType = null) =>
        new() { Name = name, DeclaringType = null, Type = null, Offset = 8, Token = null, Kind = kind, Value = value, EnumMember = null, Address = address, ObjectType = objectType };

    private static ObjectReport Report(HeapObject target) => new()
    {
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Tool = ToolInfo.Current,
        Dump = new DumpSummary("/dumps/app.dmp", DumpOS.Linux, "X64", []),
        Status = AnalysisStatus.Complete,
        ReasonCode = null,
        Target = target,
        MethodTable = null,
        TypeModule = null,
        TypeToken = null,
        Header = null,
        Saved = null,
        Exception = null,
        Delegate = null,
        Retained = null,
        Fields = null,
        Elements = null,
        Text = null,
    };

    private static string Write(ObjectReport report)
    {
        using var writer = new StringWriter();
        MarkdownObjectWriter.Write(report, writer);
        return writer.ToString();
    }
}
