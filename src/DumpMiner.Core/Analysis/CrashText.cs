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
    /// <param name="crash">The crash record.</param>
    /// <param name="detail">What the saved registers show of the fault: the decoded instruction names the address and the access when the record does not, and says what the address is.</param>
    public static string DescribeFault(CrashRecord crash, NativeFault? detail = null)
    {
        if (crash is { Kind: CrashRecordKind.Signal, SignalCode: <= 0 } && crash.Code != SigAbrt)
        {
            // kill, tgkill or raise: a fault signal that no instruction raised, which abort does for SIGABRT.
            return $"{Describe(crash)}, sent by a process rather than raised by a fault";
        }

        if (detail?.CxxException is { } thrown)
        {
            return $"{Describe(crash)}{Thrown(thrown)}";
        }

        if (detail?.FailFast is { } reason)
        {
            string name = reason.Name ?? "a code this version does not know";
            return FailFastCodes.Short(reason.Code) is { } what
                ? string.Create(CultureInfo.InvariantCulture, $"{Describe(crash)}, reason {reason.Code} ({name}: {what})")
                : string.Create(CultureInfo.InvariantCulture, $"{Describe(crash)}, reason {reason.Code} ({name})");
        }

        if (detail?.HeapFailure is { } failure)
        {
            return $"{Describe(crash)}, reported by the heap as {failure.Type}";
        }

        // The guard's bitmap is not what the program accessed: the call target it checked is.
        if (detail?.GuardCheckedTarget is { } target)
        {
            return $"{Describe(crash)}, in Windows Control Flow Guard's check of a call to {target}, where no code was ever loaded";
        }

        // The decoded instruction names the address when the record gives none, or gives the all-ones address Windows
        // records for one that no process can use; then the record's access is not the instruction's either.
        FaultAddress? fault = detail?.Address;
        ulong? decoded = fault is { From: FaultAddressSource.Instruction } ? ulong.Parse(fault.Address.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) : null;
        if ((decoded ?? crash.FaultAddress) is not { } address)
        {
            return Describe(crash);
        }

        // The faulting operand says how it accessed the memory when the record does not.
        FaultAccess? access = (decoded is null ? crash.Access : null) ?? detail?.Operands.FirstOrDefault(o => o.Faulted)?.Access switch
        {
            OperandAccess.Read => FaultAccess.Read,
            OperandAccess.Write or OperandAccess.ReadWrite => FaultAccess.Write,
            _ => null,
        };
        string verb = access switch
        {
            FaultAccess.Read => "reading",
            FaultAccess.Write => "writing to",
            FaultAccess.Execute => "running code at",
            _ => "accessing",
        };
        string why = (address, crash.Kind, crash.Code, crash.SignalCode, fault?.Kind) switch
        {
            // No memory is ever mapped in the first 64 KiB, on Linux by default and on Windows at all.
            (0, _, _, _, _) => ", a null pointer",
            ( < NullPage, _, _, _, _) => ", near 0, as through a null pointer",
            (_, _, _, _, FaultAddressKind.NonCanonical) => ", which no process can use: a pointer that holds garbage",
            (_, _, _, _, FaultAddressKind.StackGuard) => ", past the end of the thread's stack: a stack overflow",
            (_, CrashRecordKind.Signal, 11, 1, _) or (_, _, _, _, FaultAddressKind.NotMapped) => ", where no memory is mapped",
            (_, _, _, _, FaultAddressKind.Reserved) => ", which is reserved but not committed",
            (_, _, _, _, FaultAddressKind.ReadOnly) => ", memory the dump shows read-only",
            (_, _, _, _, FaultAddressKind.NotExecutable) => ", memory the dump shows holding data, not code",
            (_, CrashRecordKind.Signal, 11, 2, _) => ", which it may not access that way",
            (_, CrashRecordKind.Signal, 7, 1, _) => ", which is not aligned as the instruction needs",
            (_, CrashRecordKind.Signal, 7, 2, _) => ", where no memory backs the mapping, as past the end of a mapped file",
            _ => string.Empty,
        };
        return $"{Describe(crash)}, {verb} address {Hex.Address(address)}{why}";
    }

    // " of type OrderError (a std::runtime_error)": the thrown type, and the first type of the standard library it derives
    // from; and the module that threw it when the stack no longer shows where.
    private static string Thrown(CxxThrow thrown)
    {
        string? standard = thrown.Types.Skip(1).FirstOrDefault(b => b.StartsWith("std::", StringComparison.Ordinal));
        string type = thrown.Types switch
        {
            [] => string.Empty,
            [var first, ..] when standard is not null && !first.StartsWith("std::", StringComparison.Ordinal) => $" of type {first} (a {standard})",
            [var first, ..] => $" of type {first}",
        };
        return thrown.ThrownAt is null ? $"{type}, thrown by {thrown.Module}" : type;
    }

    /// <summary>What a sentence says of a thread whose exception a damaged dump lost, after its name and a comma.</summary>
    public const string HeldLostException = "which held an exception that the dump lost, most likely the one that ended the process";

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
        0xe06d7363 => " (a C++ exception)",
        _ => string.Empty,
    };
}
