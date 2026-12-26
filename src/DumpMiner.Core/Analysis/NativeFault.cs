// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Serialization;

namespace DumpMiner.Analysis;

/// <summary>
/// What the registers of native code that faulted show of the fault: the instruction, the memory it accessed and through
/// which registers, what the address it could not access is, and why any of it could not be read. Each part is read from
/// the dump and decoded, never guessed: what <c>explanation</c> infers rather than reads says so.
/// </summary>
public sealed record NativeFault
{
    /// <summary>
    /// Where the faulting code's registers were read: the exception record and the <c>CONTEXT</c> that Windows saved on the
    /// thread's stack when it dispatched the exception, the Linux signal frame, or the thread context that a minidump's
    /// exception record points to. Null when none was found.
    /// </summary>
    public required SavedContextSource? RegistersFrom { get; init; }

    /// <summary>The address on the thread's stack of the saved registers, the <c>CONTEXT</c> or the <c>ucontext</c>, in hex; null when they were not read from the stack.</summary>
    public required string? ContextAddress { get; init; }

    /// <summary>The instruction that faulted, decoded; null when its code could not be read, or it is not an instruction.</summary>
    public required FaultInstruction? Instruction { get; init; }

    /// <summary>The memory the instruction accesses, each operand with its address computed from the saved registers; empty when it accesses none or was not decoded.</summary>
    public required IReadOnlyList<FaultOperand> Operands { get; init; }

    /// <summary>The address the code could not access, and what it is; null when neither the crash record nor the decoded instruction gives it.</summary>
    public required FaultAddress? Address { get; init; }

    /// <summary>The integer registers of the faulting code, in the order a debugger lists them, with what each value points to; empty when they were not read.</summary>
    public required IReadOnlyList<FaultRegister> Registers { get; init; }

    /// <summary>
    /// The managed argument or local variable whose value the faulting operand's pointer is, or for a call to an address
    /// that holds no code, the function pointer or the pointer to the memory it was read from: the innermost variable, of
    /// a pointer type, that holds the same value where its frame stands. It shows the pointer came from managed code, such
    /// as an argument a P/Invoke was given. Null when no such variable holds it, or the frames' variables were not read:
    /// <c>limits</c> then says why.
    /// </summary>
    public required FaultPointerOrigin? PointerOrigin { get; init; }

    /// <summary>
    /// For a fault where the thread ran code at an address that holds none, the call that went there: the instruction
    /// before the return address on top of the stack, or a jump at the end of the function that this instruction calls.
    /// Null otherwise, and when neither goes to the address, as after a return to an address that was overwritten.
    /// </summary>
    public required FaultCall? Call { get; init; }

    /// <summary>
    /// For a fault in Windows Control Flow Guard's check of an indirect call, the address the call was to go to, in hex,
    /// at which the guard's bitmap shows no code; null otherwise.
    /// </summary>
    public required string? GuardCheckedTarget { get; init; }

    /// <summary>
    /// What happened and why, in plain sentences, in order: what the instruction did, why the address could not be
    /// accessed, and where the address came from where the dump shows it.
    /// </summary>
    public required IReadOnlyList<string> Explanation { get; init; }

    /// <summary>What could not be read or decoded, each with why; empty when nothing was left out.</summary>
    public required IReadOnlyList<string> Limits { get; init; }

    /// <summary>
    /// For a C++ exception that Microsoft's C++ runtime threw (exception 0xe06d7363), what it is, read from the throw
    /// information the compiler wrote into the throwing module; null for any other record, and in reports of an earlier
    /// version.
    /// </summary>
    public CxxThrow? CxxException { get; init; }

    /// <summary>
    /// For a fail-fast (exception 0xc0000409), the reason code that the code that ended the process gave Windows; null
    /// for any other record, when the record holds no code, and in reports of an earlier version.
    /// </summary>
    public FailFastReason? FailFast { get; init; }

