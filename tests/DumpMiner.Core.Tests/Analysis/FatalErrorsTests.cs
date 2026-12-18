// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;

namespace DumpMiner.Tests.Analysis;

public sealed class FatalErrorsTests
{
    [Fact]
    public void A_method_that_calls_itself_is_the_recursion()
    {
        string[] stack = ["Shop.Menu.Render", .. Enumerable.Repeat("Shop.Menu.Walk", 40), "Shop.Menu.Build", "Shop.Program.Main"];

        Assert.Equal(["Shop.Menu.Walk"], FatalErrors.Recursion(stack));
    }

    [Fact]
    public void Methods_that_call_each_other_are_named_in_the_order_they_call_each_other()
    {
        // Innermost first: Trail calls Prefix, which calls Trail.
        string[] stack = ["Shop.Category.get_Parent", .. Repeat(["Shop.Breadcrumbs.Prefix", "Shop.Breadcrumbs.Trail"], 20)];

        Assert.Equal(["Shop.Breadcrumbs.Prefix", "Shop.Breadcrumbs.Trail"], FatalErrors.Recursion(stack));
    }

    [Fact]
    public void A_cycle_is_named_the_same_wherever_the_stack_ran_out()
    {
        string[] calls = ["Shop.Tree.Visit", "Shop.Tree.Enter", "Shop.Tree.Visit", "Shop.Tree.Leave"];
        string[][] stacks = [.. Enumerable.Range(0, calls.Length).Select(start => Repeat([.. calls[start..], .. calls[..start]], 10).ToArray())];

        Assert.All(stacks, stack => Assert.Equal(["Shop.Tree.Enter", "Shop.Tree.Visit", "Shop.Tree.Leave"], FatalErrors.Recursion(stack)));
    }

    [Fact]
    public void A_method_that_appears_twice_in_the_cycle_is_listed_once()
    {
        string[] stack = [.. Repeat(["Shop.Tree.Visit", "Shop.Tree.Enter", "Shop.Tree.Visit", "Shop.Tree.Leave"], 10)];

        Assert.Equal(["Shop.Tree.Enter", "Shop.Tree.Visit", "Shop.Tree.Leave"], FatalErrors.Recursion(stack));
    }

