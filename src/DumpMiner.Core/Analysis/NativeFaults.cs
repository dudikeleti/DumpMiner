// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Dumps;
using DumpMiner.Memory;
using DumpMiner.Native;
using Iced.Intel;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Explains a fault in native code from the registers saved when it happened, as a debugger's <c>.ecxr</c>, <c>u</c> and
/// <c>r</c> show it: decodes the faulting instruction, computes the address of each memory operand from the registers,
/// finds which one faulted, and says what that address is.
/// </summary>
internal static class NativeFaults
{
    /// <summary>The first 64 KiB, where neither Linux, by default, nor Windows ever maps memory.</summary>
    internal const ulong NullPage = 0x10000;

    // The longest x86 instruction.
    private const int MaxInstructionBytes = 15;

    // A stack overflow faults at most this far below the stack pointer: a function's frame is rarely larger.
    private const ulong StackProbeReach = 64 << 10;

    // The frames whose variables are searched for the pointer: the native frames and the managed callers near them.
    private const int MaxOriginFrames = 64;

    // The check of an indirect call is some twenty instructions.
    private const int MaxGuardCheckBytes = 0x100;

    // As a debugger lists them: rax, rbx, rcx, rdx, rsi, rdi, rip, rsp, rbp, r8 to r15, by X64Registers' numbers.
    private static readonly (string Name, int Number)[] Listed =
    [
        ("rax", 0), ("rbx", 3), ("rcx", 1), ("rdx", 2), ("rsi", 6), ("rdi", 7), ("rip", -1), ("rsp", 4), ("rbp", 5),
        ("r8", 8), ("r9", 9), ("r10", 10), ("r11", 11), ("r12", 12), ("r13", 13), ("r14", 14), ("r15", 15),
    ];