    /// <summary>
    /// For a damaged heap (exception 0xc0000374), what Windows' heap reported it found, from its own report of the failure
    /// that the record points to; null for any other record, when the dump does not hold the report, and in reports of an
    /// earlier version.
    /// </summary>
    public HeapFailure? HeapFailure { get; init; }
}

/// <summary>What Windows' heap reported when it found its own bookkeeping damaged.</summary>
public sealed record HeapFailure
{
    /// <summary>The failure, as the debugger's <c>!heap</c> names it, such as <c>HEAP_FAILURE_BUFFER_OVERRUN</c>.</summary>
    public required string Type { get; init; }

    /// <summary>The heap, in hex.</summary>
    public required string Heap { get; init; }

    /// <summary>The block where the heap found the damage, in hex.</summary>
    public required string Block { get; init; }

    /// <summary>The nearest block before the damage that the heap could still read, in hex; null when it did not report one.</summary>
    public required string? BlockBefore { get; init; }

    /// <summary>The nearest block after the damage that the heap could still read, in hex; null when it did not report one.</summary>
    public required string? BlockAfter { get; init; }
}

/// <summary>A C++ exception that Microsoft's C++ runtime threw: what was thrown, where, and its message.</summary>
public sealed record CxxThrow
{
    /// <summary>
    /// The types a <c>catch</c> clause can catch it as, the thrown type first, as the compiler recorded them:
    /// <c>OrderError</c>, <c>std::runtime_error</c>, <c>std::exception</c>. A type that is not a class, struct, union,
    /// enum, built-in type or pointer to one, such as a template, keeps its decorated name. Empty when the dump and the
    /// module's file do not hold the throw information.
    /// </summary>
    public required IReadOnlyList<string> Types { get; init; }

    /// <summary>
    /// The text <c>what()</c> returns, read from the thrown object, for a <c>std::exception</c>; null when it is not one,
    /// or the dump does not hold the object or its text. Free text that the program wrote, withheld as exception messages
    /// are.
    /// </summary>
    public required string? Message { get; init; }

    /// <summary>The file name of the module that threw it: the one that holds the throw information the record points to.</summary>
    public required string Module { get; init; }

    /// <summary>Where it was thrown: the innermost frame in <c>module</c>; null when the thread's stack no longer holds it.</summary>
    public required NativeCodeLocation? ThrownAt { get; init; }

    /// <summary>The thrown object's address, in hex.</summary>
    public required string ObjectAddress { get; init; }
}

/// <summary>The reason code of a fail-fast, which says which check failed.</summary>
public sealed record FailFastReason
{
    /// <summary>The code, as the record's first parameter holds it.</summary>
    public required long Code { get; init; }

    /// <summary>Its name in the Windows SDK, such as <c>FAST_FAIL_STACK_COOKIE_CHECK_FAILURE</c>; null for a code this version does not know.</summary>
    public required string? Name { get; init; }
}

/// <summary>Where the registers of code that faulted were saved. New values may be added.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<SavedContextSource>))]
public enum SavedContextSource
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>Windows' exception dispatch on the thread's stack: the <c>CONTEXT</c> and the <c>EXCEPTION_RECORD</c> that <c>KiUserExceptionDispatcher</c> passes on.</summary>
    ExceptionDispatch,

    /// <summary>The Linux signal frame on the stack the signal handler ran on: the kernel's <c>ucontext</c> and the signal's <c>siginfo_t</c>.</summary>
    SignalFrame,

    /// <summary>The thread context that the minidump's exception record points to, as a debugger, procdump or Windows Error Reporting writes it.</summary>
    CrashRecord,
}

/// <summary>An instruction that faulted.</summary>
public sealed record FaultInstruction
{
    /// <summary>The instruction's address, in hex.</summary>
    public required string Address { get; init; }

    /// <summary>The instruction's bytes, in hex.</summary>
    public required string Bytes { get; init; }

