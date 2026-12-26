// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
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
        IDataReader memory = runtime.DataTarget.DataReader;
        ulong address = frame.InstructionPointer;
        Instruction? next = Decode(memory, address);
        if (next?.Mnemonic is Mnemonic.Div or Mnemonic.Idiv || CallsBefore(runtime, memory, address, Start(dac, address)) is not { Count: > 0 } calls)
        {
            return true;
        }

        // The runtime passes on what happens in a stub, which reads the object of the call, and in the helpers that write
        // memory. All others give the exception a frame of their own, or end the process.
        Register? pointer = next is { } instruction ? NullPointer(instruction, registers) : null;
        bool own = pointer is not null;
        (Register first, Register second) = memory.TargetPlatform == OSPlatform.Windows ? (Register.RCX, Register.RDX) : (Register.RDI, Register.RSI);
        bool called = calls.Any(c => c.Helper is { } helper && Contains(helper, "ByRef") ? IsNull(registers, Register.RSI) || IsNull(registers, Register.RDI)
            : IsNull(registers, first) || (c.Helper is { } copies && Contains(copies, "MemCpy") && IsNull(registers, second)));
        return called && calls.Any(static c => c is { Method: null, Helper: null }) ? (!own ? false : IsLostByCalls(pointer!.Value) ? true : null)
            : called && calls.Any(static c => Writes(c.Helper)) ? false
            : own;
    }

    private static bool Writes(string? helper) =>
        helper is not null && (Contains(helper, "WriteBarrier") || Contains(helper, "ASSIGN") || Contains(helper, "MemSet") || Contains(helper, "MemCpy"));

    private static bool Contains(string helper, string part) => helper.Contains(part, StringComparison.OrdinalIgnoreCase);

    private static ulong Start(DacProcess? dac, ulong address) =>
        dac?.CodeHeaderAt(address) is not { } code ? 0
            : address - code.Start < code.HotSize || code.ColdStart == 0 ? code.Start
            : code.ColdStart;

    // What the call that ends at an address reaches; empty when another instruction ends there, and an unknown one where that
    // cannot be told.
    private static List<CallTarget> CallsBefore(ClrRuntime runtime, IDataReader memory, ulong address, ulong first)
    {
        byte[] bytes = new byte[ReadBefore];
        int read = 0;
        while (read < bytes.Length && address - (ulong)read > first && memory.Read(address - (ulong)read - 1, bytes.AsSpan(bytes.Length - read - 1, 1)) == 1)
        {
            read++;
        }

        // Read from another byte than the first of an instruction, code gives other instructions, but soon the same again.
        List<Instruction> last = [];
        for (int start = 0; start < Math.Min(read, address - (ulong)read == first ? 1 : LongestInstruction); start++)
        {
            var decoder = Decoder.Create(64, new ByteArrayCodeReader(bytes, bytes.Length - read + start, read - start), address - (ulong)(read - start));
            Instruction instruction = default;
            while (decoder.IP < address)
            {
                decoder.Decode(out instruction);
                if (instruction.IsInvalid)
                {
                    break;
                }
            }

            if (!instruction.IsInvalid)
            {
                last.Add(instruction);
            }
        }

        var targets = new NativeDisassembler.TargetResolver(runtime, 64, []);
        IGrouping<ulong, Instruction>[] ways = [.. last.GroupBy(static i => i.IP).OrderByDescending(static g => g.Count())];
        return address == first ? []
            : ways is [] ? [s_unknown]
            : [.. ways.Take(ways[0].Count() * 2 > last.Count ? 1 : ways.Length).Select(static g => g.First())
                .Where(static i => i.FlowControl is FlowControl.Call or FlowControl.IndirectCall).Select(i => targets.For(i) ?? s_unknown)];
    }

    private static Instruction? Decode(IDataReader memory, ulong address)
    {
        byte[] bytes = new byte[LongestInstruction];
        int read = memory.Read(address, bytes);
        return read > 0 && Decoder.Create(64, bytes.AsSpan(0, read).ToArray(), address).Decode() is { IsInvalid: false } instruction ? instruction : null;
    }

    // The register from which an instruction reads or writes where nothing is, as next to a null reference; none when the address
    // needs no register, and null when it reads and writes elsewhere.
    private static Register? NullPointer(in Instruction instruction, X64Registers registers)
    {
        foreach (UsedMemory used in new InstructionInfoFactory().GetInfo(instruction).GetUsedMemory())
        {
            if (used.Access is not (OpAccess.None or OpAccess.NoMemAccess) && used.TryGetVirtualAddress(0, out ulong at, registers.TryGetOperand) && at < NativeFaults.NullPage)
            {
                return used.Base;
            }
        }

        return null;
    }

    // Whether code has to set a register again after a call before it uses it, so that no call ends right before an instruction
    // that uses it.
    private static bool IsLostByCalls(Register register) => register is Register.RCX or Register.RDX or Register.R8 or Register.R9 or Register.R10 or Register.R11;

    private static bool IsNull(X64Registers registers, Register register) => registers.ValueOf(register) < NativeFaults.NullPage;
}