    /// <summary>What the dump shows of the fault.</summary>
    /// <param name="session">The open dump.</param>
    /// <param name="record">The record of the fault: the dump's crash record when it names the thread, else the one saved on its stack; null when neither was found.</param>
    /// <param name="saved">The registers saved on the thread's stack; null when not found.</param>
    /// <param name="location">Where the fault happened, as the rule names it; null when not known.</param>
    /// <param name="thread">The managed thread it happened on, whose frames' variables may hold the pointer; null for a thread that runs no managed code.</param>
    /// <param name="cancellationToken">Cancels the lookups.</param>
    public static NativeFault Explain(DumpSession session, CrashRecord? record, SavedContext? saved, NativeCodeLocation? location, ClrThread? thread, CancellationToken cancellationToken)
    {
        List<string> explanation = [];
        List<string> limits = [];
        X64Registers? registers = saved?.Registers ?? record?.Registers;
        IDataReader memory = session.Target.DataReader;
        if (registers is null)
        {
            limits.Add(memory.Architecture == System.Runtime.InteropServices.Architecture.X64 && memory.TargetPlatform != System.Runtime.InteropServices.OSPlatform.OSX
                ? "The registers of the faulting code were not found: the dump's crash record does not hold them, and the thread's stack shows no exception dispatch or signal frame that saved them."
                : $"The registers of faulting code are read on x64 Windows and Linux only; this dump is of {Platform(memory)}.");
        }

        ulong? rip = registers?.Rip ?? record?.InstructionAddress;
        AddressLookup? lookup = session.Runtime is { } runtime ? new AddressLookup(runtime, session.Dac, session.MemoryMap) : null;
        string where = location?.ToString() ?? (rip is { } at ? Hex.Address(at) : "native code");

        // The fault was for the instruction's own address: the thread jumped where no code may run.
        bool ranThere = rip is { } ip && (record is { Access: FaultAccess.Execute } || record?.FaultAddress == ip);
        (Instruction instruction, CodeSource source)? decoded = rip is { } start && !ranThere ? Decode(session, start, limits) : null;
        FaultInstruction? faultInstruction = null;
        List<DecodedOperand> operands = [];
        if (decoded is ({ } instruction, var source))
        {
            var text = new StringOutput();
            NativeDisassembler.CreateFormatter().Format(instruction, text);
            byte[] bytes = new byte[instruction.Length];
            _ = TryReadCode(session, instruction.IP, bytes, out _);
            faultInstruction = new FaultInstruction
            {
                Address = Hex.Address(instruction.IP),
                Bytes = Convert.ToHexStringLower(bytes),
                Text = text.ToStringAndReset(),
                CodeFrom = source,
            };
            operands = Operands(instruction, registers, session.MemoryMap);
        }

        // The record's address, unless the instruction says better: Windows records an address it cannot name, as one
        // that is not canonical, as all ones.
        (ulong Address, FaultAddressSource From)? faultAt = record?.FaultAddress is { } recorded && !(recorded == ulong.MaxValue && operands.Any(o => o.Address is { } a && !IsCanonical(a)))
            ? (recorded, FaultAddressSource.Record)
            : ranThere && rip is { } jumped ? (jumped, FaultAddressSource.Record)
            : null;
        int faulted = FaultedOperand(operands, faultAt?.Address, record);
        if (faultAt is null && faulted >= 0 && operands[faulted].Address is { } computed)
        {
            faultAt = (computed, FaultAddressSource.Instruction);
        }

        for (int i = 0; i < operands.Count; i++)
        {
            operands[i] = operands[i] with { Operand = operands[i].Operand with { Faulted = i == faulted } };
        }

        FaultAddress? address = null;
        if (faultAt is (var at2, var from))
        {
            cancellationToken.ThrowIfCancellationRequested();
            RegionProtection? forbidden = ForbiddenBySignal(record, ranThere);
            RegionProtection? protection = ProtectionAt(session, at2, forbidden, rip);
            FaultAddressKind kind = Classify(at2, record, session.MemoryMap, ranThere, registers, protection, forbidden);
            List<WhatIsMeaning> meanings = kind is FaultAddressKind.NearNull or FaultAddressKind.NonCanonical || lookup is null ? [] : [.. lookup.At(at2).Take(4)];
            address = new FaultAddress { Address = Hex.Address(at2), Kind = kind, From = from, Meanings = meanings, Protection = Letters(protection) };
        }

        if (decoded is ({ } ins, _) && faultInstruction is not null)
        {
            Describe(explanation, where, faultInstruction, ins, operands, faulted, registers, record);
        }
        else if (ranThere && rip is { } target)
        {
            explanation.Add($"The thread ran code at {Hex.Address(target)}: a call or a jump went to an address that holds no code it may run, as through a function pointer that is null, freed or damaged, or a return address that was overwritten.");
        }

        (string Register, ulong Target)? guarded = memory.TargetPlatform == System.Runtime.InteropServices.OSPlatform.Windows
            ? GuardedTarget(operands, faulted, registers, address?.Kind, record)
            : null;
        if (guarded is var (guardRegister, guardTarget))
        {
            string index = operands[faulted].Used.Index.ToString().ToLowerInvariant();
            explanation.Add($"This is Windows Control Flow Guard checking the target of an indirect call: {guardRegister} = {Hex.Address(guardTarget)} is the address to be called, and {index} = {guardRegister} >> 9 picks its entry in the guard's bitmap. The bitmap has no memory for that entry, so no code was ever loaded at {Hex.Address(guardTarget)}: the function pointer is bad, as one that is null plus an offset, freed, damaged or never set.");
            explanation.Add("Windows ends the process for a failed check with a fail-fast (exception 0xc0000409), which no exception handler sees, so the .NET runtime writes no crash dump of its own for it: this dump comes from a debugger or a tool that stopped at the access violation.");
        }
        else if (address is not null)
        {
            explanation.Add(Why(address, record, afterHandling: saved is not null));
        }

        // The call that went to the bad address, or that asked the guard to check it.
        FaultCall? call = registers is not null && (ranThere || guarded is not null) ? CallOf(session, registers, inGuard: guarded is not null) : null;
        if (call is not null)
        {
            explanation.Add(guarded is not null ? $"The {call.What} that the guard checked is at {call.Location}, `{call.Text}`."
                : call.Slot is { } slot
                ? $"The {call.What} at {call.Location}, `{call.Text}`, read the address to run from {slot}{Through(call.Registers)}, and that memory holds {Hex.Address(rip!.Value)}: {(rip == 0 ? "the function pointer stored there is null, as a callback that was never set" : "the function pointer stored there is bad, as in an object that was freed, or a callback that was never set")}."
                : $"The {call.What} at {call.Location}, `{call.Text}`, went there.");
            if (call.What == "jump")
            {
                explanation.Add("Its function ends with the jump, in place of a call and a return, so the stack does not show the function.");
            }
        }

        // The pointer the faulting operand used, the target the guard checked, or the address the thread ran at, as a
        // managed variable holds it. Many variables hold null, so for a function pointer that is null, only one that a
        // register held counts, and for one read from memory, the pointer to that memory.
        List<(string Register, ulong Value)> pointers = guarded is var (checkedRegister, checkedTarget) ? [(checkedRegister, checkedTarget)]
            : faulted >= 0 ? Pointers(operands[faulted].Operand.Registers)
            : !ranThere || rip is not { } ran ? []
            : ran >= NullPage || call is { Slot: null } ? [("rip", ran)]
            : Pointers(call?.Registers ?? []);
        FaultPointerOrigin? origin = thread is not null && pointers.Count > 0 ? Origin(session, thread, pointers, limits, cancellationToken) : null;
        if (origin is not null)
        {
            explanation.Add($"{origin.Register} holds {origin.Value}, the value that {VariableText(origin.Name, origin.Index, origin.IsArgument)} of {origin.Method.Name} (frame {origin.Frame}) holds: most likely managed code passed this pointer to the native code.");
        }

        return new NativeFault
        {
            RegistersFrom = saved?.Kind switch
            {
                SavedContextKind.ExceptionDispatch => SavedContextSource.ExceptionDispatch,
                SavedContextKind.SignalFrame => SavedContextSource.SignalFrame,
                _ => record?.Registers is null ? null : SavedContextSource.CrashRecord,
            },
            ContextAddress = saved is null ? null : Hex.Address(saved.Address),
            Instruction = faultInstruction,
            Operands = [.. operands.Select(o => o.Operand)],
            Address = address,
            Registers = registers is null ? [] : Registers(registers, session, lookup, cancellationToken),
            PointerOrigin = origin,
            Call = call,
            GuardCheckedTarget = guarded is var (_, checkedCall) ? Hex.Address(checkedCall) : null,
            Explanation = explanation,
            Limits = limits,
        };
    }

