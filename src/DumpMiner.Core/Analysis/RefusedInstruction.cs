// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Code;
using DumpMiner.Dumps;
using DumpMiner.Native;
using Iced.Intel;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Whether the processor refused a method's own instruction, or one of what the method called right before it, for a runtime
/// that does not keep which of the two it was. The registers are those of the refused instruction in both cases.
/// <para>
/// Outside of Windows, the runtime marks the registers when it was the method's own, takes the mark away for a helper, and
/// forgets that for the stub that finds the method of an interface.
/// </para>
/// </summary>
internal static class RefusedInstruction
{
    private const int LongestInstruction = 15;
    private const int ReadBefore = 64;
    private const int LongestCall = 7;
    private const int ReadOfStub = 64;

    private static readonly CallTarget s_unknown = new() { Address = null, Cell = null, Method = null, Helper = null, ThroughStub = false };

    /// <summary>
    /// Whether the instruction at a frame's address was refused; false when a stub or a helper was that the method called
    /// right before it, and null when either can have been.
    /// </summary>
    /// <param name="frame">A frame of x64 code, below the runtime's frame of a fault.</param>
    /// <param name="registers">The registers that the runtime kept of the fault.</param>
    /// <param name="dac">The runtime's data access library, which knows where the frame's code starts; null when it is not at hand.</param>
    /// <param name="marked">Whether the runtime marked the registers, so that no helper was refused.</param>
    public static bool? IsOwn(ClrStackFrame frame, X64Registers registers, DacProcess? dac, bool marked = false)
    {
        ClrRuntime runtime = frame.Thread!.Runtime;
        ulong address = frame.InstructionPointer;
        var targets = new NativeDisassembler.TargetResolver(runtime, 64, []);
        return IsOwn(runtime.DataTarget.DataReader, address, Start(dac, address), registers, i => targets.For(i), marked);
    }

    /// <summary>The same, of an address in code.</summary>
    /// <param name="memory">The dump's memory.</param>
    /// <param name="address">Where the method was.</param>
    /// <param name="start">Where its code starts; 0 when that is not known.</param>
    /// <param name="registers">The registers that the runtime kept of the fault.</param>
    /// <param name="targets">What a call reaches; null when that is not known.</param>
    /// <param name="marked">Whether the runtime marked the registers, so that no helper was refused.</param>
    internal static bool? IsOwn(IDataReader memory, ulong address, ulong start, X64Registers registers, Func<Instruction, CallTarget?> targets, bool marked = false)
    {
        Instruction? next = Decode(memory, address);
        if (next?.Mnemonic is Mnemonic.Div or Mnemonic.Idiv)
        {
            return true;
        }

        IReadOnlyList<IReadOnlyList<Instruction>> ways = Before(memory, address, start);
        (List<CallTarget> calls, bool certain) = Calls(ways, address == start, targets);
        bool windows = memory.TargetPlatform == OSPlatform.Windows;
        (Register first, Register second) = windows ? (Register.RCX, Register.RDX) : (Register.RDI, Register.RSI);
        if (calls is [] || (marked && (calls.TrueForAll(static c => c.Helper is not null) || !IsNull(registers, first))))
        {
            return true;
        }

        bool? inStub = marked ? IsInStub(memory, registers, first) : null;
        if (inStub == false)
        {
            return true;
        }

        // The runtime passes on what happens in a stub, which reads the object of the call, and in the helpers that write
        // memory. All others give the exception a frame of their own, or end the process.
        List<(Register Base, ulong? Address)> accesses = next is { } instruction ? Accesses(instruction, registers) : [];
        Register? pointer = accesses.Where(static a => a.Address < NativeFaults.NullPage).Select(static a => (Register?)a.Base).FirstOrDefault();
        bool own = pointer is not null;
        if (!own && !certain && inStub is null && (next is null || accesses.Exists(a => a.Address is not { } at || !memory.Read(at, out byte _))))
        {
            return null;
        }

        if (marked)
        {
            // A method that returned can have left the registers of a stub that it went through itself.
            return !own ? false : IsLostByCalls(pointer!.Value, windows) ? true : inStub == true && ways.All(w => IsThroughCell(w[^1], registers)) ? false : null;
        }

        Register[] missing = [.. calls.SelectMany(IEnumerable<Register> (c) => c.Helper is { } helper && Contains(helper, "ByRef") ? [Register.RSI, Register.RDI]
            : c.Helper is { } copies && Contains(copies, "MemCpy") ? [first, second]
            : [first]).Distinct().Where(r => IsNull(registers, r))];
        return missing is [] ? own
            : calls.Exists(static c => !IsKnown(c)) ? (!own ? false : IsLostByCalls(pointer!.Value, windows) ? true : null)
            : !calls.Exists(static c => Writes(c.Helper)) ? own
            : !own ? false
            : missing.Select(r => HasArgument(ways, r, registers)).ToArray() is var passed && Array.Exists(passed, static p => p == true) ? false
            : Array.TrueForAll(passed, static p => p == false) ? true : null;
    }