    /// <summary>The instruction as WinDbg and SOS write it, such as <c>mov qword ptr [rcx+0x18], rax</c>.</summary>
    public required string Text { get; init; }

    /// <summary>Where its bytes were read: from the dump, or from the same build of the module's file.</summary>
    public required CodeSource CodeFrom { get; init; }
}

/// <summary>Where the bytes of code were read. New values may be added.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<CodeSource>))]
public enum CodeSource
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The dump's memory.</summary>
    Dump,

    /// <summary>The same build of the module's file, on this machine, in the symbol cache or from a symbol server.</summary>
    File,
}

/// <summary>A memory operand of an instruction that faulted.</summary>
public sealed record FaultOperand
{
    /// <summary>The operand as the instruction writes it, such as <c>qword ptr [rcx+0x18]</c>.</summary>
    public required string Text { get; init; }

    /// <summary>The address it accesses, in hex, computed from the saved registers; null when a register it needs is not known, such as the base of fs or gs.</summary>
    public required string? Address { get; init; }

    /// <summary>How many bytes it accesses at a time; 0 when the instruction does not say.</summary>
    public required int Size { get; init; }

    /// <summary>Whether the instruction reads it, writes it, or both; null when it only computes the address.</summary>
    public required OperandAccess? Access { get; init; }

    /// <summary>The registers that make the address, with their values.</summary>
    public required IReadOnlyList<RegisterValue> Registers { get; init; }

    /// <summary>Whether the fault was for this operand: the address the fault record gives lies in it, or no other operand can have faulted.</summary>
    public required bool Faulted { get; init; }
}

/// <summary>How an instruction accesses a memory operand. New values may be added.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<OperandAccess>))]
public enum OperandAccess
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>It reads the memory.</summary>
    Read,

    /// <summary>It writes the memory.</summary>
    Write,

    /// <summary>It reads and writes the memory.</summary>
    ReadWrite,
}

/// <summary>A register and its value.</summary>
/// <param name="Name">The register, as a debugger names it: <c>rcx</c>.</param>
/// <param name="Value">Its value, in hex.</param>
public sealed record RegisterValue(string Name, string Value);

/// <summary>A register of the faulting code.</summary>
public sealed record FaultRegister
{
    /// <summary>The register, as a debugger names it: <c>rax</c>, <c>rip</c>.</summary>
    public required string Name { get; init; }

    /// <summary>Its value, in hex.</summary>
    public required string Value { get; init; }

    /// <summary>What the value points to, as <c>whatis</c> would first say it, or the native function it is in; null when it points to nothing the dump shows.</summary>
    public required string? PointsTo { get; init; }
}

/// <summary>An address that faulting code could not access, and what it is.</summary>
public sealed record FaultAddress
{
    /// <summary>The address, in hex.</summary>
    public required string Address { get; init; }

    /// <summary>What kind of address it is.</summary>
    public required FaultAddressKind Kind { get; init; }

    /// <summary>Where the address comes from: the fault record, or the decoded instruction when the record gives none.</summary>
    public required FaultAddressSource From { get; init; }

    /// <summary>What the address is in the dump, the most specific first, as <c>whatis</c> lists it; empty when nothing of the dump is there.</summary>
    public required IReadOnlyList<WhatIsMeaning> Meanings { get; init; }

    /// <summary>
    /// What the dump's memory map says the committed memory there allows, as debuggers write it: <c>r</c>, <c>w</c> and
    /// <c>x</c>, with <c>-</c> for what it does not, such as <c>r-x</c>; null when no committed memory is there, or the
    /// dump does not record it, as one that the .NET runtime writes on Linux does not for the pages around the code that
    /// a thread runs.
    /// </summary>
    public required string? Protection { get; init; }
}

/// <summary>Where the address of a fault was read. New values may be added.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<FaultAddressSource>))]
public enum FaultAddressSource
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The exception record or the signal's information.</summary>
    Record,

    /// <summary>The faulting instruction's memory operand, computed from the saved registers.</summary>
    Instruction,
}