    /// <summary>
    /// What the dump shows of an exception that code raised rather than one an instruction faulted for, such as a C++
    /// throw, a fail-fast or a damaged heap: what the explanation and the limits say of it, and the registers saved for it
    /// when <paramref name="withRegisters"/>.
    /// </summary>
    public static NativeFault Raised(DumpSession session, CrashRecord record, SavedContext? saved, bool withRegisters, List<string> explanation, List<string> limits, CxxThrow? cxx, FailFastReason? failFast, CancellationToken cancellationToken)
    {
        X64Registers? registers = withRegisters ? saved?.Registers ?? record.Registers : null;
        AddressLookup? lookup = registers is not null && session.Runtime is { } runtime ? new AddressLookup(runtime, session.Dac, session.MemoryMap) : null;
        return new NativeFault
        {
            RegistersFrom = registers is null ? null : saved?.Kind switch
            {
                SavedContextKind.ExceptionDispatch => SavedContextSource.ExceptionDispatch,
                SavedContextKind.SignalFrame => SavedContextSource.SignalFrame,
                _ => SavedContextSource.CrashRecord,
            },
            ContextAddress = registers is null || saved is null ? null : Hex.Address(saved.Address),
            Instruction = null,
            Operands = [],
            Address = null,
            Registers = registers is null ? [] : Registers(registers, session, lookup, cancellationToken),
            PointerOrigin = null,
            Call = null,
            GuardCheckedTarget = null,
            Explanation = explanation,
            Limits = limits,
            CxxException = cxx,
            FailFast = failFast,
        };
    }

    /// <summary>Whether an address is canonical on x64: its upper 17 bits are all equal, as the processor requires of every address it uses.</summary>
    internal static bool IsCanonical(ulong address) => (address >> 47) is 0 or 0x1ffff;

    private static string Platform(IDataReader memory) =>
        $"{memory.TargetPlatform} on {memory.Architecture}".Replace("OSX", "macOS", StringComparison.Ordinal);

    private static (Instruction, CodeSource)? Decode(DumpSession session, ulong ip, List<string> limits)
    {
        byte[] code = new byte[MaxInstructionBytes];
        int read = ReadCode(session, ip, code, out CodeSource source, limits);
        if (read == 0)
        {
            return null;
        }

        var decoder = Decoder.Create(64, new ByteArrayCodeReader(code, 0, read), ip);
        decoder.Decode(out Instruction instruction);
        if (instruction.IsInvalid)
        {
            limits.Add($"The bytes at {Hex.Address(ip)} are not a valid instruction: the thread ran into data, or the code there was damaged.");
            return null;
        }

        return (instruction, source);
    }

    // Reads up to the buffer's length: an instruction near the end of a region needs fewer bytes than the longest.
    private static int ReadCode(DumpSession session, ulong ip, byte[] code, out CodeSource source, List<string> limits)
    {
        for (int length = code.Length; length > 0; length--)
        {
            if (TryReadCode(session, ip, code.AsSpan(0, length), out source))
            {
                return length;
            }
        }

        source = CodeSource.Dump;
        NativeModule? module = session.NativeModules.Find(ip);
        limits.Add(module is null
            ? $"The dump does not hold the code at {Hex.Address(ip)}, which lies in no module, so the instruction that faulted is not decoded."
            : $"The dump does not hold the code of {module.FileName} at {Hex.Address(ip)}, and no file of the same build was found on this machine, in the symbol cache or on the symbol servers, so the instruction that faulted is not decoded.");
        return 0;
    }

    private static bool TryReadCode(DumpSession session, ulong ip, Span<byte> code, out CodeSource source)
    {
        source = CodeSource.Dump;
        if (session.Target.DataReader.Read(ip, code) == code.Length)
        {
            return true;
        }

        source = CodeSource.File;
        return session.NativeModules.Find(ip) is { } module && module.TryRead(ip, code);
    }

    private static List<DecodedOperand> Operands(in Instruction instruction, X64Registers? registers, DumpMemoryMap? map)
    {
        List<DecodedOperand> operands = [];
        var info = new InstructionInfoFactory();
        foreach (UsedMemory used in info.GetInfo(instruction).GetUsedMemory())
        {
            OperandAccess? access = used.Access switch
            {
                OpAccess.Read or OpAccess.CondRead => OperandAccess.Read,
                OpAccess.Write or OpAccess.CondWrite => OperandAccess.Write,
                OpAccess.ReadWrite or OpAccess.ReadCondWrite => OperandAccess.ReadWrite,
                _ => null,
            };
            if (access is null)
            {
                // lea and nop only compute the address: nothing is accessed.
                continue;
            }

            List<RegisterValue> values = [];
            foreach (Register register in (ReadOnlySpan<Register>)[used.Base, used.Index])
            {
                if (register != Register.None && registers?.ValueOf(register) is { } value)
                {
                    values.Add(new RegisterValue(register.ToString().ToLowerInvariant(), Hex.Address(value)));
                }
            }

            ulong? address = registers is not null && used.TryGetVirtualAddress(0, out ulong computed, (Register register, int _, int _, out ulong value) =>
            {
                ulong? known = register switch
                {
                    // The base of every segment but fs and gs is 0 in 64-bit code.
                    Register.ES or Register.CS or Register.SS or Register.DS => 0,
                    _ => registers?.ValueOf(register),
                };
                value = known ?? 0;
                return known is not null;
            }) ? computed : null;
            operands.Add(new DecodedOperand(new FaultOperand
            {
                Text = OperandText(used),
                Address = address is { } a ? Hex.Address(a) : null,
                Size = used.MemorySize.GetSize(),
                Access = access,
                Registers = values,
                Faulted = false,
            }, address, used));
        }

        return operands;
    }