    // Whether the registers are those of a stub that finds the method of an interface: one keeps where the call read its address
    // from, and reads the type of the object. The one for a single type first takes that type into a register, to compare it
    // with. Null when the dump lacks the stub, and for one that finds the methods of many types.
    private static bool? IsInStub(IDataReader memory, X64Registers registers, Register by)
    {
        byte[] bytes = new byte[ReadOfStub];
        if (registers.ValueOf(Register.R11) is not { } cell || !memory.ReadPointer(cell, out ulong stub) || memory.Read(stub, bytes) is not (> 0 and var read))
        {
            return null;
        }

        Instruction[] code = [.. Decoder.Create(64, bytes.AsSpan(0, read).ToArray(), stub).TakeWhile(static i => !i.IsInvalid)];
        int reads = Array.FindIndex(code, i => i is { MemoryIndex: Register.None, MemoryDisplacement64: 0 } && i.MemoryBase == by);
        return reads < 0 ? false
            : reads == 1 && code[0] is { Mnemonic: Mnemonic.Mov, Op0Register: var type } expected && code[1].Mnemonic == Mnemonic.Cmp && code[1].Op1Register == type
                ? registers.ValueOf(type) == (expected.Op1Kind == OpKind.Immediate64 ? expected.Immediate64 : expected.IsIPRelativeMemoryOperand && memory.ReadPointer(expected.MemoryDisplacement64, out ulong from) ? from : null)
                    ? true : null
            : null;
    }

    // Whether a call is one of an interface: it passes its stub where it reads the address of the stub from.
    private static bool IsThroughCell(in Instruction call, X64Registers registers) => call.Op0Kind == OpKind.Memory
        && call.TryGetVirtualAddress(operand: 0, elementIndex: 0, out ulong cell, registers.TryGetOperand) && cell == registers.ValueOf(Register.R11);

    // Whether a register has what the code puts there for the call before an address. It has something else when the method
    // came to the address by a jump around the call. Null when the code does not tell.
    private static bool? HasArgument(IReadOnlyList<IReadOnlyList<Instruction>> ways, Register register, X64Registers registers)
    {
        ulong? value = registers.ValueOf(register);
        var info = new InstructionInfoFactory();
        Instruction[] sets = [.. ways.Select(w => w.LastOrDefault(i => i.Op0Kind == OpKind.Register && i.Op0Register.GetFullRegister() == register && info.GetInfo(i).Op0Access is not OpAccess.Read))
            .Where(static i => !i.IsInvalid).DistinctBy(static i => i.IP)
            // Bytes that are read from the middle of an instruction can give another one.
            .Where(i => ways.All(w => w[0].IP > i.IP || w.Any(o => o.IP == i.IP)))];
        if (sets is not [{ Op0Register: var given } set] || given != register)
        {
            // A helper writes at a field, and none is where its object starts.
            return value == 0 ? false : null;
        }

        return set.Mnemonic switch
        {
            Mnemonic.Lea => set.TryGetVirtualAddress(operand: 1, elementIndex: 0, out ulong at, registers.TryGetOperand) ? at == value : null,
            Mnemonic.Mov when set.Op1Kind == OpKind.Register => registers.ValueOf(set.Op1Register) is { } from ? from == value : null,
            Mnemonic.Mov when set.Op1Kind == OpKind.Immediate64 => set.Immediate64 == value,
            // To the address of an object, which was null then.
            Mnemonic.Add when set.Op1Kind is OpKind.Immediate8to64 or OpKind.Immediate32to64 => (ulong)set.Immediate32to64 == value,
            _ => null,
        };
    }