    [Fact]
    public void The_cycle_that_repeats_over_the_most_frames_wins_over_a_shorter_run()
    {
        // A short self-recursion at the top, then a long cycle of two methods.
        string[] stack = [.. Enumerable.Repeat("Shop.Log.Format", 3), .. Repeat(["Shop.Json.WriteObject", "Shop.Json.WriteValue"], 30)];

        Assert.Equal(["Shop.Json.WriteObject", "Shop.Json.WriteValue"], FatalErrors.Recursion(stack));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void A_stack_without_a_cycle_that_repeats_three_times_has_no_recursion(int extraRepeats)
    {
        string[] stack = ["Shop.A.One", "Shop.A.Two", .. Repeat(["Shop.B.Three", "Shop.B.Four"], extraRepeats), "Shop.Program.Main"];

        Assert.Empty(FatalErrors.Recursion(stack));
    }

    [Fact]
    public void A_cycle_that_starts_deeper_than_the_innermost_frames_looked_at_is_not_found()
    {
        string[] stack = [.. Enumerable.Range(0, 40).Select(i => $"Shop.Deep.Level{i}"), .. Enumerable.Repeat("Shop.Deep.Recurse", 20)];

        Assert.Empty(FatalErrors.Recursion(stack));
    }

    [Fact]
    public void The_published_limits_of_a_recursion_read_from_return_addresses_match_the_code()
    {
        using var reader = new StreamReader(PublishedSchema.AnalysisReport.Open());

        Assert.Contains(
            $"that the stack holds at least {FatalErrors.MinReadRepeats} times are read, and their methods must repeat in a cycle at least {FatalErrors.MinReadRepeats} times in a row",
            reader.ReadToEnd(),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("(dynamicClass)", "IL_STUB_PInvoke", true)]
    [InlineData(null, "IL_STUB_PInvoke", true)]
    [InlineData("DomainBoundILStubClass", "IL_STUB_PInvoke", true)]
    [InlineData("ILStubClass", "IL_STUB_ReversePInvoke", true)]
    [InlineData("Shop.Pixels", "Clear", false)]
    [InlineData("(dynamicClass)", "lambda_method1", false)]
    public void The_runtime_s_stubs_are_not_taken_for_the_program_s_code(string? type, string method, bool stub) =>
        Assert.Equal(stub, FatalErrors.IsStub(type, method));

    [Theory]
    [InlineData(true, 11u, true)]
    [InlineData(true, 6u, true)]
    [InlineData(true, 4u, true)]
    [InlineData(true, 8u, true)]
    [InlineData(true, 7u, true)]
    [InlineData(true, 5u, false)]
    [InlineData(true, 19u, false)]
    [InlineData(false, 0xc0000005u, true)]
    [InlineData(false, 0xc00000fdu, true)]
    [InlineData(false, 0x80000003u, false)]
    [InlineData(false, 0xe0434352u, false)]
    [InlineData(false, 0xe06d7363u, false)]
    public void Only_the_signals_and_exception_codes_of_a_crash_are_crashes(bool signal, uint code, bool crash) =>
        Assert.Equal(crash, FatalErrors.IsCrash(Record(signal, code)));

    [Fact]
    public void A_dump_without_a_crash_record_shows_no_crash() =>
        Assert.False(FatalErrors.IsCrash(CrashRecord.Unknown));

    [Theory]
    [InlineData("System.StackOverflowException", 0, true)]
    [InlineData("System.ExecutionEngineException", 0, true)]
    [InlineData("System.StackOverflowException", 3, false)]
    [InlineData("System.InvalidOperationException", 0, false)]
    public void The_runtimes_own_exception_is_one_it_never_threw(string type, int frameCount, bool own)
    {
        var exception = new ExceptionDetail { Address = "0x10", Type = type, HResult = 0, Frames = [], FrameCount = frameCount, FrameCountIsLowerBound = false };

        Assert.Equal(own, FatalErrors.IsRuntimesOwn(exception));
    }

    [Theory]
    [InlineData(true, 11u, "signal 11 (SIGSEGV, an access to memory it may not touch)")]
    [InlineData(true, 6u, "signal 6 (SIGABRT, an abort)")]
    [InlineData(true, 31u, "signal 31")]
    [InlineData(false, 0xc0000005u, "exception 0xc0000005 (an access violation)")]
    [InlineData(false, 0xc00000fdu, "exception 0xc00000fd (a stack overflow)")]
    [InlineData(false, 0xc0000409u, "exception 0xc0000409 (a fail-fast, raised to end the process at once)")]
    [InlineData(false, 0x80000003u, "exception 0x80000003")]
    public void A_crash_is_named_with_what_its_code_means(bool signal, uint code, string expected) =>
        Assert.Equal(expected, CrashText.Describe(Record(signal, code)));

    [Theory]
    [InlineData(11u, 1, 0xcul, "signal 11 (SIGSEGV, an access to memory it may not touch), accessing address 0xc, near 0, as through a null pointer")]
    [InlineData(11u, 1, 0x0ul, "signal 11 (SIGSEGV, an access to memory it may not touch), accessing address 0x0, a null pointer")]
    [InlineData(11u, 1, 0xdeadbee8ul, "signal 11 (SIGSEGV, an access to memory it may not touch), accessing address 0xdeadbee8, where no memory is mapped")]
    [InlineData(11u, 2, 0x7f0000001000ul, "signal 11 (SIGSEGV, an access to memory it may not touch), accessing address 0x7f0000001000, which it may not access that way")]
    [InlineData(7u, 1, 0x7f0000001001ul, "signal 7 (SIGBUS, an access to memory that cannot be used as asked), accessing address 0x7f0000001001, which is not aligned as the instruction needs")]
    [InlineData(7u, 2, 0x7f0000001000ul, "signal 7 (SIGBUS, an access to memory that cannot be used as asked), accessing address 0x7f0000001000, where no memory backs the mapping, as past the end of a mapped file")]
    public void A_signal_s_fault_names_the_address_and_why_it_could_not_be_accessed(uint signal, int code, ulong address, string expected) =>
        Assert.Equal(expected, CrashText.DescribeFault(new CrashRecord(CrashRecordKind.Signal, 1, signal) { SignalCode = code, FaultAddress = address }));

    [Theory]
    [InlineData(7u, -6, "signal 7 (SIGBUS, an access to memory that cannot be used as asked), sent by a process rather than raised by a fault")]
    [InlineData(11u, 0, "signal 11 (SIGSEGV, an access to memory it may not touch), sent by a process rather than raised by a fault")]
    [InlineData(6u, -6, "signal 6 (SIGABRT, an abort)")]
    public void A_signal_that_a_process_sent_says_so_but_an_abort_does_not_need_to(uint signal, int code, string expected) =>
        Assert.Equal(expected, CrashText.DescribeFault(new CrashRecord(CrashRecordKind.Signal, 1, signal) { SignalCode = code }));

    [Theory]
    [InlineData(FaultAccess.Read, 0x10ul, "exception 0xc0000005 (an access violation), reading address 0x10, near 0, as through a null pointer")]
    [InlineData(FaultAccess.Write, 0x7ffb00001000ul, "exception 0xc0000005 (an access violation), writing to address 0x7ffb00001000")]
    [InlineData(FaultAccess.Execute, 0x7ffb00001000ul, "exception 0xc0000005 (an access violation), running code at address 0x7ffb00001000")]
    public void An_access_violation_names_how_and_where_it_accessed_memory(FaultAccess access, ulong address, string expected) =>
        Assert.Equal(expected, CrashText.DescribeFault(new CrashRecord(CrashRecordKind.Exception, 1, 0xc0000005) { FaultAddress = address, Access = access }));

    [Fact]
    public void A_crash_without_a_fault_address_is_named_as_before() =>
        Assert.Equal("exception 0xc0000409 (a fail-fast, raised to end the process at once)", CrashText.DescribeFault(Record(signal: false, 0xc0000409)));

    [Fact]
    public void An_address_no_process_can_use_is_the_one_the_instruction_used_not_the_all_ones_windows_records()
    {
        var record = new CrashRecord(CrashRecordKind.Exception, 1, 0xc0000005) { FaultAddress = ulong.MaxValue, Access = FaultAccess.Read };

        Assert.Equal(
            "exception 0xc0000005 (an access violation), writing to address 0xdeadbeefdeadbeef, which no process can use: a pointer that holds garbage",
            CrashText.DescribeFault(record, Detail("0xdeadbeefdeadbeef", FaultAddressKind.NonCanonical, OperandAccess.Write)));
    }

    [Fact]
    public void A_signal_without_an_address_takes_the_one_the_instruction_used_and_how()
    {
        var record = new CrashRecord(CrashRecordKind.Signal, 1, 11) { SignalCode = 0x80 };

        Assert.Equal(
            "signal 11 (SIGSEGV, an access to memory it may not touch), reading address 0xdeadbeefdeadbefb, which no process can use: a pointer that holds garbage",
            CrashText.DescribeFault(record, Detail("0xdeadbeefdeadbefb", FaultAddressKind.NonCanonical, OperandAccess.Read)));
    }

    [Fact]
    public void A_record_s_address_and_access_stand_and_the_memory_map_says_what_is_there()
    {
        var record = new CrashRecord(CrashRecordKind.Exception, 1, 0xc0000005) { FaultAddress = 0x1ff803b0000, Access = FaultAccess.Write };

        Assert.Equal(
            "exception 0xc0000005 (an access violation), writing to address 0x1ff803b0000, memory the dump shows read-only",
            CrashText.DescribeFault(record, Detail("0x1ff803b0000", FaultAddressKind.ReadOnly, OperandAccess.Write) with
            {
                Address = new FaultAddress { Address = "0x1ff803b0000", Kind = FaultAddressKind.ReadOnly, From = FaultAddressSource.Record, Meanings = [], Protection = "r--" },
            }));
    }

    [Fact]
    public void A_control_flow_guard_check_names_the_call_target_not_the_guard_s_bitmap()
    {
        var record = new CrashRecord(CrashRecordKind.Exception, 1, 0xc0000005) { FaultAddress = 0x7df541258d10, Access = FaultAccess.Read };

        Assert.Equal(
            "exception 0xc0000005 (an access violation), in Windows Control Flow Guard's check of a call to 0x1234560, where no code was ever loaded",
            CrashText.DescribeFault(record, Detail("0x7df541258d10", FaultAddressKind.Reserved, OperandAccess.Read) with { GuardCheckedTarget = "0x1234560" }));
    }

    // What the registers show of a fault at an address the instruction computed, through its one memory operand.
    private static NativeFault Detail(string address, FaultAddressKind kind, OperandAccess access) => new()
    {
        RegistersFrom = SavedContextSource.SignalFrame,
        ContextAddress = "0x7f67877c5300",
        Instruction = new FaultInstruction { Address = "0x7f22160a706d", Bytes = "48890a", Text = "mov qword ptr [rdx], rcx", CodeFrom = CodeSource.Dump },
        Operands = [new FaultOperand { Text = "qword ptr [rdx]", Address = address, Size = 8, Access = access, Registers = [new RegisterValue("rdx", address)], Faulted = true }],
        Address = new FaultAddress { Address = address, Kind = kind, From = FaultAddressSource.Instruction, Meanings = [], Protection = null },
        Registers = [],
        PointerOrigin = null,
        Call = null,
        GuardCheckedTarget = null,
        Explanation = [],
        Limits = [],
    };

    private static CrashRecord Record(bool signal, uint code) => new(signal ? CrashRecordKind.Signal : CrashRecordKind.Exception, OSThreadId: 1, Code: code);

    private static IEnumerable<string> Repeat(string[] cycle, int times) => Enumerable.Repeat(cycle, times).SelectMany(c => c);
}
