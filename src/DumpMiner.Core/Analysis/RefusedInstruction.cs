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
/// </summary>
internal static class RefusedInstruction
{
    private const int LongestInstruction = 15;
    private const int ReadBefore = 64;

    private static readonly CallTarget s_unknown = new() { Address = null, Cell = null, Method = null, Helper = null, ThroughStub = false };

    /// <summary>
    /// Whether the instruction at a frame's address was refused; false when a stub or a helper was that the method called
    /// right before it, and null when either can have been.
    /// </summary>
    /// <param name="frame">A frame of x64 code, below the runtime's frame of a fault.</param>
    /// <param name="registers">The registers that the runtime kept of the fault.</param>
    /// <param name="dac">The runtime's data access library, which knows where the frame's code starts; null when it is not at hand.</param>
    public static bool? IsOwn(ClrStackFrame frame, X64Registers registers, DacProcess? dac)
    {
        ClrRuntime runtime = frame.Thread!.Runtime;
        ulong address = frame.InstructionPointer;
        var targets = new NativeDisassembler.TargetResolver(runtime, 64, []);
        return IsOwn(runtime.DataTarget.DataReader, address, Start(dac, address), registers, i => targets.For(i));
    }

    /// <summary>The same, of an address in code.</summary>
    /// <param name="memory">The dump's memory.</param>
    /// <param name="address">Where the method was.</param>
    /// <param name="start">Where its code starts; 0 when that is not known.</param>
    /// <param name="registers">The registers that the runtime kept of the fault.</param>
    /// <param name="targets">What a call reaches; null when that is not known.</param>
    internal static bool? IsOwn(IDataReader memory, ulong address, ulong start, X64Registers registers, Func<Instruction, CallTarget?> targets)
    {
        Instruction? next = Decode(memory, address);
        if (next?.Mnemonic is Mnemonic.Div or Mnemonic.Idiv)
        {
            return true;
        }

        (List<CallTarget> calls, bool certain) = CallsBefore(memory, address, start, targets);
        if (calls is [])
        {
            return true;
        }

        // The runtime passes on what happens in a stub, which reads the object of the call, and in the helpers that write
        // memory. All others give the exception a frame of their own, or end the process.
        List<(Register Base, ulong? Address)> accesses = next is { } instruction ? Accesses(instruction, registers) : [];
        Register? pointer = accesses.Where(static a => a.Address < NativeFaults.NullPage).Select(static a => (Register?)a.Base).FirstOrDefault();
        bool own = pointer is not null;
        if (!own && !certain && (next is null || accesses.Exists(a => a.Address is not { } at || !memory.Read(at, out byte _))))
        {
            return null;
        }

        bool windows = memory.TargetPlatform == OSPlatform.Windows;
        (Register first, Register second) = windows ? (Register.RCX, Register.RDX) : (Register.RDI, Register.RSI);
        bool called = calls.Exists(c => c.Helper is { } helper && Contains(helper, "ByRef") ? IsNull(registers, Register.RSI) || IsNull(registers, Register.RDI)
            : IsNull(registers, first) || (c.Helper is { } copies && Contains(copies, "MemCpy") && IsNull(registers, second)));
        return called && calls.Exists(static c => !IsKnown(c)) ? (!own ? false : IsLostByCalls(pointer!.Value, windows) ? true : null)
            : called && calls.Exists(static c => Writes(c.Helper)) ? false
            : own;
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
    private static (List<CallTarget> Calls, bool Certain) CallsBefore(IDataReader memory, ulong address, ulong first, Func<Instruction, CallTarget?> targets)
    {
        byte[] bytes = new byte[ReadBefore];
        int read = 0;
        while (read < bytes.Length && address - (ulong)read > first && memory.Read(address - (ulong)read - 1, bytes.AsSpan(bytes.Length - read - 1, 1)) == 1)
        {
            read++;
        }

        IReadOnlyList<Instruction> before = NativeCode.EndingAt(address, bytes[^read..], fromStart: address - (ulong)read == first);
        if (before is [] && address != first)
        {
            return ([s_unknown], false);
        }

        List<CallTarget> calls = [.. before.Where(static i => i.FlowControl is FlowControl.Call or FlowControl.IndirectCall).Select(i => targets(i) ?? s_unknown)];
        return calls.FindAll(IsKnown) is { Count: > 0 } known ? (known, true) : (calls, calls.Count == before.Count);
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
