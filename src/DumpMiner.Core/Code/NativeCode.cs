// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Native;
using Iced.Intel;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>The x64 instructions of one compiled version of a method, with the ways between them.</summary>
internal sealed class NativeCode
{
    // The registers a call need not preserve, by X64Registers' numbers: rax, rcx, rdx, r8 to r11, and on Unix rsi and rdi.
    private const int WindowsVolatile = 0b0000_1111_0000_0111;
    private const int UnixVolatile = WindowsVolatile | 0b1100_0000;

    private const uint MaxBytes = 1 << 20;
    private const string ThrowHelpers = "Internal.Runtime.CompilerHelpers.ThrowHelpers.";

    private readonly Dictionary<ulong, int> _byAddress = [];
    private readonly List<int>[] _before;
    private readonly (int Registers, bool Calls)[] _writes;
    private readonly Func<Instruction, CallTarget?> _targets;
    private readonly int[] _arguments;

    /// <summary>Creates the code from its instructions.</summary>
    /// <param name="instructions">The instructions, by address.</param>
    /// <param name="windows">Whether it follows the calling convention of Windows, else that of the other systems.</param>
    /// <param name="targets">What a call reaches; null when that is not known.</param>
    public NativeCode(IReadOnlyList<Instruction> instructions, bool windows, Func<Instruction, CallTarget?> targets)
    {
        Instructions = instructions;
        Volatile = windows ? WindowsVolatile : UnixVolatile;
        _arguments = windows ? [1, 2, 8, 9] : [7, 6, 2, 1, 8, 9];
        _targets = targets;
        _before = new List<int>[instructions.Count];
        _writes = new (int, bool)[instructions.Count];
        var info = new InstructionInfoFactory();
        for (int i = 0; i < instructions.Count; i++)
        {
            _byAddress.Add(instructions[i].IP, i);
            _before[i] = [];
            bool calls = instructions[i].FlowControl is FlowControl.Call or FlowControl.IndirectCall;
            int written = calls ? Volatile : 0;
            foreach (UsedRegister used in info.GetInfo(instructions[i]).GetUsedRegisters())
            {
                if (used.Access is OpAccess.Write or OpAccess.CondWrite or OpAccess.ReadWrite or OpAccess.ReadCondWrite && Number(used.Register) is { } register)
                {
                    written |= 1 << register;
                }
            }

            // A call moves the stack pointer and back.
            _writes[i] = (calls ? written & ~(1 << X64Registers.Rsp) : written, calls);
        }

        for (int i = 0; i < instructions.Count; i++)
        {
            Instruction instruction = instructions[i];
            if (instruction.FlowControl is not (FlowControl.UnconditionalBranch or FlowControl.IndirectBranch or FlowControl.Return or FlowControl.Interrupt or FlowControl.Exception)
                && i + 1 < instructions.Count && instructions[i + 1].IP == instruction.NextIP && !Throws(i))
            {
                _before[i + 1].Add(i);
            }

            if (instruction.FlowControl is FlowControl.UnconditionalBranch or FlowControl.ConditionalBranch && _byAddress.TryGetValue(instruction.NearBranchTarget, out int target))
            {
                _before[target].Add(i);
            }
        }
    }

    public IReadOnlyList<Instruction> Instructions { get; }

    /// <summary>The registers a call need not preserve, a bit for each of <see cref="X64Registers"/>' numbers.</summary>
    public int Volatile { get; }

    /// <summary>The register that passes a call's first argument.</summary>
    public int FirstArgument => _arguments[0];

    /// <summary>The code that the runtime compiled and that holds an address; null when no method's code does, the dump lacks it, or it is not x64.</summary>
    public static NativeCode? At(DumpSession session, ClrRuntime runtime, ClrModule module, ulong address)
    {
        IDataReader memory = session.Target.DataReader;
        if (memory.Architecture != Architecture.X64 || session.Dac?.CodeHeaderAt(address) is not { } header || header.Size is 0 or > MaxBytes)
        {
            return null;
        }

        (ulong Start, ulong Size)[] regions = header is { ColdStart: not 0, ColdSize: not 0 }
            ? [(header.Start, header.HotSize), (header.ColdStart, header.ColdSize)]
            : [(header.Start, header.Size)];
        var sources = new ModuleSources(session, module);
        List<Instruction> instructions = [];
        foreach ((ulong start, ulong size) in regions)
        {
            if (NativeDisassembler.ReadCode(session, runtime, module, sources, start, (int)size) is not ({ } code, _))
            {
                return null;
            }

            var decoder = Decoder.Create(64, new ByteArrayCodeReader(code), start);
            while (decoder.IP < start + size)
            {
                decoder.Decode(out Instruction instruction);
                instructions.Add(instruction);
            }
        }

        var targets = new NativeDisassembler.TargetResolver(runtime, 64, regions);
        return new NativeCode(instructions, memory.TargetPlatform == OSPlatform.Windows, i => targets.For(i));
    }

    /// <summary>The position of the instruction that starts at an address; -1 when none does.</summary>
    public int IndexOf(ulong address) => _byAddress.GetValueOrDefault(address, -1);

    /// <summary>The position of the instruction that ends at an address, as a call does at its return address; -1 when none does.</summary>
    public int IndexBefore(ulong address)
    {
        for (int length = 1; length <= 15; length++)
        {
            if (_byAddress.TryGetValue(address - (ulong)length, out int index) && Instructions[index].NextIP == address)
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>The instructions that can run right before the one at a position.</summary>
    public IReadOnlyList<int> Before(int index) => _before[index];

    public bool Writes(int index, int register) => (_writes[index].Registers & (1 << register)) != 0;

    public bool IsCall(int index) => _writes[index].Calls;

    /// <summary>The register that passes a call's argument, counting from 0 those that are no struct and no fraction; null for one passed on the stack.</summary>
    public int? Argument(int index) => index < _arguments.Length ? _arguments[index] : null;

    /// <summary>What the call at a position reaches; null when that is not known.</summary>
    public CallTarget? Target(int index) => _targets(Instructions[index]);

    /// <summary>The number <see cref="X64Registers"/> gives a general-purpose register or a part of it; null for any other register.</summary>
    public static int? Number(Register register) => register.IsGPR() ? register.GetFullRegister() - Register.RAX : null;

    // Code that is not optimized calls what throws, such as for an index out of range, right behind the branch that skips the call.
    private bool Throws(int index)
    {
        return index > 0 && IsCall(index) && Instructions[index - 1] is { FlowControl: FlowControl.ConditionalBranch } skips && skips.NearBranchTarget == Instructions[index].NextIP
            && Target(index)?.Method?.Name.StartsWith(ThrowHelpers, StringComparison.Ordinal) == true;
    }
}