    // The operand as the instruction writes it: "qword ptr [rcx+0x18]".
    private static string OperandText(UsedMemory used)
    {
        List<string> parts = [];
        if (used.Base != Register.None)
        {
            parts.Add(used.Base.ToString().ToLowerInvariant());
        }

        if (used.Index != Register.None)
        {
            parts.Add(used.Scale == 1 ? used.Index.ToString().ToLowerInvariant() : string.Create(CultureInfo.InvariantCulture, $"{used.Index.ToString().ToLowerInvariant()}*{used.Scale}"));
        }

        string text = string.Join('+', parts);
        long displacement = (long)used.Displacement;
        if (parts.Count == 0)
        {
            text = Hex.Address(used.Displacement);
        }
        else if (displacement != 0)
        {
            text += displacement < 0
                ? string.Create(CultureInfo.InvariantCulture, $"-0x{-displacement:x}")
                : string.Create(CultureInfo.InvariantCulture, $"+0x{displacement:x}");
        }

        string segment = used.Segment is Register.FS or Register.GS ? $"{used.Segment.ToString().ToLowerInvariant()}:" : string.Empty;
        string size = used.MemorySize.GetSize() switch
        {
            1 => "byte ptr ",
            2 => "word ptr ",
            4 => "dword ptr ",
            8 => "qword ptr ",
            16 => "xmmword ptr ",
            32 => "ymmword ptr ",
            64 => "zmmword ptr ",
            _ => string.Empty,
        };
        return $"{size}{segment}[{text}]";
    }

    /// <summary>
    /// The operand the fault was for: the one whose bytes hold the recorded address; without one, the only operand that
    /// may fault, the only one whose address no process can use, or the only one the processor may have refused.
    /// </summary>
    private static int FaultedOperand(List<DecodedOperand> operands, ulong? recorded, CrashRecord? record)
    {
        if (recorded is { } fault)
        {
            for (int i = 0; i < operands.Count; i++)
            {
                if (operands[i].Address is { } start && fault - start < (ulong)Math.Max(operands[i].Operand.Size, 1))
                {
                    return i;
                }
            }

            // A string instruction, such as rep stosb, faults past where its registers pointed when it started a page.
            int sameRegion = operands.FindIndex(o => o.Address is { } start && fault >= start && fault - start < NullPage);
            return sameRegion >= 0 && operands.Count(o => o.Address is { } s && fault >= s && fault - s < NullPage) == 1 ? sameRegion : -1;
        }

        if (operands.Count == 1)
        {
            return 0;
        }

        int nonCanonical = operands.FindIndex(o => o.Address is { } a && !IsCanonical(a));
        if (nonCanonical >= 0 && operands.Count(o => o.Address is { } a && !IsCanonical(a)) == 1)
        {
            return nonCanonical;
        }

        // A write fault with one written operand.
        if (record is { Access: FaultAccess.Write } && operands.Count(o => o.Operand.Access is OperandAccess.Write or OperandAccess.ReadWrite) == 1)
        {
            return operands.FindIndex(o => o.Operand.Access is OperandAccess.Write or OperandAccess.ReadWrite);
        }

        return -1;
    }

    /// <summary>
    /// The access that the kernel's signal says the memory did not allow when it faulted: SIGSEGV with the code SEGV_ACCERR,
    /// which it gives where memory is mapped. Null for any other record, and when how the memory was accessed is not known.
    /// </summary>
    private static RegionProtection? ForbiddenBySignal(CrashRecord? record, bool ranThere) =>
        record is not { Kind: CrashRecordKind.Signal, Code: 11, SignalCode: 2 } ? null
        : ranThere ? RegionProtection.Execute
        : record.Access switch
        {
            FaultAccess.Read => RegionProtection.Read,
            FaultAccess.Write => RegionProtection.Write,
            FaultAccess.Execute => RegionProtection.Execute,
            _ => null,
        };

    /// <summary>
    /// What code may do with the committed memory at the address; null when none is there or the dump does not say. Where
    /// the dump can give a page the protection of another (see <see cref="DumpMemoryMap.ProtectionIsOfRangeStart"/>), a
    /// module's own headers say it instead, and the pages from the faulting code's on, which are written with those of the
    /// page before it, have none.
    /// </summary>
    private static RegionProtection? ProtectionAt(DumpSession session, ulong address, RegionProtection? forbidden, ulong? rip)
    {
        if (session.MemoryMap is not { } map || map.RegionAt(address) is not { } region)
        {
            return null;
        }

        if (!map.ProtectionIsOfRangeStart)
        {
            return region.Protection;
        }

        RegionProtection? protection = session.NativeModules.Find(address) is { IsElf: true } module ? ElfHeaders.TryRead(module)?.ProtectionAt(address)
            : rip is { } ip && (address / map.PageSize) - (ip / map.PageSize) <= 1 ? null
            : region.Protection;

        // One that allows the access that the kernel refused is not what the memory had.
        return (protection & forbidden) is null or RegionProtection.None ? protection : null;
    }

    // As debuggers write it, such as r-x.
    private static string? Letters(RegionProtection? protection) => protection is { } known
        ? string.Concat(
            (known & RegionProtection.Read) != 0 ? "r" : "-",
            (known & RegionProtection.Write) != 0 ? "w" : "-",
            (known & RegionProtection.Execute) != 0 ? "x" : "-")
        : null;

