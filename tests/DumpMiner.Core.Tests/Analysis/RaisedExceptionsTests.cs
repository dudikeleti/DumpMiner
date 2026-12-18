// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;

namespace DumpMiner.Tests.Analysis;

public sealed class RaisedExceptionsTests
{
    private static readonly NativeCodeLocation ThrowSite = new() { Address = "0x7ffa82581045", Module = "orders.dll", Function = "Checkout", Offset = 0x45, InRuntime = false };

    [Fact]
    public void A_cplusplus_exception_is_named_by_its_type_and_the_standard_type_it_derives_from()
    {
        var record = new CrashRecord(CrashRecordKind.Exception, 1, 0xe06d7363);

        Assert.Equal(
            "exception 0xe06d7363 (a C++ exception) of type OrderError (a std::runtime_error)",
            CrashText.DescribeFault(record, Fault(Thrown(["OrderError", "std::runtime_error", "std::exception"], ThrowSite))));
        Assert.Equal(
            "exception 0xe06d7363 (a C++ exception) of type std::bad_alloc",
            CrashText.DescribeFault(record, Fault(Thrown(["std::bad_alloc", "std::exception"], ThrowSite))));
        Assert.Equal(
            "exception 0xe06d7363 (a C++ exception) of type int, thrown by orders.dll",
            CrashText.DescribeFault(record, Fault(Thrown(["int"], thrownAt: null))));
        Assert.Equal(
            "exception 0xe06d7363 (a C++ exception), thrown by orders.dll",
            CrashText.DescribeFault(record, Fault(Thrown([], thrownAt: null))));
    }

    [Fact]
    public void A_fail_fast_is_named_by_its_reason()
    {
        var record = new CrashRecord(CrashRecordKind.Exception, 1, 0xc0000409);

        Assert.Equal(
            "exception 0xc0000409 (a fail-fast, raised to end the process at once), reason 2 (FAST_FAIL_STACK_COOKIE_CHECK_FAILURE: a buffer on the stack overran)",
            CrashText.DescribeFault(record, Fault(null) with { FailFast = new FailFastReason { Code = 2, Name = "FAST_FAIL_STACK_COOKIE_CHECK_FAILURE" } }));
        Assert.Equal(
            "exception 0xc0000409 (a fail-fast, raised to end the process at once), reason 22 (FAST_FAIL_CRYPTO_LIBRARY)",
            CrashText.DescribeFault(record, Fault(null) with { FailFast = new FailFastReason { Code = 22, Name = "FAST_FAIL_CRYPTO_LIBRARY" } }));
        Assert.Equal(
            "exception 0xc0000409 (a fail-fast, raised to end the process at once), reason 999 (a code this version does not know)",
            CrashText.DescribeFault(record, Fault(null) with { FailFast = new FailFastReason { Code = 999, Name = null } }));
    }

    [Theory]
    [InlineData(0, "FAST_FAIL_LEGACY_GS_VIOLATION")]
    [InlineData(2, "FAST_FAIL_STACK_COOKIE_CHECK_FAILURE")]
    [InlineData(5, "FAST_FAIL_INVALID_ARG")]
    [InlineData(7, "FAST_FAIL_FATAL_APP_EXIT")]
    [InlineData(10, "FAST_FAIL_GUARD_ICALL_CHECK_FAILURE")]
    [InlineData(77, "FAST_FAIL_KERNEL_POINTER_EXPECTED")]
    [InlineData(0xFFFFFFFF, "FAST_FAIL_INVALID_FAST_FAIL_CODE")]
    [InlineData(15, null)]
    public void A_fail_fast_reason_has_its_sdk_name(long code, string? name) => Assert.Equal(name, FailFastCodes.Name(code));

    [Fact]
    public void A_damaged_heap_is_named_by_what_the_heap_reported()
    {
        var record = new CrashRecord(CrashRecordKind.Exception, 1, 0xc0000374);
        var failure = new HeapFailure { Type = "HEAP_FAILURE_BLOCK_NOT_BUSY", Heap = "0x2d5930d0000", Block = "0x2d5930d0850", BlockBefore = null, BlockAfter = null };

        Assert.Equal("exception 0xc0000374 (a damaged native heap)", CrashText.DescribeFault(record));
        Assert.Equal("exception 0xc0000374 (a damaged native heap), reported by the heap as HEAP_FAILURE_BLOCK_NOT_BUSY", CrashText.DescribeFault(record, Fault(null) with { HeapFailure = failure }));
    }

    [Theory]
    [InlineData(6u, "HEAP_FAILURE_BUFFER_OVERRUN")]
    [InlineData(8u, "HEAP_FAILURE_BLOCK_NOT_BUSY")]
    [InlineData(99u, "failure type 99")]
    public void A_heap_failure_type_has_the_name_the_debugger_gives_it(uint type, string name) => Assert.Equal(name, RaisedExceptions.HeapFailureName(type));