/// <summary>Why an address could not be accessed, as far as the dump shows it. New values may be added.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<FaultAddressKind>))]
public enum FaultAddressKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>In the first 64 KiB, where no memory is ever mapped: a null pointer, or a field or element read through one.</summary>
    NearNull,

    /// <summary>Not a canonical x64 address: its upper 17 bits differ, so no process can use it; a pointer that holds garbage.</summary>
    NonCanonical,

    /// <summary>No memory is mapped there: freed, or never allocated.</summary>
    NotMapped,

    /// <summary>Reserved but not committed: the address space is set aside, but no memory backs it.</summary>
    Reserved,

    /// <summary>A guard page, or the memory just past a thread's stack: the stack ran out.</summary>
    StackGuard,

    /// <summary>Memory the code may not access this way: it wrote memory that may only be read, such as code or constant data.</summary>
    ReadOnly,

    /// <summary>Memory the code may not run: it jumped to data.</summary>
    NotExecutable,

    /// <summary>Memory that may not be accessed at all.</summary>
    NoAccess,

    /// <summary>Memory the dump shows mapped, without what forbids the access.</summary>
    Mapped,

    /// <summary>Nothing the dump records says what the address is.</summary>
    NotKnown,
}

/// <summary>A managed variable that holds the pointer a faulting operand used.</summary>
public sealed record FaultPointerOrigin
{
    /// <summary>The register of the operand that held the pointer.</summary>
    public required string Register { get; init; }

    /// <summary>The pointer, in hex.</summary>
    public required string Value { get; init; }

    /// <summary>The frame's position in the thread's stack, as <c>dumpminer stack</c> numbers it.</summary>
    public required int Frame { get; init; }

    /// <summary>The frame's method.</summary>
    public required MethodRef Method { get; init; }

    /// <summary>Whether the variable is an argument; otherwise a local variable.</summary>
    public required bool IsArgument { get; init; }

    /// <summary>Its name, or for a local the PDB does not name, null; <c>index</c> then says which.</summary>
    public required string? Name { get; init; }

    /// <summary>Its position among the method's arguments or locals.</summary>
    public required int Index { get; init; }

    /// <summary>Its declared type, as the runtime names types.</summary>
    public required string? Type { get; init; }
}

/// <summary>
/// The call that went to an address that holds no code, or the jump in place of one: a function whose last act is a call
/// can end with a jump to what it calls, and is then not on the stack any more.
/// </summary>
public sealed record FaultCall
{
    /// <summary>The instruction's address, in hex.</summary>
    public required string Address { get; init; }

    /// <summary>Where it is, as a debugger names it: <c>module!function+0x1c</c>, or the address.</summary>
    public required string Location { get; init; }

    /// <summary>The module that holds it; null for code in none, such as a method that the JIT compiler compiled.</summary>
    public string? Module { get; init; }

    /// <summary>The function of the module that holds it; null when no symbol of the module names it.</summary>
    public string? Function { get; init; }

    /// <summary>The instruction as WinDbg writes it, such as <c>call qword ptr [rbx+0x8]</c>, or <c>jmp rax</c> for a jump.</summary>
    public required string Text { get; init; }

    /// <summary>
    /// For a call through memory, the address of the slot it read the target from, in hex: the slot was read from the
    /// dump and holds the address the thread ran at. Null for a call through a register or to a fixed address, and when
    /// the slot cannot be computed or does not hold that address.
    /// </summary>
    public required string? Slot { get; init; }

    /// <summary>For a call through memory, the registers that make the slot's address, with their values; empty otherwise.</summary>
    public required IReadOnlyList<RegisterValue> Registers { get; init; }

    /// <summary>"call", or "jump" for a jump in place of one.</summary>
    [JsonIgnore]
    internal string What => Text.StartsWith("call", StringComparison.Ordinal) ? "call" : "jump";
}