    private static FaultAddressKind Classify(ulong address, CrashRecord? record, DumpMemoryMap? map, bool ranThere, X64Registers? registers, RegionProtection? protection, RegionProtection? forbidden)
    {
        if (address < NullPage)
        {
            return FaultAddressKind.NearNull;
        }

        if (!IsCanonical(address))
        {
            return FaultAddressKind.NonCanonical;
        }

        // A thread whose stack ran out faults just below its stack pointer, in the guard page or past it.
        bool belowStack = registers is not null && registers.StackPointer > address && registers.StackPointer - address <= StackProbeReach;
        MapRegion? region = map?.AnyRegionAt(address);
        if (region is { Protection: { } guarded } && (guarded & RegionProtection.Guard) != 0)
        {
            return FaultAddressKind.StackGuard;
        }

        if (belowStack && (region is null || !region.Value.Committed || region.Value.Protection == RegionProtection.None))
        {
            return FaultAddressKind.StackGuard;
        }

        // The kernel says whether anything was mapped there.
        if (record is { Kind: CrashRecordKind.Signal, Code: 11, SignalCode: 1 })
        {
            return FaultAddressKind.NotMapped;
        }

        if (region is { } found)
        {
            if (!found.Committed)
            {
                return FaultAddressKind.Reserved;
            }

            if (protection is { } known)
            {
                FaultAccess? access = ranThere ? FaultAccess.Execute : record?.Access;
                if (known == RegionProtection.None)
                {
                    return FaultAddressKind.NoAccess;
                }

                if (access == FaultAccess.Write && (known & RegionProtection.Write) == 0)
                {
                    return FaultAddressKind.ReadOnly;
                }

                if (access == FaultAccess.Execute && (known & RegionProtection.Execute) == 0)
                {
                    return FaultAddressKind.NotExecutable;
                }

                if (access == FaultAccess.Read && (known & RegionProtection.Read) == 0)
                {
                    return FaultAddressKind.NoAccess;
                }

                return FaultAddressKind.Mapped;
            }

            // The signal alone says that the memory may not be run, or not written. A region without a protection of its own
            // follows memory without access, and may have none either.
            return forbidden switch
            {
                RegionProtection.Execute => FaultAddressKind.NotExecutable,
                RegionProtection.Write when found.Protection is not null => FaultAddressKind.ReadOnly,
                _ => FaultAddressKind.Mapped,
            };
        }

        // A minidump's memory information lists every region of the address space; an address in none is free.
        return map?.KnowsReserved == true ? FaultAddressKind.NotMapped : FaultAddressKind.NotKnown;
    }

    private static void Describe(List<string> explanation, string where, FaultInstruction instruction, in Instruction decoded, List<DecodedOperand> operands, int faulted, X64Registers? registers, CrashRecord? record)
    {
        string said = $"The instruction that faulted, at {where}, is `{instruction.Text}`";
        if (faulted >= 0)
        {
            FaultOperand operand = operands[faulted].Operand;
            string verb = operand.Access switch
            {
                OperandAccess.Write => "writes",
                OperandAccess.ReadWrite => "reads and writes",
                _ => "reads",
            };
            string size = operand.Size switch
            {
                0 => "memory",
                1 => "1 byte",
                _ => string.Create(CultureInfo.InvariantCulture, $"{operand.Size} bytes"),
            };

            // A repeated string instruction, such as rep stosb, accesses one element after another, as many as rcx counts.
            if (operand.Size == 0 && (decoded.HasRepPrefix || decoded.HasRepePrefix || decoded.HasRepnePrefix) && decoded.MemorySize.GetSize() is > 0 and var element
                && registers?.ValueOf(Register.RCX) is { } count)
            {
                size = string.Create(CultureInfo.InvariantCulture, $"rcx = {Hex.Address(count)} times {(element == 1 ? "1 byte" : $"{element} bytes")}");
            }
            string preposition = operand.Access == OperandAccess.Read ? "from" : "to";
            UsedMemory used = operands[faulted].Used;
            bool onlyBase = used.Index == Register.None && used.Displacement == 0 && operand.Registers.Count == 1;
            explanation.Add((operand.Address, onlyBase) switch
            {
                ({ } at, true) => $"{said}: it {verb} {size} {preposition} the address in {operand.Registers[0].Name}, {at}.",
                ({ } at, false) => $"{said}: it {verb} {size} {preposition} {Bracketed(operand.Text)}, address {at}{Through(operand.Registers)}.",
                _ => $"{said}: it {verb} {size} {preposition} {Bracketed(operand.Text)}{Through(operand.Registers)}; the address cannot be computed, because the base of {(used.Segment is Register.FS or Register.GS ? used.Segment.ToString().ToLowerInvariant() : "a register it uses")} is not known.",
            });
            return;
        }

        if (decoded.Mnemonic is Mnemonic.Div or Mnemonic.Idiv && DivisorText(decoded, registers) is { } divisor)
        {
            explanation.Add($"{said}: it divides by {divisor}.");
            return;
        }

        explanation.Add(decoded.Mnemonic switch
        {
            Mnemonic.Ud2 or Mnemonic.Ud0 or Mnemonic.Ud1 => $"{said}, which is undefined on purpose: compilers put it where code must never arrive, such as after a call that may not return or where a check failed, so the program stopped itself there.",
            Mnemonic.Int3 => $"{said}: a breakpoint, which code or a debugger put there.",
            Mnemonic.Hlt => $"{said}, which only the operating system may run.",
            _ when operands.Count == 0 => $"{said}, which accesses no memory.",
            _ => $"{said}; which of its operands faulted is not known{(record?.FaultAddress is null ? ", because the record gives no address" : string.Empty)}.",
        });
    }

