// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Dumps;

namespace DumpMiner.Analysis;

/// <summary>How rules name what a dump's crash record says, so every rule names a crash the same way.</summary>
internal static class CrashText
{
    /// <summary>The signal or the exception code with its meaning, such as "signal 11 (SIGSEGV, an access to memory it may not touch)".</summary>
    public static string Describe(CrashRecord crash) => crash.Kind == CrashRecordKind.Signal
        ? string.Create(CultureInfo.InvariantCulture, $"signal {crash.Code}{SignalName(crash.Code)}")
        : $"exception {ExceptionCode(crash.Code)}{ExceptionName(crash.Code)}";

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