    [Fact]
    public void A_fail_fast_and_a_damaged_heap_end_the_process_but_a_cplusplus_exception_may_be_caught()
    {
        Assert.True(RaisedExceptions.EndsProcess(new CrashRecord(CrashRecordKind.Exception, 1, 0xc0000409)));
        Assert.True(RaisedExceptions.EndsProcess(new CrashRecord(CrashRecordKind.Exception, 1, 0xc0000374)));
        Assert.False(RaisedExceptions.EndsProcess(new CrashRecord(CrashRecordKind.Exception, 1, 0xe06d7363)));
        Assert.False(RaisedExceptions.EndsProcess(new CrashRecord(CrashRecordKind.Signal, 1, 6)));
        Assert.False(FatalErrors.IsCrash(new CrashRecord(CrashRecordKind.Exception, 1, 0xe06d7363)));
        Assert.True(FatalErrors.IsCxx(new CrashRecord(CrashRecordKind.Exception, 1, 0xe06d7363)));
    }

    [Fact]
    public void An_unhandled_cplusplus_exception_says_what_was_thrown_where_and_what_could_have_caught_it()
    {
        List<string> explanation = [];
        List<string> limits = [];

        RaisedExceptions.ExplainCxx(Thrown(["OrderError", "std::runtime_error", "std::exception"], ThrowSite), noHandler: true, fromStack: false, explanation, limits);

        Assert.Equal(
        [
            "C++ code in orders.dll threw an exception of type OrderError, at orders.dll!Checkout+0x45.",
            "A catch clause for any of OrderError, std::runtime_error or std::exception would have caught it.",
            "No catch clause took it: Windows found no handler and called its UnhandledExceptionFilter, which ends the process.",
        ], explanation);
        Assert.Equal(["The thrown object, at 0x2a1f6e0, is a std::exception, but the dump does not hold its message, or the memory there no longer holds text."], limits);
    }

    [Fact]
    public void A_cplusplus_exception_read_from_the_stack_says_so_and_why_the_throw_is_not_on_it()
    {
        List<string> explanation = [];
        List<string> limits = [];

        RaisedExceptions.ExplainCxx(Thrown(["int"], thrownAt: null) with { Message = null }, noHandler: true, fromStack: true, explanation, limits);

        Assert.StartsWith("The dump file records no exception", explanation[0], StringComparison.Ordinal);
        Assert.StartsWith("C++ code in orders.dll threw an exception of type int. The thread's stack no longer holds the frames that threw it", explanation[1], StringComparison.Ordinal);
        Assert.Empty(limits);
    }

    [Fact]
    public void A_cplusplus_exception_whose_throw_information_is_not_in_the_dump_says_why_its_type_is_not_known()
    {
        List<string> explanation = [];
        List<string> limits = [];

        RaisedExceptions.ExplainCxx(Thrown([], ThrowSite), noHandler: false, fromStack: false, explanation, limits);

        Assert.Equal(["C++ code in orders.dll threw an exception, at orders.dll!Checkout+0x45."], explanation);
        Assert.StartsWith("The throw information in orders.dll could not be read", Assert.Single(limits), StringComparison.Ordinal);
    }

    [Fact]
    public void A_fail_fast_without_frames_names_its_reason_and_that_the_runtime_writes_no_dump()
    {
        List<string> explanation = [];
        List<string> limits = [];
        var record = new CrashRecord(CrashRecordKind.Exception, 1, 0xc0000409) { Parameters = [5], InstructionAddress = 0x7ffa825e0040 };

        FailFastReason? reason = RaisedExceptions.ExplainFailFast(record, "ucrtbase.dll!_invoke_watson+0x18", [], explanation, limits);

        Assert.Equal(new FailFastReason { Code = 5, Name = "FAST_FAIL_INVALID_ARG" }, reason);
        Assert.StartsWith("The code at ucrtbase.dll!_invoke_watson+0x18 ended the process at once with a fail-fast, reason 5 (FAST_FAIL_INVALID_ARG): the check found an argument that a C runtime function rejects", explanation[0], StringComparison.Ordinal);
        Assert.StartsWith("Windows ends a process that fails fast without running any exception handler", explanation[^1], StringComparison.Ordinal);
        Assert.Empty(limits);
    }

    [Fact]
    public void A_fail_fast_without_a_reason_says_which_check_failed_is_not_known()
    {
        List<string> explanation = [];
        List<string> limits = [];

        Assert.Null(RaisedExceptions.ExplainFailFast(new CrashRecord(CrashRecordKind.Exception, 1, 0xc0000409), null, [], explanation, limits));
        Assert.Equal("Native code ended the process at once with a fail-fast.", explanation[0]);
        Assert.Equal(["The record holds no reason code, so which check failed is not known."], limits);
    }

    private static CxxThrow Thrown(IReadOnlyList<string> types, NativeCodeLocation? thrownAt) => new()
    {
        Types = types,
        Message = null,
        Module = "orders.dll",
        ThrownAt = thrownAt,
        ObjectAddress = "0x2a1f6e0",
    };

    private static NativeFault Fault(CxxThrow? thrown) => new()
    {
        RegistersFrom = null,
        ContextAddress = null,
        Instruction = null,
        Operands = [],
        Address = null,
        Registers = [],
        PointerOrigin = null,
        Call = null,
        GuardCheckedTarget = null,
        Explanation = [],
        Limits = [],
        CxxException = thrown,
    };
}