    private static List<(string Register, ulong Value)> Pointers(IReadOnlyList<RegisterValue> registers) =>
        [.. registers.Select(r => (r.Name, ulong.Parse(r.Value.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)))];

    // ", where rcx = 0x10 and rax = 0x8".
    private static string Through(IReadOnlyList<RegisterValue> registers) =>
        registers.Count == 0 ? string.Empty : ", where " + string.Join(" and ", registers.Select(r => $"{r.Name} = {r.Value}"));

    // "[rcx+0x18]" from "qword ptr [rcx+0x18]".
    private static string Bracketed(string operand) => operand[operand.IndexOf('[', StringComparison.Ordinal)..];

    /// <summary>
    /// The register that holds the call target that Windows Control Flow Guard was checking when it faulted: the guard
    /// reads its bitmap as 64-bit words indexed by the target shifted right by 9, and leaves the bitmap's pages for
    /// addresses that hold no code reserved, so a bad target faults on the read. Null when the fault does not look so.
    /// </summary>
    private static (string Register, ulong Target)? GuardedTarget(List<DecodedOperand> operands, int faulted, X64Registers? registers, FaultAddressKind? kind, CrashRecord? record)
    {
        if (faulted < 0 || registers is null || kind is not (FaultAddressKind.Reserved or FaultAddressKind.NotMapped) || record is not { Access: FaultAccess.Read })
        {
            return null;
        }

        UsedMemory used = operands[faulted].Used;
        if (used.Scale != 8 || used.Base == Register.None || registers.ValueOf(used.Index) is not { } index || index < NullPage >> 9)
        {
            return null;
        }

        Register indexRegister = used.Index.GetFullRegister();
        foreach ((string name, int number) in Listed)
        {
            if (number >= 0 && number != indexRegister - Register.RAX && number != used.Base.GetFullRegister() - Register.RAX
                && registers.TryGet(number, out ulong target) && target >> 9 == index)
            {
                return (name, target);
            }
        }

        return null;
    }

    /// <summary>
    /// The call, or the jump in place of one, that went to the address the thread ran at, or to Control Flow Guard's check,
    /// which jumps to the function when the check passes. Null when none is proven, or several could be it.
    /// </summary>
    private static FaultCall? CallOf(DumpSession session, X64Registers registers, bool inGuard)
    {
        ulong ran = registers.Rip;
        NativeModule? holds = session.NativeModules.Find(ran);
        bool Reaches(ulong target) => inGuard ? target <= ran && ran - target < MaxGuardCheckBytes && session.NativeModules.Find(target) == holds : target == ran;
        if (NativeTransfer.Find(registers, Reaches, session.Target.DataReader, session.NativeModules) is not [var transfer])
        {
            return null;
        }

        Instruction instruction = transfer.Instruction;
        NativeModule? module = session.NativeModules.Find(instruction.IP);
        var text = new StringOutput();
        NativeDisassembler.CreateFormatter().Format(instruction, text);
        return new FaultCall
        {
            Address = Hex.Address(instruction.IP),
            Location = Where(session, instruction.IP),
            Module = module?.FileName,
            Function = module?.FindSymbol(instruction.IP) is { Exact: true } symbol ? symbol.Name : null,
            Text = text.ToStringAndReset(),
            Slot = transfer.Slot is { } slot ? Hex.Address(slot) : null,
            Registers = transfer.Slot is null ? [] : [.. ((Register[])[instruction.MemoryBase, instruction.MemoryIndex])
                .Select(r => (Register: r, Value: transfer.Registers.ValueOf(r)))
                .Where(r => r.Value is not null)
                .Select(r => new RegisterValue(r.Register.ToString().ToLowerInvariant(), Hex.Address(r.Value!.Value)))],
        };
    }

    /// <summary>Where code is, as a debugger names it: <c>module!function+0x1c</c>, a managed method with its offset, or the address.</summary>
    private static string Where(DumpSession session, ulong address)
    {
        if (session.NativeModules.Find(address) is { } module)
        {
            return module.FindSymbol(address) is { Exact: true } symbol
                ? string.Create(CultureInfo.InvariantCulture, $"{module.FileName}!{symbol.Name}+0x{symbol.Offset:x}")
                : string.Create(CultureInfo.InvariantCulture, $"{module.FileName}+0x{address - module.Base:x}");
        }

        if (session.Runtime?.GetMethodByInstructionPointer(address) is { } method && method.HotColdInfo is { HotSize: > 0 } code && address - code.HotStart < code.HotSize)
        {
            MethodRef named = ClrMapping.Method(method);
            return string.Create(CultureInfo.InvariantCulture, $"{named.Name}+0x{address - code.HotStart:x}");
        }

        return Hex.Address(address);
    }

