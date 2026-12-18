// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>
/// The reason codes of a fail-fast (exception 0xc0000409), which code passes to <c>__fastfail</c> and Windows records as
/// the exception's first parameter, as the Windows SDK's winnt.h names them.
/// </summary>
internal static class FailFastCodes
{
    /// <summary>A buffer on the stack was overrun: the check of a function's stack cookie failed as it returned.</summary>
    public const long StackCookieCheckFailure = 2;

    private static readonly Dictionary<long, string> Names = new()
    {
        [0] = "FAST_FAIL_LEGACY_GS_VIOLATION",
        [1] = "FAST_FAIL_VTGUARD_CHECK_FAILURE",
        [2] = "FAST_FAIL_STACK_COOKIE_CHECK_FAILURE",
        [3] = "FAST_FAIL_CORRUPT_LIST_ENTRY",
        [4] = "FAST_FAIL_INCORRECT_STACK",
        [5] = "FAST_FAIL_INVALID_ARG",
        [6] = "FAST_FAIL_GS_COOKIE_INIT",
        [7] = "FAST_FAIL_FATAL_APP_EXIT",
        [8] = "FAST_FAIL_RANGE_CHECK_FAILURE",
        [9] = "FAST_FAIL_UNSAFE_REGISTRY_ACCESS",
        [10] = "FAST_FAIL_GUARD_ICALL_CHECK_FAILURE",
        [11] = "FAST_FAIL_GUARD_WRITE_CHECK_FAILURE",
        [12] = "FAST_FAIL_INVALID_FIBER_SWITCH",
        [13] = "FAST_FAIL_INVALID_SET_OF_CONTEXT",
        [14] = "FAST_FAIL_INVALID_REFERENCE_COUNT",
        [18] = "FAST_FAIL_INVALID_JUMP_BUFFER",
        [19] = "FAST_FAIL_MRDATA_MODIFIED",
        [20] = "FAST_FAIL_CERTIFICATION_FAILURE",
        [21] = "FAST_FAIL_INVALID_EXCEPTION_CHAIN",
        [22] = "FAST_FAIL_CRYPTO_LIBRARY",
        [23] = "FAST_FAIL_INVALID_CALL_IN_DLL_CALLOUT",
        [24] = "FAST_FAIL_INVALID_IMAGE_BASE",
        [25] = "FAST_FAIL_DLOAD_PROTECTION_FAILURE",
        [26] = "FAST_FAIL_UNSAFE_EXTENSION_CALL",
        [27] = "FAST_FAIL_DEPRECATED_SERVICE_INVOKED",
        [28] = "FAST_FAIL_INVALID_BUFFER_ACCESS",
        [29] = "FAST_FAIL_INVALID_BALANCED_TREE",
        [30] = "FAST_FAIL_INVALID_NEXT_THREAD",
        [31] = "FAST_FAIL_GUARD_ICALL_CHECK_SUPPRESSED",
        [32] = "FAST_FAIL_APCS_DISABLED",
        [33] = "FAST_FAIL_INVALID_IDLE_STATE",
        [34] = "FAST_FAIL_MRDATA_PROTECTION_FAILURE",
        [35] = "FAST_FAIL_UNEXPECTED_HEAP_EXCEPTION",
        [36] = "FAST_FAIL_INVALID_LOCK_STATE",
        [37] = "FAST_FAIL_GUARD_JUMPTABLE",
        [38] = "FAST_FAIL_INVALID_LONGJUMP_TARGET",
        [39] = "FAST_FAIL_INVALID_DISPATCH_CONTEXT",
        [40] = "FAST_FAIL_INVALID_THREAD",
        [41] = "FAST_FAIL_INVALID_SYSCALL_NUMBER",
        [42] = "FAST_FAIL_INVALID_FILE_OPERATION",
        [43] = "FAST_FAIL_LPAC_ACCESS_DENIED",
        [44] = "FAST_FAIL_GUARD_SS_FAILURE",
        [45] = "FAST_FAIL_LOADER_CONTINUITY_FAILURE",
        [46] = "FAST_FAIL_GUARD_EXPORT_SUPPRESSION_FAILURE",
        [47] = "FAST_FAIL_INVALID_CONTROL_STACK",
        [48] = "FAST_FAIL_SET_CONTEXT_DENIED",
        [49] = "FAST_FAIL_INVALID_IAT",
        [50] = "FAST_FAIL_HEAP_METADATA_CORRUPTION",
        [51] = "FAST_FAIL_PAYLOAD_RESTRICTION_VIOLATION",
        [52] = "FAST_FAIL_LOW_LABEL_ACCESS_DENIED",
        [53] = "FAST_FAIL_ENCLAVE_CALL_FAILURE",
        [54] = "FAST_FAIL_UNHANDLED_LSS_EXCEPTON",
        [55] = "FAST_FAIL_ADMINLESS_ACCESS_DENIED",
        [56] = "FAST_FAIL_UNEXPECTED_CALL",
        [57] = "FAST_FAIL_CONTROL_INVALID_RETURN_ADDRESS",
        [58] = "FAST_FAIL_UNEXPECTED_HOST_BEHAVIOR",
        [59] = "FAST_FAIL_FLAGS_CORRUPTION",
        [60] = "FAST_FAIL_VEH_CORRUPTION",
        [61] = "FAST_FAIL_ETW_CORRUPTION",
        [62] = "FAST_FAIL_RIO_ABORT",
        [63] = "FAST_FAIL_INVALID_PFN",
        [64] = "FAST_FAIL_GUARD_ICALL_CHECK_FAILURE_XFG",
        [65] = "FAST_FAIL_CAST_GUARD",
        [66] = "FAST_FAIL_HOST_VISIBILITY_CHANGE",
        [67] = "FAST_FAIL_KERNEL_CET_SHADOW_STACK_ASSIST",
        [68] = "FAST_FAIL_PATCH_CALLBACK_FAILED",
        [69] = "FAST_FAIL_NTDLL_PATCH_FAILED",
        [70] = "FAST_FAIL_INVALID_FLS_DATA",
        [71] = "FAST_FAIL_ASAN_ERROR",
        [72] = "FAST_FAIL_CLR_EXCEPTION_AOT",
        [73] = "FAST_FAIL_POINTER_AUTH_INVALID_RETURN_ADDRESS",
        [74] = "FAST_FAIL_INVALID_THREAD_STATE",
        [75] = "FAST_FAIL_CORRUPT_WOW64_STATE",
        [76] = "FAST_FAIL_INVALID_EXTENDED_STATE",
        [77] = "FAST_FAIL_KERNEL_POINTER_EXPECTED",
        [0xFFFFFFFF] = "FAST_FAIL_INVALID_FAST_FAIL_CODE",
    };

