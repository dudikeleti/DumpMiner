// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;
using DumpMiner.Tests.Analysis;
using HeapObject = DumpMiner.Analysis.HeapObject;

namespace DumpMiner.Tests.Reporting;

public sealed class MarkdownObjectWriterTests
{
    [Fact]
    public void Struct_and_reference_elements_are_rows_and_the_shown_range_is_said()
    {
        ArrayElement[] items =
        [
            new() { Index = 1, Kind = ObjectValueKind.Struct, Value = null, EnumMember = null, Address = null, ObjectType = null, Fields = [Field("key", ObjectValueKind.Reference, address: "0x10", objectType: "System.String"), Field("value", ObjectValueKind.Value, value: "42")], StructNote = null },
            new() { Index = 2, Kind = ObjectValueKind.Reference, Value = null, EnumMember = null, Address = null, ObjectType = null, Fields = null, StructNote = null },
            new() { Index = 3, Kind = ObjectValueKind.Struct, Value = null, EnumMember = null, Address = null, ObjectType = null, Fields = [], StructNote = StructNote.NoFields },
        ];

        string markdown = Write(Report(new HeapObject("0x20", "Entry[]", 4096, ObjectGeneration.Large)) with { Elements = new ArrayElements("Entry", Total: 4, Skip: 1, Truncated: false, items) });

        Assert.Contains("- Size: 4.0 KiB (4,096 bytes), in the large object heap", markdown, StringComparison.Ordinal);
        Assert.Contains("4 elements of Entry, 1 to 3 shown.", markdown, StringComparison.Ordinal);
        Assert.Contains("| 1 | key = 0x10 (System.String); value = 42 |", markdown, StringComparison.Ordinal);
        Assert.Contains("| 2 | null |", markdown, StringComparison.Ordinal);
        Assert.Contains("| 3 | (struct with no fields) |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_struct_field_whose_fields_are_not_listed_says_why()
    {
        ObjectField[] fields =
        [
            Field("m_result", ObjectValueKind.Struct, structNote: StructNote.NoFields) with { Type = "System.Threading.Tasks.VoidTaskResult" },
            Field("_state.Bitmap._lower._lower", ObjectValueKind.Struct, structNote: StructNote.TooDeep) with { Type = "System.Runtime.Intrinsics.Vector64<System.Byte>" },
            Field("_pair", ObjectValueKind.Struct, structNote: StructNote.TypeNotDescribed),
        ];

        string markdown = Write(Report(new HeapObject("0x20", "Shop.Holder", 64, ObjectGeneration.Gen0)) with { Fields = fields });

        Assert.Contains("| m\\_result | System.Threading.Tasks.VoidTaskResult | (struct with no fields) |", markdown, StringComparison.Ordinal);
        Assert.Contains(
            "| \\_state.Bitmap.\\_lower.\\_lower | System.Runtime.Intrinsics.Vector64\\<System.Byte\\> | (struct nested 4 levels deep: the fields of structs are listed 3 levels deep) |",
            markdown,
            StringComparison.Ordinal);
        Assert.Contains("| \\_pair | ? | (struct of a type the dump does not describe: its fields are not listed) |", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("| (struct) |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Withheld_elements_say_none_shown()
    {
        string markdown = Write(Report(new HeapObject("0x20", "System.Byte[]", 2072, ObjectGeneration.Gen2)) with { Elements = new ArrayElements("System.Byte", Total: 2048, Skip: 0, Truncated: false, []) });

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
            Address = "0x18",
            Value = "0x08000002",
            Content = HeaderContent.SyncBlock,
            HashCode = null,
            HashCodeKnown = false,
            SyncBlockIndex = 2,
            FinalizerSuppressed = true,
            Monitor = new ObjectMonitor(7, new ThreadRef { ManagedThreadId = 7, OSThreadId = 0x505 }, 2, "0x40"),
            SyncBlock = new SyncBlockEntry
            {
                Index = 2,
                SyncBlock = "0x5600",
                Free = false,
                Target = new ObjectRef { Address = "0x20", Type = "Shop.Account" },
                MonitorHeld = 1,
                Held = true,
                Recursion = 2,
                Waiting = 1,
                Owner = new SyncBlockOwner("0x9000", new ThreadRef { ManagedThreadId = 7, OSThreadId = 0x505 }),
                Pulsable = 0,
                PulsableThreads = [],
                HashCode = null,
                HashCodeKnown = true,
                Lock = "0x40",
                Interop = new SyncBlockInterop(ComCallableWrapper: false, RuntimeCallableWrapper: false, ClassFactory: false),
            },
            StringChars = null,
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
        Assert.Contains("- Header: 0x08000002, sync block 2, hash code unknown (not read on .NET Framework, .NET before 8 or 32-bit .NET 8 to 10), finalizer suppressed", markdown, StringComparison.Ordinal);
        Assert.Contains("- Monitor: held by thread 7 (OS 0x505), entered 2 times, through System.Threading.Lock 0x40", markdown, StringComparison.Ordinal);
        Assert.Contains(
            "- Sync block 2: SyncBlock 0x5600, monitor held by thread 7 (OS 0x505), recursion 2, 1 thread waiting, 0 in Monitor.Wait, System.Threading.Lock 0x40, COM none",
            markdown,
            StringComparison.Ordinal);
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
    public void What_an_object_retains_is_not_known_where_no_root_reaches_it_in_a_damaged_dump()
    {
        string markdown = Write(Report(new HeapObject("0x20", "Shop.Order", 48, ObjectGeneration.Gen2)) with { Status = AnalysisStatus.Partial, ReasonCode = OutcomeReason.DumpDamaged });

        Assert.Contains("- Retains: not known. No root reaches it in what is left of the dump, and what kept it alive can be in the lost part.", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void An_exception_that_was_never_thrown_says_so()
    {
        var exception = new ExceptionDetail { Address = "0x20", Type = "System.OutOfMemoryException", Message = null, HResult = unchecked((int)0x8007000E), Frames = [], FrameCount = 0, FrameCountIsLowerBound = false };

        string markdown = Write(Report(new HeapObject("0x20", "System.OutOfMemoryException", 128, ObjectGeneration.Frozen)) with { Exception = exception });

        Assert.Contains("System.OutOfMemoryException: (no message) (HRESULT 0x8007000e), never thrown or its stack was cleared", markdown, StringComparison.Ordinal);
    }

    // .NET keeps the stack of a static constructor's exception as text only.
    [Fact]
    public void An_exception_whose_stack_is_text_shows_that_text()
    {
        ExceptionDetail exception = ((ExceptionEvidence)SampleReport.Create().Evidence["E6"]).Exception.InnerException!;

        string markdown = Write(Report(new HeapObject("0x7f6000", exception.Type, 128, ObjectGeneration.Gen0)) with { Exception = exception });

        Assert.DoesNotContain("never thrown", markdown, StringComparison.Ordinal);
        Assert.Contains(
            """
            System.OutOfMemoryException: (no message) (HRESULT 0x8007000e)
               at System.GC.AllocateUninitializedArray[T](Int32 length, Boolean pinned)
               at Shop.Quotas.Read(String path) in C:\src\Shop\Quotas.cs:line 12
               at Shop.Quotas..cctor()
            ```

            The dump has this stack as text, which .NET keeps when it throws an exception again.
            """.ReplaceLineEndings(),
            markdown.ReplaceLineEndings(),
            StringComparison.Ordinal);

        string thrownAgain = Write(Report(new HeapObject("0x7f6000", exception.Type, 128, ObjectGeneration.Gen0)) with
        {
            Exception = exception with { Frames = [new Frame { Kind = FrameKind.Managed, Name = "Shop.Quotas.Limit", Module = "Shop.dll", InstructionPointer = "0x7f0010" }], FrameCount = 1 },
        });
        Assert.Contains("   at Shop.Quotas..cctor()\n   at Shop.Quotas.Limit (Shop.dll)\n```\n\nThe first 3 lines are text, which .NET keeps when it throws an exception again.", thrownAgain.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_delegate_lists_each_method_it_calls_and_the_object_it_calls_it_on()
    {
        var handler = new MethodRef { Name = "Shop.Widget.OnPriceChanged", Signature = null, Module = "Shop.dll", MetadataToken = "0x06000012", MethodDesc = "0x7f40" };
        var take = new MethodRef { Name = "System.Linq.Enumerable.Take", Signature = null, Module = "System.Linq.dll", MetadataToken = "0x06000125", MethodDesc = "0x7f80" };
        var calls = new DelegateCalls(new DelegateInvocations(20_000, Skip: 0, Truncated: true,
        [
            new DelegateInvocation(0, "0x100", handler, IsStatic: false, new ObjectRef { Address = "0x200", Type = "Shop.Widget" }, MethodNote: null, DynamicMethod: null, NativeFunction: null),
            new DelegateInvocation(1, "0x140", take, IsStatic: true, new ObjectRef { Address = "0x240", Type = "System.Linq.Enumerable+RangeIterator" }, MethodNote: null, DynamicMethod: null, NativeFunction: null),
            new DelegateInvocation(2, "0x180", handler, IsStatic: false, Target: null, MethodNote: null, DynamicMethod: null, NativeFunction: null),
            new DelegateInvocation(3, "0x1c0", null, IsStatic: true, new ObjectRef { Address = "0x2c0", Type = "System.Runtime.CompilerServices.Closure" }, DelegateMethodNote.DynamicMethod, new DynamicMethodRef("0x300", "System.Reflection.Emit.DynamicMethod", "lambda_method1"), NativeFunction: null),
            new DelegateInvocation(4, "0x200", null, IsStatic: null, Target: null, DelegateMethodNote.NativeFunction, DynamicMethod: null, NativeFunction: "0x7f1b766d9d10"),
            new DelegateInvocation(5, "0x240", null, IsStatic: null, Target: null, DelegateMethodNote.NotNamed, DynamicMethod: null, NativeFunction: null),
        ]));

        string markdown = Write(Report(new HeapObject("0x20", "System.EventHandler<System.Decimal>", 56, ObjectGeneration.Gen2)) with { Delegate = calls });

        Assert.Contains("Calls 20,000 methods, in this order, 0 to 5 shown.", markdown, StringComparison.Ordinal);
        Assert.Contains("| # | Method | Target |", markdown, StringComparison.Ordinal);
        Assert.Contains("| 0 | Shop.Widget.OnPriceChanged (Shop.dll) | 0x200 (Shop.Widget) |", markdown, StringComparison.Ordinal);
        Assert.Contains("| 1 | System.Linq.Enumerable.Take (System.Linq.dll), static | 0x240 (System.Linq.Enumerable+RangeIterator), bound as the static method's first argument |", markdown, StringComparison.Ordinal);
        Assert.Contains("| 2 | Shop.Widget.OnPriceChanged (Shop.dll) | none: each call passes the object first |", markdown, StringComparison.Ordinal);
        Assert.Contains(
            "| 3 | lambda\\_method1, emitted at run time by the DynamicMethod 0x300 | 0x2c0 (System.Runtime.CompilerServices.Closure), bound as the static method's first argument |",
            markdown,
            StringComparison.Ordinal);
        Assert.Contains("| 4 | the native function at 0x7f1b766d9d10, called through a stub the runtime made | none |", markdown, StringComparison.Ordinal);
        Assert.Contains("| 5 | not named: the runtime names no method at the code its `_methodPtr` and `_methodPtrAux` fields point to", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("static) |", markdown, StringComparison.Ordinal);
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

    private static ObjectField Field(string name, ObjectValueKind kind, string? value = null, string? address = null, string? objectType = null, StructNote? structNote = null) =>
        new() { Name = name, StoredName = null, DeclaringType = null, Type = null, TypeMethodTable = null, Offset = 8, Token = null, Kind = kind, StructNote = structNote, Value = value, EnumMember = null, Address = address, ObjectType = objectType };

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
        Structs = null,
        Elements = null,
        Text = null,
        Layout = null,
    };

    private static string Write(ObjectReport report)
    {
        using var writer = new StringWriter();
        MarkdownObjectWriter.Write(report, writer);
        return writer.ToString();
    }
}
