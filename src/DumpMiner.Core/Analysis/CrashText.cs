// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Dumps;

namespace DumpMiner.Analysis;

/// <summary>How rules name what a dump's crash record says, so every rule names a crash the same way.</summary>
internal static class CrashText
{
    private const ulong NullPage = 0x10000;
    private const uint SigAbrt = 6;

    /// <summary>The signal or the exception code with its meaning, such as "signal 11 (SIGSEGV, an access to memory it may not touch)".</summary>
    public static string Describe(CrashRecord crash) => crash.Kind == CrashRecordKind.Signal
        ? string.Create(CultureInfo.InvariantCulture, $"signal {crash.Code}{SignalName(crash.Code)}")
        : $"exception {ExceptionCode(crash.Code)}{ExceptionName(crash.Code)}";

    /// <summary>
    /// <see cref="Describe"/> with the memory the faulting instruction accessed, where the record gives it: "signal 11
    /// (SIGSEGV, an access to memory it may not touch), accessing address 0xc, near 0, as through a null pointer" (at 0, "a null pointer"); or,
    /// for a signal other than SIGABRT that a process sent, such as with kill, that no fault raised it.
    /// </summary>
    public static string DescribeFault(CrashRecord crash)
    {
        if (crash is { Kind: CrashRecordKind.Signal, SignalCode: <= 0 } && crash.Code != SigAbrt)
        {
            // kill, tgkill or raise: a fault signal that no instruction raised, which abort does for SIGABRT.
            return $"{Describe(crash)}, sent by a process rather than raised by a fault";
        }

        if (crash.FaultAddress is not { } address)
        {
            return Describe(crash);
        }

        string verb = crash.Access switch
        {
            FaultAccess.Read => "reading",
            FaultAccess.Write => "writing to",
            FaultAccess.Execute => "running code at",
            _ => "accessing",
        };
        string why = (address, crash.Kind, crash.Code, crash.SignalCode) switch
        {
            // No memory is ever mapped in the first 64 KiB, on Linux by default and on Windows at all.
            (0, _, _, _) => ", a null pointer",
            ( < NullPage, _, _, _) => ", near 0, as through a null pointer",
            (_, CrashRecordKind.Signal, 11, 1) => ", where no memory is mapped",
            (_, CrashRecordKind.Signal, 11, 2) => ", which it may not access that way",
            (_, CrashRecordKind.Signal, 7, 1) => ", which is not aligned as the instruction needs",
            (_, CrashRecordKind.Signal, 7, 2) => ", where no memory backs the mapping, as past the end of a mapped file",
            _ => string.Empty,
        };
        return $"{Describe(crash)}, {verb} address {Hex.Address(address)}{why}";
    }

    /// <summary>The thread in hex, as the thread views and debuggers show OS thread IDs: "OS thread 0x3b41".</summary>
    public static string OSThread(uint id) => string.Create(CultureInfo.InvariantCulture, $"OS thread 0x{id:x}");

    /// <summary>The exception code in hex, such as "0xc0000005".</summary>
    public static string ExceptionCode(uint code) => string.Create(CultureInfo.InvariantCulture, $"0x{code:x8}");

    // The signals that end a process and have the same number on Linux and macOS; the runtime raises SIGABRT for an
    // unhandled exception.
    private static string SignalName(uint signal) => signal switch
    {
        4 => " (SIGILL, an illegal instruction)",
        6 => " (SIGABRT, an abort)",
        7 => " (SIGBUS, an access to memory that cannot be used as asked)",
        8 => " (SIGFPE, an arithmetic error)",
        11 => " (SIGSEGV, an access to memory it may not touch)",
        _ => string.Empty,
    };

    // The Windows exception codes a crash is most often written for.
    private static string ExceptionName(uint code) => code switch
    {
        0xc0000005 => " (an access violation)",
        0xc000001d => " (an illegal instruction)",
        0xc0000094 => " (an integer division by zero)",
        0xc00000fd => " (a stack overflow)",
        0xc0000374 => " (a damaged native heap)",
        0xc0000409 => " (a fail-fast, raised to end the process at once)",
        0xe0434352 => " (a managed exception)",
        _ => string.Empty,
    };
}
