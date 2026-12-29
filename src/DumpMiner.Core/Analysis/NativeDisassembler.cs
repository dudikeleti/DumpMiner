// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using Iced.Intel;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Decodes a method's native code into x86 or x64 instructions, and names what its calls and jumps out of the method
/// reach: a method, through a precode stub or an indirection cell when the code goes through one, or a JIT helper.
/// </summary>
internal static class NativeDisassembler
{
    /// <summary>Most bytes of code read for one region; a method's code is far smaller.</summary>
    private const ulong MaxRegionBytes = 1 << 20;

    /// <summary>A formatter that writes instructions as WinDbg and SOS write them.</summary>
    internal static MasmFormatter CreateFormatter()
    {
        var formatter = new MasmFormatter();
        formatter.Options.HexPrefix = "0x";
        formatter.Options.HexSuffix = null;
        formatter.Options.UppercaseHex = false;
        formatter.Options.FirstOperandCharIndex = 0;
        formatter.Options.SpaceAfterOperandSeparator = true;
        // Every memory operand with its size, branch targets without leading zeros.
        formatter.Options.MemorySizeOptions = MemorySizeOptions.Always;
        formatter.Options.BranchLeadingZeros = false;
        return formatter;
    }

    public static (MethodDisassembly? Disassembly, string? Note) Disassemble(DumpSession session, ClrRuntime runtime, ClrMethod method, IReadOnlyList<(ulong Start, ulong Size)> regions)
    {
        if (regions.Count == 0)
        {
            return (null, "There is no native code to disassemble.");
        }

        Architecture architecture = runtime.DataTarget.DataReader.Architecture;
        if (architecture is not (Architecture.X64 or Architecture.X86))
        {
            return (null, $"Native code of {architecture} processors is not disassembled yet; the IL-to-native map gives its ranges.");
        }

        int bitness = architecture == Architecture.X64 ? 64 : 32;
        var sources = new ModuleSources(session, method.Type.Module);
        ModuleFileSource? source = null;
        List<NativeInstruction> instructions = [];
        MasmFormatter formatter = CreateFormatter();
        var text = new StringOutput();
        var targets = new TargetResolver(runtime, bitness, regions);
        foreach ((ulong start, ulong size) in regions)
        {
            if (size > MaxRegionBytes)
            {
                return (null, $"The method's native code at {Hex.Address(start)} is larger than {MaxRegionBytes:N0} bytes; it is not disassembled.");
            }

            (byte[]? code, ModuleFileSource? regionSource) = ReadCode(session, runtime, ref sources, start, (int)size);
            if (code is null)
            {
                return (null, $"The dump lacks the method's native code at {Hex.Address(start)}, and {(sources.FileNote.Length > 0 ? sources.FileNote : "the code is not in a module's file.")}");
            }

            source = source is null or ModuleFileSource.Dump ? regionSource : source;
            var decoder = Decoder.Create(bitness, new ByteArrayCodeReader(code), start);
            ulong end = start + size;
            while (decoder.IP < end)
            {
                decoder.Decode(out Instruction instruction);
                formatter.Format(instruction, text);
                string formatted = text.ToStringAndReset();
                instructions.Add(new NativeInstruction(
                    Hex.Address(instruction.IP),
                    Convert.ToHexStringLower(code, (int)(instruction.IP - start), instruction.Length),
                    instruction.IsInvalid ? "(bad)" : formatted,
                    targets.For(instruction)));
            }
        }

        return (new MethodDisassembly
        {
            Architecture = architecture == Architecture.X64 ? "x64" : "x86",
            Source = source ?? ModuleFileSource.Dump,
            Instructions = instructions,
        }, null);
    }

    /// <summary>
    /// Reads code from the dump; code compiled ahead of time is in a module's image, which a Windows heap dump lacks,
    /// so that code is read from the same build of the module's file instead.
    /// </summary>
    /// <param name="session">The open dump.</param>
    /// <param name="runtime">The runtime.</param>
    /// <param name="sources">
    /// The method's module. It becomes the module whose image holds the code, which can be another one: a generic method is
    /// compiled into the image of the module that uses it, and so is the stub that resumes an async method.
    /// </param>
    /// <param name="start">The address of the code.</param>
    /// <param name="size">The size of the code.</param>
    internal static (byte[]? Code, ModuleFileSource? Source) ReadCode(DumpSession session, ClrRuntime runtime, ref ModuleSources sources, ulong start, int size)
    {
        byte[] code = new byte[size];
        if (runtime.DataTarget.DataReader.Read(start, code) == size)
        {
            return (code, ModuleFileSource.Dump);
        }

        if (!Holds(sources.Module) && runtime.EnumerateModules().FirstOrDefault(Holds) is { } holder)
        {
            sources = new ModuleSources(session, holder);
        }

        ClrModule module = sources.Module;
        if (!Holds(module) || sources.NativeFile() is not { } file)
        {
            return (null, null);
        }

        try
        {
            using var pe = new PEReader(File.OpenRead(file.Path));
            PEMemoryBlock block = pe.GetSectionData((int)(start - module.ImageBase));
            return block.Length >= size ? (block.GetContent(0, size).ToArray(), file.Source) : (null, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            return (null, null);
        }

        bool Holds(ClrModule image) => image.ImageBase != 0 && start >= image.ImageBase && start + (ulong)size <= image.ImageBase + image.Size;
    }

    /// <summary>
    /// Names what calls and jumps out of a method reach. An address that is not a method's code or a JIT helper is
    /// followed as a stub: a precode (whose data names the method descriptor and points at the method's code once it has
    /// some), a call counting stub, or a jump stub, each read from the dump instruction by instruction.
    /// </summary>
    internal sealed class TargetResolver(ClrRuntime runtime, int bitness, IReadOnlyList<(ulong Start, ulong Size)> regions)
    {
        /// <summary>Most stubs followed from one call: precode, then call counting stub, then the code.</summary>
        private const int MaxHops = 4;

        /// <summary>Most instructions decoded in one stub; precodes and call counting stubs have four at most.</summary>
        private const int MaxStubInstructions = 8;

        private const int StubBytes = 64;

        /// <summary>
        /// How far above its code a precode keeps its data, whose first field is the address the precode jumps to: 16 KiB
        /// on .NET 7 and later, 4 KiB where the runtime uses the system page. Only a precode whose first instruction reads
        /// that very field counts.
        /// </summary>
        private static readonly ulong[] PrecodeDataOffsets = [0x4000, 0x1000];

        private readonly IDataReader _reader = runtime.DataTarget.DataReader;
        private readonly Dictionary<(ulong Address, ulong Cell), Reached> _reached = [];

        public CallTarget? For(in Instruction instruction)
        {
            if (instruction.FlowControl is not (FlowControl.Call or FlowControl.IndirectCall or FlowControl.UnconditionalBranch or FlowControl.IndirectBranch))
            {
                return null;
            }

            ulong? cell = null;
            ulong address;
            if (IsNearBranch(instruction))
            {
                address = instruction.NearBranchTarget;
                // A jump within the method is a branch, not a way out of it.
                if (instruction.FlowControl == FlowControl.UnconditionalBranch && regions.Any(r => address >= r.Start && address < r.Start + r.Size))
                {
                    return null;
                }
            }
            else if (Slot(instruction) is { } slot)
            {
                cell = slot;
                if (!_reader.ReadPointer(slot, out address))
                {
                    return new CallTarget { Address = null, Cell = Hex.Address(slot), Method = null, Helper = null, ThroughStub = false };
                }
            }
            else
            {
                return null;
            }

            if (!_reached.TryGetValue((address, cell ?? 0), out Reached reached))
            {
                reached = Follow(address, 0);
                if (reached.Method is null && reached.Helper is null && cell is { } slot)
                {
                    reached = PrecodeOwning(slot);
                }

                _reached[(address, cell ?? 0)] = reached;
            }

            return new CallTarget
            {
                Address = Hex.Address(address),
                Cell = cell is { } c ? Hex.Address(c) : null,
                Method = reached.Method,
                Helper = reached.Helper,
                ThroughStub = reached.Hops > 0 || (reached.Method is not null && !reached.ByCode),
            };
        }

        private Reached Follow(ulong address, int hops)
        {
            if (ClrCode.MethodAt(runtime, address) is { } method)
            {
                return new Reached(ClrMapping.Method(method), null, true, hops);
            }

            if (runtime.GetJitHelperFunctionName(address) is { Length: > 0 } helper)
            {
                return new Reached(null, helper, false, hops);
            }

            byte[] bytes = new byte[StubBytes];
            int read = hops < MaxHops ? _reader.Read(address, bytes) : 0;
            if (read == 0)
            {
                return default;
            }

            var code = new ByteArrayCodeReader(bytes, 0, read);
            var decoder = Decoder.Create(bitness, code, address);
            ulong end = address + (ulong)read;
            ulong? loaded = null;
            MethodRef? described = null;
            for (int i = 0; i < MaxStubInstructions && decoder.IP < end; i++)
            {
                decoder.Decode(out Instruction instruction);
                if (instruction.IsInvalid || instruction.FlowControl is FlowControl.Return or FlowControl.Interrupt or FlowControl.Exception)
                {
                    break;
                }

                // A precode loads its method descriptor into a register and goes on: r10 on x64, eax on x86; from its data page
                // since .NET 7, as an immediate before. On x86 a move that does nothing can come before the jump.
                if (instruction.Mnemonic == Mnemonic.Mov && instruction.Op0Kind == OpKind.Register)
                {
                    loaded = instruction.Op1Kind == OpKind.Register && instruction.Op1Register == instruction.Op0Register ? loaded
                        : instruction.Op0Register == (bitness == 64 ? Register.R10 : Register.EAX) ? Loaded(instruction)
                        : null;
                    continue;
                }

                if (instruction.FlowControl is FlowControl.Call or FlowControl.IndirectCall)
                {
                    break;
                }

                if (instruction.FlowControl is not (FlowControl.UnconditionalBranch or FlowControl.IndirectBranch))
                {
                    loaded = null;
                    continue;
                }

                if (loaded is { } methodDesc)
                {
                    described ??= runtime.GetMethodByHandle(methodDesc) is { } precodes ? ClrMapping.Method(precodes) : null;
                    loaded = null;
                }

                ulong next;
                if (IsNearBranch(instruction))
                {
                    next = instruction.NearBranchTarget;
                }
                else if (Slot(instruction) is not { } target || !_reader.ReadPointer(target, out next))
                {
                    break;
                }

                // A precode whose method was not compiled yet jumps to its own next instruction, which loads the descriptor.
                if (next > instruction.IP && next < end)
                {
                    code.Position = (int)(next - address);
                    decoder.IP = next;
                    continue;
                }

                Reached further = Follow(next, hops + 1);
                return further.ByCode || further.Helper is not null || described is null ? further : new Reached(described, null, false, hops + 1);
            }

            return described is null ? default : new Reached(described, null, false, hops + 1);
        }

        /// <summary>
        /// The method whose precode keeps its target in <paramref name="cell"/>. Code calls through that slot of the precode,
        /// so the call needs no stub of its own; what the slot points at (a call counting stub, the method's code) may be
        /// memory the dump lacks, but the precode itself, a data page below the slot, names the method.
        /// </summary>
        private Reached PrecodeOwning(ulong cell)
        {
            foreach (ulong offset in PrecodeDataOffsets)
            {
                ulong stub = cell - offset;
                byte[] bytes = new byte[16];
                int read = _reader.Read(stub, bytes);
                if (read == 0)
                {
                    continue;
                }

                var decoder = Decoder.Create(bitness, new ByteArrayCodeReader(bytes, 0, read), stub);
                decoder.Decode(out Instruction first);
                if (first.Mnemonic == Mnemonic.Jmp && Slot(first) == cell && ClrCode.MethodAt(runtime, stub) is { } method)
                {
                    return new Reached(ClrMapping.Method(method), null, false, 1);
                }
            }

            return default;
        }

        // What a load puts in its register; null when that is not known, or nothing.
        private ulong? Loaded(in Instruction instruction) =>
            (instruction.Op1Kind is OpKind.Immediate64 or OpKind.Immediate32 or OpKind.Immediate32to64 ? instruction.GetImmediate(1)
                : Slot(instruction) is { } slot && _reader.ReadPointer(slot, out ulong value) ? value : 0) is not 0 and var loaded ? loaded : null;

        private static bool IsNearBranch(in Instruction instruction) =>
            instruction.Op0Kind is OpKind.NearBranch64 or OpKind.NearBranch32 or OpKind.NearBranch16;

        /// <summary>The memory a call, jump or load reads its address from, when the instruction names it: relative to the instruction on x64, absolute on x86.</summary>
        private static ulong? Slot(in Instruction instruction)
        {
            int operand = instruction.Mnemonic == Mnemonic.Mov ? 1 : 0;
            if (instruction.OpCount <= operand || instruction.GetOpKind(operand) != OpKind.Memory)
            {
                return null;
            }

            if (instruction.IsIPRelativeMemoryOperand)
            {
                return instruction.IPRelativeMemoryAddress;
            }

            return instruction.MemoryBase == Register.None && instruction.MemoryIndex == Register.None ? instruction.MemoryDisplacement64 : null;
        }

        /// <param name="Method">The method reached, or the one a precode on the way names.</param>
        /// <param name="Helper">The JIT helper reached.</param>
        /// <param name="ByCode">Whether <paramref name="Method"/> was found by its code rather than named by a precode.</param>
        /// <param name="Hops">Stubs followed before the method or helper.</param>
        private readonly record struct Reached(MethodRef? Method, string? Helper, bool ByCode, int Hops);
    }
}