    /// <summary>The code's name, such as <c>FAST_FAIL_STACK_COOKIE_CHECK_FAILURE</c>; null for a code not in the SDK.</summary>
    public static string? Name(long code) => Names.GetValueOrDefault(code);

    /// <summary>What the failed check found, in a few words: "a buffer on the stack overran"; null for a code whose name alone says it.</summary>
    public static string? Short(long code) => code switch
    {
        StackCookieCheckFailure => "a buffer on the stack overran",
        3 => "a damaged linked list",
        5 => "a C runtime function rejected an argument",
        7 => "the program ended itself, as abort does",
        10 or 64 => "a call to an address that is not a function",
        14 => "a damaged reference count",
        50 => "a damaged heap",
        57 => "an overwritten return address",
        _ => null,
    };

    /// <summary>
    /// What the failed check found, as a phrase that follows "the check found": "a buffer on the stack overrun, ...".
    /// Null for a code whose meaning is not given, which its name alone then says.
    /// </summary>
    public static string? Meaning(long code) => code switch
    {
        1 => "a C++ object's virtual function table that failed its guard check: the object was freed or overwritten",
        StackCookieCheckFailure => "a buffer on the stack overrun: a function wrote past the end of a local array, over the value that guards its return address, which the check compares as the function returns",
        3 => "a linked list entry whose links were damaged, as Windows saw when it added or removed an entry: the memory of the list was overwritten or freed",
        4 => "a stack pointer outside the thread's stack",
        5 => "an argument that a C runtime function rejects, such as a buffer too small for strcpy_s or a null pointer, after which the C runtime's invalid parameter handler ended the process",
        6 => "the stack check value in use before the program set it up",
        7 => "a request to end the program: the C runtime's abort ends a process this way, as after a failed assert or a call to std::terminate",
        8 => "an index out of its range",
        10 or 64 => "an indirect call to an address that Control Flow Guard does not list as a function: a function pointer or a virtual function table that was overwritten, freed or never set",
        14 => "a reference count that fell below zero or overflowed: an object was released more often than it was referenced",
        18 => "a jump buffer that longjmp was given and that was overwritten",
        38 => "a longjmp to a place that Control Flow Guard does not allow",
        50 => "the heap's own bookkeeping damaged: code wrote past the end of a heap block, freed a block twice, or used one after freeing it",
        57 => "a return address on the stack that differs from the copy the processor's shadow stack keeps: the stack was overwritten",
        71 => "a memory error that AddressSanitizer found and reported to the program's error output",
        _ => null,
    };
}