    private static bool IsKnown(CallTarget target) => target is not { Method: null, Helper: null };

    private static bool Writes(string? helper) =>
        helper is not null && (Contains(helper, "WriteBarrier") || Contains(helper, "ASSIGN") || Contains(helper, "MemSet") || Contains(helper, "MemCpy"));

    private static bool Contains(string helper, string part) => helper.Contains(part, StringComparison.OrdinalIgnoreCase);

    private static ulong Start(DacProcess? dac, ulong address) =>
        dac?.CodeHeaderAt(address) is not { } code ? 0
            : address - code.Start < code.HotSize || code.ColdStart == 0 ? code.Start
            : code.ColdStart;

    // What the call that ends at an address reaches: none when another instruction ends there, and more than one, or an unknown
    // one, where the dump has too few bytes before the address to tell. It is certain when no other instruction can end there.
    // Bytes that are read from the middle of an instruction can look like a call, but do not lead to what the runtime knows.
    private static (List<CallTarget> Calls, bool Certain) Calls(IReadOnlyList<IReadOnlyList<Instruction>> ways, bool isFirst, Func<Instruction, CallTarget?> targets)
    {
        if (ways is [])
        {
            return isFirst ? ([], true) : ([s_unknown], false);
        }

        Instruction[] before = [.. ways.Select(static w => w[^1]).DistinctBy(static i => i.IP)];
        List<CallTarget> calls = [.. before.Where(static i => i.FlowControl is FlowControl.Call or FlowControl.IndirectCall).Select(i => targets(i) ?? s_unknown)];
        return calls.FindAll(IsKnown) is { Count: > 0 } known ? (known, true) : (calls, calls.Count == before.Length);
    }

    /// <summary>Whether a call can end at an address of a method's code, as far as the bytes before it tell.</summary>
    /// <param name="session">The open dump.</param>
    /// <param name="address">The address.</param>
    public static bool MayFollowCall(DumpSession session, ulong address)
    {
        IDataReader memory = session.Target.DataReader;
        return memory.Read(address - LongestCall, stackalloc byte[LongestCall]) != LongestCall
            || Before(memory, address, Start(session.Dac, address)).Any(static w => w[^1].FlowControl is FlowControl.Call or FlowControl.IndirectCall);
    }

    // The ways to read the code before an address, as far as the dump has it and the method goes.
    private static IReadOnlyList<IReadOnlyList<Instruction>> Before(IDataReader memory, ulong address, ulong first)
    {
        byte[] bytes = new byte[ReadBefore];
        int read = 0;
        while (read < bytes.Length && address - (ulong)read > first && memory.Read(address - (ulong)read - 1, bytes.AsSpan(bytes.Length - read - 1, 1)) == 1)
        {
            read++;
        }

        return NativeCode.WaysTo(address, bytes[^read..], fromStart: address - (ulong)read == first);
    }

    private static Instruction? Decode(IDataReader memory, ulong address)
    {
        byte[] bytes = new byte[LongestInstruction];
        int read = memory.Read(address, bytes);
        return read > 0 && Decoder.Create(64, bytes.AsSpan(0, read).ToArray(), address).Decode() is { IsInvalid: false } instruction ? instruction : null;
    }

    // Where an instruction reads or writes, and the register that the address comes from; no address where a register is missing.
    private static List<(Register Base, ulong? Address)> Accesses(in Instruction instruction, X64Registers registers) =>
    [
        .. new InstructionInfoFactory().GetInfo(instruction).GetUsedMemory().Where(static used => used.Access is not (OpAccess.None or OpAccess.NoMemAccess))
            .Select(used => (used.Base, used.TryGetVirtualAddress(0, out ulong at, registers.TryGetOperand) ? at : (ulong?)null)),
    ];

    // Whether code has to set a register again after a call before it uses it, so that no call ends right before an instruction
    // that uses it.
    private static bool IsLostByCalls(Register register, bool windows) =>
        register is Register.RCX or Register.RDX or Register.R8 or Register.R9 or Register.R10 or Register.R11 || (!windows && register is Register.RDI or Register.RSI);

    private static bool IsNull(X64Registers registers, Register register) => registers.ValueOf(register) < NativeFaults.NullPage;
}