    /// <summary>
    /// The innermost managed argument or local of a pointer type whose value is one of <paramref name="pointers"/> where
    /// its frame stands, read as <c>dumpminer stack</c> reads the frames' variables.
    /// </summary>
    private static FaultPointerOrigin? Origin(DumpSession session, ClrThread thread, List<(string Register, ulong Value)> pointers, List<string> limits, CancellationToken cancellationToken)
    {
        StackReport stack;
        try
        {
            stack = StackReport.Read(session, thread.ManagedThreadId, new StackOptions { Top = MaxOriginFrames }, cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or ClrDiagnosticsException or UnknownThreadException)
        {
            limits.Add("The managed frames' arguments and locals could not be read, so where the pointer came from is not looked for.");
            return null;
        }

        // The managed frame nearest the fault is the one that most likely passed the pointer: its pointer variables
        // that the JIT compiler recorded no location for may have held it.
        int managedFrames = 0;
        ThreadFrame? nearest = null;
        List<string> notRecorded = [];
        foreach (ThreadFrame frame in stack.Frames?.Items ?? [])
        {
            if (frame.Method is not { } method)
            {
                continue;
            }

            if (frame.Kind == FrameKind.Managed)
            {
                managedFrames++;
                nearest ??= frame;
            }
            foreach ((FrameVariable variable, bool isArgument) in (frame.Arguments ?? []).Select(v => (v, true)).Concat((frame.Locals ?? []).Select(v => (v, false))))
            {
                if (!IsPointer(variable.Type))
                {
                    continue;
                }

                if (!variable.Available)
                {
                    if (frame == nearest)
                    {
                        notRecorded.Add(VariableText(variable.Name, variable.Index, isArgument));
                    }

                    continue;
                }

                if (variable.Value is not { } text || !text.StartsWith("0x", StringComparison.Ordinal)
                    || !ulong.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong value))
                {
                    continue;
                }

                foreach ((string register, ulong pointer) in pointers)
                {
                    if (pointer == value)
                    {
                        return new FaultPointerOrigin
                        {
                            Register = register,
                            Value = Hex.Address(value),
                            Frame = frame.Index,
                            Method = method,
                            IsArgument = isArgument,
                            Name = variable.Name,
                            Index = variable.Index,
                            Type = variable.Type,
                        };
                    }
                }
            }
        }

        string values = string.Join(" or ", pointers.Select(p => Hex.Address(p.Value)).Distinct());
        string read = managedFrames == 1 ? "the managed frame" : string.Create(CultureInfo.InvariantCulture, $"the {managedFrames} managed frames");
        string notFound = $"No pointer argument or local in {read} holds {values} where its value was read, so where the pointer came from is not known.";
        limits.Add(nearest is { Arguments: null }
            ? $"{notFound} The arguments and locals of {nearest.Method!.Name} (frame {nearest.Index}), the managed code nearest the fault, were not read: {NotReadReason(nearest.VariablesNote, stack.VariablesNote)}"
            : notRecorded.Count > 0
            ? $"{notFound} The JIT compiler did not record where {nearest!.Method!.Name} (frame {nearest.Index}), the managed code nearest the fault, has {Joined(notRecorded)} at that point, so the pointer may have come from there."
            : $"{notFound} Native code may have computed it or read it from memory, or managed code passed a constant or a value of another type.");
        return null;
    }

    // "argument pixels", "local variable buffer" or "local variable #2".
    private static string VariableText(string? name, int index, bool isArgument) =>
        (isArgument ? "argument " : "local variable ") + (name ?? string.Create(CultureInfo.InvariantCulture, $"#{index}"));

    // Why a frame's variables were not read, as the stack report says it.
    private static string NotReadReason(FrameVariablesNote? note, string? stackNote) => note switch
    {
        FrameVariablesNote.NotWalked => "the runtime's data access library walked no frame at its stack pointer and instruction.",
        FrameVariablesNote.SignatureNotRead => "the runtime's data access library could not read the method's signature from its module's metadata.",
        FrameVariablesNote.VariablesNotRead => "the runtime's data access library failed to read one of them from the dump.",
        _ => stackNote ?? "the stack report gives no reason.",
    };

    // "a", "a and b", "a, b and c".
    private static string Joined(List<string> items) =>
        items.Count == 1 ? items[0] : $"{string.Join(", ", items[..^1])} and {items[^1]}";

    // A type whose value is an address: a native integer, a pointer or a function pointer.
    private static bool IsPointer(string? type) =>
        type is "System.IntPtr" or "System.UIntPtr" || type?.EndsWith('*') == true || type?.StartsWith("method ", StringComparison.Ordinal) == true;

    // The divisor of div or idiv: "ecx, which is 0".
    private static string? DivisorText(in Instruction instruction, X64Registers? registers)
    {
        if (instruction.Op0Kind != OpKind.Register)
        {
            return null;
        }

        Register divisor = instruction.Op0Register;
        string name = divisor.ToString().ToLowerInvariant();
        return registers?.ValueOf(divisor) is { } value ? $"{name}, which is {Hex.Address(value)}" : name;
    }

    private static string Why(FaultAddress address, CrashRecord? record, bool afterHandling)
    {
        string at = address.Address;
        string seen = address.Meanings is [var first, ..] ? $" What the dump shows there: {Lower(first.Description)}" : string.Empty;

        // The crash dumps a runtime writes are written while it handles the crash, which can map or free memory: what the
        // dump shows at the address may not be what the instruction found.
        if (afterHandling && address.Kind is FaultAddressKind.ReadOnly or FaultAddressKind.NotExecutable or FaultAddressKind.NoAccess)
        {
            seen += " The dump was written after the fault, while the crash was handled, and the memory there may have changed in between.";
        }

        if (address.Kind == FaultAddressKind.Mapped && Allows(address.Protection, record))
        {
            return $"The dump shows memory at {at} that allows this access ({address.Protection}): it changed after the fault, as when memory is mapped there again while the crash is handled.{seen}";
        }

        return address.Kind switch
        {
            FaultAddressKind.NearNull => address.Address == "0x0"
                ? "Address 0x0 is a null pointer: the code used a pointer that holds no address."
                : $"Address {at} lies in the first 64 KiB, where no memory is ever mapped: a pointer that is null plus an offset, most often a field {at} bytes into a structure, or an element of an array, read through a null pointer.",
            FaultAddressKind.NonCanonical => $"Address {at} is not one any process can use: on x64 the upper 17 bits of an address must all be the same. The pointer holds garbage, such as one read from memory that was freed, overwritten or never set.{Pattern(address.Address)}",
            FaultAddressKind.NotMapped => $"No memory is mapped at {at}: it was freed, or the pointer never pointed to memory the program owned.",
            FaultAddressKind.Reserved => $"Address {at} is reserved but not committed: no memory backs it, as past the part of a heap or stack in use, or in memory that was decommitted.",
            FaultAddressKind.StackGuard => $"Address {at} is just below the thread's stack pointer, in the guard page or past the end of its stack: the stack ran out, a stack overflow in native code, most often from a recursion that does not end or a very large local buffer.",
            FaultAddressKind.ReadOnly => address.Protection is ['r', _, 'x']
                ? $"The memory at {at} holds code, which may be read and run but not written, and the instruction wrote to it.{seen}"
                : $"The memory at {at} may be read but not written, and the instruction wrote to it, as when code writes into a string literal or a constant table.{seen}",
            FaultAddressKind.NotExecutable => $"Address {at} holds data, which may not be run as code: the thread jumped there through a pointer to data, a freed function or a damaged return address.{seen}",
            FaultAddressKind.NoAccess => $"Address {at} may not be accessed at all, as a guard region that catches an access past the end of a buffer.{seen}",
            FaultAddressKind.Mapped => record is { Kind: CrashRecordKind.Signal, SignalCode: 2 }
                ? $"Memory is mapped at {at}, but not for this kind of access.{seen}"
                : $"The dump shows memory mapped at {at}, and not what forbade the access.{seen}",
            _ => $"The dump does not show what is at {at}: it records only part of the address space.{seen}",
        };
    }

    // Whether memory with this protection, r, w and x as a debugger writes them, allows the access the record names.
    private static bool Allows(string? protection, CrashRecord? record) => (protection, record?.Access) switch
    {
        ([_, _, 'x'], FaultAccess.Execute) or (['r', _, _], FaultAccess.Read) or ([_, 'w', _], FaultAccess.Write) => true,
        _ => false,
    };

    private static string Lower(string sentence) => sentence.Length > 1 && char.IsUpper(sentence[0]) && !char.IsUpper(sentence[1]) ? char.ToLowerInvariant(sentence[0]) + sentence[1..] : sentence;

    // Fill values that runtimes and libraries write on purpose, which a pointer read from such memory holds.
    private static string Pattern(string address)
    {
        (string Fill, string Meaning)[] known =
        [
            ("dddddddd", "the Visual C++ debug heap writes 0xdd into memory it freed"),
            ("cdcdcdcd", "the Visual C++ debug heap writes 0xcd into memory it allocated and nothing has written yet"),
            ("fdfdfdfd", "the Visual C++ debug heap writes 0xfd around each block to catch writes past its ends"),
            ("cccccccc", "Visual C++ debug builds write 0xcc into stack memory nothing has written yet"),
            ("abababab", "the Windows heap writes 0xab after a block to catch writes past its end"),
            ("feeefeee", "the Windows heap writes 0xfeeefeee into memory it freed when heap checks are on"),
            ("baadf00d", "the Windows heap writes 0xbaadf00d into memory nothing has written yet when heap checks are on"),
            ("deadbeef", "0xdeadbeef is a marker that code writes on purpose, often into memory it freed or does not mean to be used"),
        ];
        foreach ((string fill, string meaning) in known)
        {
            if (address.Contains(fill, StringComparison.Ordinal))
            {
                return $" Its bits hold a fill value: {meaning}.";
            }
        }

        return string.Empty;
    }

    private static List<FaultRegister> Registers(X64Registers registers, DumpSession session, AddressLookup? lookup, CancellationToken cancellationToken)
    {
        List<FaultRegister> listed = [];
        foreach ((string name, int number) in Listed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ulong? value = number < 0 ? registers.Rip : registers.TryGet(number, out ulong v) ? v : null;
            if (value is not { } known)
            {
                continue;
            }

            listed.Add(new FaultRegister { Name = name, Value = Hex.Address(known), PointsTo = PointsTo(known, session, lookup) });
        }

        return listed;
    }

    private static string? PointsTo(ulong value, DumpSession session, AddressLookup? lookup)
    {
        if (value < NullPage || !IsCanonical(value))
        {
            return null;
        }

        if (session.NativeModules.Find(value) is { } module)
        {
            return module.FindSymbol(value) is { Exact: true } symbol
                ? string.Create(CultureInfo.InvariantCulture, $"{module.FileName}!{symbol.Name}+0x{symbol.Offset:x}")
                : string.Create(CultureInfo.InvariantCulture, $"{module.FileName}+0x{value - module.Base:x}");
        }

        return lookup?.At(value).FirstOrDefault()?.Description;
    }

    // A memory operand of the decoded instruction: its contract form, the address the registers give, and Iced's view of it.
    private readonly record struct DecodedOperand(FaultOperand Operand, ulong? Address, UsedMemory Used);
}
