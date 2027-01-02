// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Native;
using Iced.Intel;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>
/// The x64 instructions of one compiled version of a method, with the ways between them: all of them, or, where the dump
/// lacks the rest, those next to where a frame stopped.
/// </summary>
internal sealed class NativeCode
{
    // The registers a call need not preserve, by X64Registers' numbers: rax, rcx, rdx, r8 to r11, and on Unix rsi and rdi.
    private const int WindowsVolatile = 0b0000_1111_0000_0111;
    private const int UnixVolatile = WindowsVolatile | 0b1100_0000;

    // What a method returns is in rax, and the second half of a struct on Unix in rdx.
    private const int Rax = 0;
    private const int Rcx = 1;
    private const int Rdx = 2;

    private const uint MaxBytes = 1 << 20;
    private const int MaxInstructionBytes = 15;
    private const int MaxPartBytes = 1 << 10;

    // The first byte of a call through a cell.
    private const byte IndirectCall = 0xff;

    // No field, element or variable is further from where an instruction reads it.
    private const long MaxDisplacement = 1 << 24;

    // The system gives a program no memory at the lowest addresses.
    private const ulong MaxNumber = 0xffff;
    private const string ThrowHelpers = "Internal.Runtime.CompilerHelpers.ThrowHelpers.";

    private static readonly FrozenSet<Mnemonic> s_basic = FrozenSet.ToFrozenSet(
    [
        Mnemonic.Add, Mnemonic.And, Mnemonic.Bsf, Mnemonic.Bsr, Mnemonic.Bswap, Mnemonic.Bt, Mnemonic.Btc, Mnemonic.Btr, Mnemonic.Bts, Mnemonic.Call, Mnemonic.Cdq, Mnemonic.Cdqe,
        Mnemonic.Cmova, Mnemonic.Cmovae, Mnemonic.Cmovb, Mnemonic.Cmovbe, Mnemonic.Cmove, Mnemonic.Cmovg, Mnemonic.Cmovge, Mnemonic.Cmovl, Mnemonic.Cmovle, Mnemonic.Cmovne,
        Mnemonic.Cmovno, Mnemonic.Cmovnp, Mnemonic.Cmovns, Mnemonic.Cmovo, Mnemonic.Cmovp, Mnemonic.Cmovs, Mnemonic.Cmp, Mnemonic.Cmpxchg, Mnemonic.Cqo, Mnemonic.Cwd, Mnemonic.Cwde,
        Mnemonic.Dec, Mnemonic.Div, Mnemonic.Idiv, Mnemonic.Imul, Mnemonic.Inc, Mnemonic.Int3, Mnemonic.Ja, Mnemonic.Jae, Mnemonic.Jb, Mnemonic.Jbe, Mnemonic.Je, Mnemonic.Jg,
        Mnemonic.Jge, Mnemonic.Jl, Mnemonic.Jle, Mnemonic.Jmp, Mnemonic.Jne, Mnemonic.Jno, Mnemonic.Jnp, Mnemonic.Jns, Mnemonic.Jo, Mnemonic.Jp, Mnemonic.Js, Mnemonic.Lea,
        Mnemonic.Mov, Mnemonic.Movsd, Mnemonic.Movsq, Mnemonic.Movsx, Mnemonic.Movsxd, Mnemonic.Movzx, Mnemonic.Mul, Mnemonic.Neg, Mnemonic.Nop, Mnemonic.Not, Mnemonic.Or, Mnemonic.Pop,
        Mnemonic.Push, Mnemonic.Ret, Mnemonic.Rol, Mnemonic.Ror, Mnemonic.Sar, Mnemonic.Seta, Mnemonic.Setae, Mnemonic.Setb, Mnemonic.Setbe, Mnemonic.Sete, Mnemonic.Setg,
        Mnemonic.Setge, Mnemonic.Setl, Mnemonic.Setle, Mnemonic.Setne, Mnemonic.Setno, Mnemonic.Setnp, Mnemonic.Setns, Mnemonic.Seto, Mnemonic.Setp, Mnemonic.Sets, Mnemonic.Shl,
        Mnemonic.Shld, Mnemonic.Shr, Mnemonic.Shrd, Mnemonic.Stosd, Mnemonic.Stosq, Mnemonic.Sub, Mnemonic.Test, Mnemonic.Xadd, Mnemonic.Xchg, Mnemonic.Xor,
    ]);

    private readonly Dictionary<ulong, int> _byAddress = [];
    private readonly List<int>[] _before;
    private readonly List<int>[] _after;
    private readonly (int Registers, bool Calls)[] _writes;
    private readonly int[] _reads;
    private readonly Func<Instruction, CallTarget?> _targets;
    private readonly int[] _arguments;
    private IReadOnlyList<int>? _comparisons;
    private bool? _mayJumpOut;
    private bool? _hasFramePointer;

    /// <summary>Creates the code from its instructions.</summary>
    /// <param name="instructions">The instructions, by address.</param>
    /// <param name="windows">Whether it follows the calling convention of Windows, else that of the other systems.</param>
    /// <param name="targets">What a call reaches; null when that is not known.</param>
    /// <param name="isWhole">Whether these are all of the method's instructions.</param>
    /// <param name="hasStart">Whether a part of the instructions has the method's first.</param>
    public NativeCode(IReadOnlyList<Instruction> instructions, bool windows, Func<Instruction, CallTarget?> targets, bool isWhole = true, bool hasStart = false)
    {
        Instructions = instructions;
        IsWhole = isWhole;
        HasStart = isWhole || hasStart;
        Volatile = windows ? WindowsVolatile : UnixVolatile;
        _arguments = windows ? [1, 2, 8, 9] : [7, 6, 2, 1, 8, 9];
        _targets = targets;
        _before = new List<int>[instructions.Count];
        _after = new List<int>[instructions.Count];
        _writes = new (int, bool)[instructions.Count];
        _reads = new int[instructions.Count];
        var info = new InstructionInfoFactory();
        for (int i = 0; i < instructions.Count; i++)
        {
            _byAddress.Add(instructions[i].IP, i);
            _before[i] = [];
            _after[i] = [];
            bool calls = IsCall(instructions[i]);
            int written = calls ? Volatile : 0;
            foreach (UsedRegister used in info.GetInfo(instructions[i]).GetUsedRegisters())
            {
                if (used.Access is OpAccess.Write or OpAccess.CondWrite or OpAccess.ReadWrite or OpAccess.ReadCondWrite && Number(used.Register) is { } register)
                {
                    written |= 1 << register;
                }

                if (used.Access is OpAccess.Read or OpAccess.CondRead or OpAccess.ReadWrite or OpAccess.ReadCondWrite && Number(used.Register) is { } from)
                {
                    _reads[i] |= 1 << from;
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
                Follow(i, i + 1);
            }

            if (instruction.FlowControl is FlowControl.UnconditionalBranch or FlowControl.ConditionalBranch && _byAddress.TryGetValue(instruction.NearBranchTarget, out int target))
            {
                Follow(i, target);
            }
        }

        void Follow(int first, int second)
        {
            _before[second].Add(first);
            _after[first].Add(second);
        }
    }

    public IReadOnlyList<Instruction> Instructions { get; }

    /// <summary>Whether these are all of the method's instructions. Of a part, neither the first ones nor any other are known to be reached only from those before them.</summary>
    public bool IsWhole { get; }

    /// <summary>Whether the first instruction is the method's own first.</summary>
    public bool HasStart { get; }

    /// <summary>
    /// Whether the register for it holds the frame pointer. On Windows, code can do without one and use the register like any
    /// other. True also where the instructions that the dump has do not tell.
    /// </summary>
    public bool HasFramePointer => _hasFramePointer ??= FindFramePointer();

    /// <summary>
    /// The instructions that compare eight bytes, but for those with a small number; null when these are not all of the method's
    /// instructions.
    /// </summary>
    public IReadOnlyList<int>? Comparisons => _comparisons ??= !IsWhole ? null : [.. Instructions.Index().Where(static i => i.Item.Mnemonic == Mnemonic.Cmp
        && (i.Item.Op0Kind == OpKind.Memory || i.Item.Op1Kind == OpKind.Memory ? i.Item.MemorySize.GetSize() : i.Item.Op0Register.GetSize()) == sizeof(ulong)
        && !(i.Item.Op1Kind is OpKind.Immediate8to64 or OpKind.Immediate32to64 && i.Item.GetImmediate(1) <= MaxNumber)).Select(static i => i.Index)];

    /// <summary>
    /// Whether the method can end with a jump to another one, which then takes its place on the stack; also when these are not
    /// all of its instructions, and for a jump whose target is only known as the code runs.
    /// </summary>
    public bool MayJumpOut => _mayJumpOut ??= !IsWhole || Instructions.Any(i => i.FlowControl == FlowControl.IndirectBranch
        || (i.FlowControl == FlowControl.UnconditionalBranch && !_byAddress.ContainsKey(i.NearBranchTarget)));

    /// <summary>The registers a call need not preserve, a bit for each of <see cref="X64Registers"/>' numbers.</summary>
    public int Volatile { get; }

    /// <summary>The register that passes a call's first argument.</summary>
    public int FirstArgument => _arguments[0];

    /// <summary>The code that a frame ran, or the part of it that the dump has; null when no method's code holds the address, the dump has none of it, or it is not x64.</summary>
    /// <param name="session">The open dump.</param>
    /// <param name="runtime">The runtime.</param>
    /// <param name="module">The method's module.</param>
    /// <param name="address">The instruction the frame stopped at, or of a call, where it returns to.</param>
    /// <param name="returns">Whether a call returns there.</param>
    public static NativeCode? At(DumpSession session, ClrRuntime runtime, ClrModule module, ulong address, bool returns)
    {
        IDataReader memory = session.Target.DataReader;
        ulong inside = returns ? address - 1 : address;
        if (memory.Architecture != Architecture.X64 || Regions(session, inside) is not { Count: > 0 } regions)
        {
            return null;
        }

        var sources = new ModuleSources(session, module);
        var targets = new NativeDisassembler.TargetResolver(runtime, 64, regions);
        bool windows = memory.TargetPlatform == OSPlatform.Windows;
        List<Instruction> instructions = [];
        foreach ((ulong start, ulong size) in regions)
        {
            if (NativeDisassembler.ReadCode(session, runtime, ref sources, start, (int)size) is not ({ } code, _))
            {
                if (regions.FirstOrDefault(r => inside - r.Start < r.Size) is not { Size: > 0 } part)
                {
                    return null;
                }

                // An instruction starts where the map changes, but not where the part of it that is asked for does.
                ulong first = address - part.Start > MaxPartBytes ? address - MaxPartBytes - 1 : part.Start;
                IEnumerable<ulong> starts = session.Dac!.IlOffsets(first, address - first, inside).Select(static m => m.Start).Where(s => s != first || first == part.Start);
                return Part(memory, part.Start, part.Start + part.Size, address, returns, [.. starts], i => targets.For(i)) is { Count: > 0 } known
                    ? new NativeCode(known, windows, i => targets.For(i), isWhole: false, hasStart: known[0].IP == regions[0].Start)
                    : null;
            }

            instructions.AddRange(Decoded(code, start));
        }

        return new NativeCode(instructions, windows, i => targets.For(i));
    }

    /// <summary>Where the native code that holds an address is, its hot part first; empty when no method's code holds it.</summary>
    public static IReadOnlyList<(ulong Start, ulong Size)> Regions(DumpSession session, ulong address) =>
        session.Dac?.CodeHeaderAt(address) is not { Size: > 0 and <= MaxBytes } header ? []
            : header is { ColdStart: not 0, ColdSize: not 0 } ? [(header.Start, header.HotSize), (header.ColdStart, header.ColdSize)]
            : [(header.Start, header.Size)];

    /// <summary>
    /// The instructions next to an address where one starts, of which the dump need not have the first bytes: a heap dump
    /// that Windows wrote can hold the code of a frame only a few bytes to each side of where it stopped.
    /// </summary>
    /// <param name="memory">The dump's memory.</param>
    /// <param name="start">Where the code starts.</param>
    /// <param name="end">Where it ends.</param>
    /// <param name="address">The address, or the end of the code.</param>
    /// <param name="returns">Whether a call returns there.</param>
    /// <param name="starts">Addresses where an instruction is known to start, such as those of the runtime's map.</param>
    /// <param name="targets">What a call reaches; null when that is not known.</param>
    public static IReadOnlyList<Instruction> Part(
        IDataReader memory, ulong start, ulong end, ulong address, bool returns, IReadOnlyCollection<ulong> starts, Func<Instruction, CallTarget?> targets)
    {
        ulong first = address;
        ulong last = address;
        Span<byte> one = stackalloc byte[1];
        while (first > start && address - first < MaxPartBytes && memory.Read(first - 1, one) == 1)
        {
            first--;
        }

        while (last < end && last - address < MaxPartBytes && memory.Read(last, one) == 1)
        {
            last++;
        }

        byte[] bytes = new byte[last - first];
        if (memory.Read(first, bytes) != bytes.Length)
        {
            return [];
        }

        ulong from;
        if (first == start)
        {
            from = start;
        }
        else
        {
            // Other bytes than those of a call through a cell do not lead to a cell with a method or a helper of the runtime.
            // A relative call is no such sign: the bytes of a small negative number give one into the code next to it. Bytes
            // that read as a prefix can come before a call, so each is tried on its own.
            byte[] before = bytes[..(int)(address - first)];
            IEnumerable<ulong> calls = Enumerable.Range(0, before.Length).Where(at => before[at] == IndirectCall).Select(at => Decoded(before[at..], first + (ulong)at).First())
                .Where(i => i is { FlowControl: FlowControl.IndirectCall, IsIPRelativeMemoryOperand: true } && targets(i) is { Method: not null } or { Helper: not null }).Select(static i => i.IP);
            from = starts.Where(s => s >= first && s < address).Concat(calls).Append(FirstStart(before, first, start, end, returns) ?? address).Min();
        }

        return [.. Decoded(bytes[(int)(from - first)..], from).TakeWhile(static i => !i.IsInvalid)];
    }

    /// <summary>
    /// The first address where an instruction surely starts, in bytes that end where one does, but can begin within one.
    /// Null when there is none.
    /// </summary>
    /// <remarks>
    /// Read from another byte, code gives other instructions, but soon the same again. So where all ways that start further
    /// back have an instruction start, one does, unless the code's own first start is further on, after the end of a long
    /// instruction. The compiler writes one of more than eight bytes for hardly anything but to load a number of eight, mostly
    /// an address, which ends with two zeros.
    /// </remarks>
    private static ulong? FirstStart(ReadOnlySpan<byte> bytes, ulong first, ulong start, ulong end, bool returns)
    {
        const int MinStart = 5;
        const int LongestWithoutNumber = 8;

        // Of each byte, how many ways that start there or before it there are, and how many of them have an instruction start there.
        Span<int> ways = stackalloc int[MaxInstructionBytes];
        Span<int> starting = stackalloc int[MaxInstructionBytes];
        ways.Clear();
        starting.Clear();
        int length = Math.Min(bytes.Length, MaxInstructionBytes);
        for (int skipped = 0; skipped < length; skipped++)
        {
            List<Instruction> way = [.. Decoded(bytes[skipped..].ToArray(), first + (ulong)skipped)];
            if (!way.TrueForAll(i => IsCompiled(i, start, end)) || (returns && !IsCall(way[^1])))
            {
                continue;
            }

            for (int i = skipped; i < length; i++)
            {
                ways[i]++;
            }

            foreach (int at in way.Select(i => (int)(i.IP - first)).Where(at => at < length))
            {
                starting[at]++;
            }
        }

        for (int at = MinStart; at < length; at++)
        {
            bool afterNumber = false;
            for (int next = at + 1; next <= Math.Min(LongestWithoutNumber + 1, length); next++)
            {
                afterNumber |= bytes[(next - 2)..next] is [0, 0];
            }

            if (ways[at] > 1 && starting[at] == ways[at] && !afterNumber)
            {
                return first + (ulong)at;
            }
        }

        return null;
    }

    /// <summary>
    /// The ways to read the bytes before an address as code: more than one instruction can end there where these are too few to
    /// tell where the instructions start. A call that ends there is always among them.
    /// </summary>
    /// <param name="address">The address.</param>
    /// <param name="before">The code right before it.</param>
    /// <param name="fromStart">Whether an instruction starts at the first of these bytes.</param>
    public static IReadOnlyList<IReadOnlyList<Instruction>> WaysTo(ulong address, byte[] before, bool fromStart)
    {
        List<IReadOnlyList<Instruction>> found = [];

        // Read from another byte, code soon gives the same instructions again, so the ways from further on say less.
        for (int skipped = 0; skipped < before.Length && !(fromStart ? skipped > 0 : found is not [] && skipped % MaxInstructionBytes == 0); skipped++)
        {
            List<Instruction> way = [.. Decoded(before[skipped..], address - (ulong)(before.Length - skipped))];
            if (way.TrueForAll(static i => IsCompiled(i, 0, ulong.MaxValue)))
            {
                found.Add(way);
            }
        }

        return found;
    }

    // Whether the runtime's compiler can have written an instruction: bytes read from the middle of one often give others.
    private static bool IsCompiled(in Instruction instruction, ulong start, ulong end)
    {
        if (instruction.IsInvalid || instruction.IsPrivileged || instruction.MemoryBase.GetSize() == sizeof(uint) || instruction.MemoryIndex.GetSize() == sizeof(uint)
            || instruction.SegmentPrefix is not (Register.None or Register.FS or Register.GS)
            || (instruction.FlowControl == FlowControl.ConditionalBranch && (instruction.NearBranchTarget < start || instruction.NearBranchTarget >= end))
            || (instruction.Mnemonic != Mnemonic.Lea && instruction is { MemoryBase: not Register.None, IsIPRelativeMemoryOperand: false } && Math.Abs((long)instruction.MemoryDisplacement64) >= MaxDisplacement))
        {
            return false;
        }

        for (int i = 0; i < instruction.OpCount; i++)
        {
            if (instruction.GetOpKind(i) == OpKind.Register && instruction.GetOpRegister(i) is var register
                && (register is Register.AH or Register.BH or Register.CH or Register.DH || register.IsSegmentRegister() || register.IsST() || register.IsMM()))
            {
                return false;
            }
        }

        // Of the first processors' instructions it uses few; of the later ones, those that work on vectors and bits.
        return !Array.TrueForAll(instruction.CpuidFeatures, static f => f is <= CpuidFeature.INTEL486 or CpuidFeature.X64 or CpuidFeature.CMOV) || s_basic.Contains(instruction.Mnemonic);
    }

    private static bool IsCall(in Instruction instruction) => instruction.FlowControl is FlowControl.Call or FlowControl.IndirectCall;

    private static IEnumerable<Instruction> Decoded(byte[] code, ulong start)
    {
        var decoder = Decoder.Create(64, new ByteArrayCodeReader(code), start);
        while (decoder.IP < start + (ulong)code.Length)
        {
            yield return decoder.Decode();
        }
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

    /// <summary>
    /// The instructions that can have given a register what it has where the one at a position starts. Of calls, those are only
    /// the ones that return something in it: what the code uses after another call, the called method kept.
    /// </summary>
    public IReadOnlyList<int> Setters(int register, int index)
    {
        List<int> setters = [];
        HashSet<int> seen = [];
        Stack<int> open = new([index]);
        while (open.TryPop(out int at))
        {
            foreach (int before in _before[at].Where(seen.Add))
            {
                if (Writes(before, register) && (register == Rax || !IsCall(before)))
                {
                    setters.Add(before);
                }
                else
                {
                    open.Push(before);
                }
            }
        }

        return setters;
    }

    /// <summary>
    /// Whether an instruction makes what it puts in a register from what it put there before, as the one that goes on to the
    /// next item of a linked list does.
    /// </summary>
    public bool StepsOn(int index, int register)
    {
        HashSet<int> seen = [index];
        Stack<int> open = new([index]);
        while (open.TryPop(out int at))
        {
            foreach (int setter in Reads(at, register) ? Setters(register, at) : [])
            {
                if (setter == index)
                {
                    return true;
                }

                if (seen.Add(setter))
                {
                    open.Push(setter);
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the code that is known uses what an instruction puts in a register. Where it leaves the method, for another one or
    /// for a part that is not known, no use is seen.
    /// </summary>
    /// <param name="index">The instruction.</param>
    /// <param name="register">The register.</param>
    /// <param name="returns">Whether the method returns something in a register that holds no fraction.</param>
    public bool IsUsed(int index, int register, bool returns)
    {
        HashSet<int> seen = [index];
        Stack<int> next = new([index]);
        while (next.TryPop(out int at))
        {
            if (Instructions[at].FlowControl == FlowControl.Return && returns && register is (Rax or Rdx))
            {
                return true;
            }

            foreach (int after in _after[at].Where(seen.Add))
            {
                if ((_reads[after] & (1 << register)) != 0 || (IsCall(after) && _arguments.Contains(register)))
                {
                    return true;
                }

                if (!Writes(after, register))
                {
                    next.Push(after);
                }
            }
        }

        return false;
    }

    public bool IsCall(int index) => _writes[index].Calls;

    /// <summary>
    /// Whether a call can suspend the method that makes it. In rcx, such a call also returns what the method is to go on from
    /// later, and the code looks there right after it.
    /// </summary>
    public bool CanSuspend(int call)
    {
        for (int i = call + 1; IsCall(call) && i < Instructions.Count && !IsCall(i); i++)
        {
            if ((_reads[i] & (1 << Rcx)) != 0)
            {
                return true;
            }

            if (Writes(i, Rcx) || Instructions[i].FlowControl != FlowControl.Next)
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the code right behind a call reads a register that no method keeps for its caller. Then the method called does not
    /// come back there, such as the one that throws for an index out of range, or it is one of the runtime's that returns nothing.
    /// </summary>
    public bool ReturnsNothing(int call)
    {
        int set = 1 << Rax | 1 << Rdx;
        for (int i = call + 1; i < Instructions.Count && !IsCall(i) && Instructions[i].IP == Instructions[i - 1].NextIP; i++)
        {
            int read = _reads[i] & Volatile & ~set;
            if (read != 0 && !(read == 1 << Rcx && ReadsReference(Instructions[i])))
            {
                return true;
            }

            if (Instructions[i].FlowControl != FlowControl.Next)
            {
                return false;
            }

            set |= _writes[i].Registers;
        }

        return false;

        // A method that can suspend its caller returns an object there as well.
        static bool ReadsReference(Instruction instruction) => instruction.MemoryBase == Register.RCX || instruction.MemoryIndex == Register.RCX
            || Enumerable.Range(0, instruction.OpCount).Any(o => instruction.GetOpKind(o) == OpKind.Register && instruction.GetOpRegister(o) == Register.RCX);
    }

    /// <summary>
    /// Whether an instruction is a call that may never come back to the one behind it, where the code can also get in another way.
    /// The compiler puts any other code right behind the call of the runtime's method that throws, which the dump does not name.
    /// </summary>
    public bool MayNotReturn(int call, int next) => next == call + 1 && IsCall(call) && (!IsWhole || _before[next].Count > 1) && IsFixed(call)
        && Target(call) is null or { Method: null, Helper: null };

    // Whether a call always reaches the same address, and does not find it out by an object.
    private bool IsFixed(int call)
    {
        Instruction instruction = Instructions[call];
        return (instruction.Op0Kind == OpKind.Memory ? Number(instruction.MemoryBase) : instruction.Op0Kind == OpKind.Register ? Number(instruction.Op0Register) : null) is not { } by
            || (call > 0 && Instructions[call - 1] is { Mnemonic: Mnemonic.Mov, Op0Kind: OpKind.Register, Op1Kind: OpKind.Immediate64 } loads && Number(loads.Op0Register) == by);
    }

    /// <summary>The register that passes a call's argument, counting from 0 those that are no struct and no fraction; null for one passed on the stack.</summary>
    public int? Argument(int index) => index < _arguments.Length ? _arguments[index] : null;

    /// <summary>
    /// Whether the code shows that it took over from other code of the method while that ran a loop, and was not called: it uses
    /// the frame of that, or changes a register that the method keeps for its caller, without having pushed that itself.
    /// </summary>
    /// <param name="arguments">How many arguments the code may get; null when that is not known.</param>
    public bool TakesOver(int? arguments)
    {
        const int Kept = 0xffff & ~(1 << X64Registers.Rsp);
        long frame = 0;
        int at = 0;
        for (; HasStart && at < Instructions.Count && (at == 0 || Instructions[at].IP == Instructions[at - 1].NextIP) && Instructions[at] is { FlowControl: FlowControl.Next } instruction; at++)
        {
            int used = _writes[at].Registers | (Number(instruction.MemoryBase) is { } by ? 1 << by : 0);
            if (instruction is { Mnemonic: Mnemonic.Push, Op0Kind: OpKind.Register })
            {
                if ((_reads[at] & Kept & ~Volatile) != 0)
                {
                    return false;
                }

                frame += sizeof(ulong);
            }
            else if ((used & Kept & ~Volatile) != 0)
            {
                return true;
            }
            else if (instruction is { Mnemonic: Mnemonic.Sub, Op0Register: Register.RSP } && instruction.Op1Kind != OpKind.Register)
            {
                frame += (long)instruction.GetImmediate(1);
            }
            else if ((_writes[at].Registers & (1 << X64Registers.Rsp)) != 0)
            {
                return false;
            }
        }

        // Only on Windows can such code do with neither of the two. A part of the code that ends before the first jump or call
        // need not show how much of the stack the code takes.
        if (Volatile != WindowsVolatile || arguments is not { } count || at == 0 || at == Instructions.Count || Instructions[at].IP != Instructions[at - 1].NextIP)
        {
            return false;
        }

        // It takes a large part in another way, after a call that checks that there is room.
        if (Enumerable.Range(at, Instructions.Count - at).Any(i => Instructions[i].Mnemonic is Mnemonic.Mov or Mnemonic.Sub && (_writes[i].Registers & (1 << X64Registers.Rsp)) != 0))
        {
            return false;
        }

        // Past the code's own part of the stack are the address that it returns to, places for the arguments that come in registers,
        // and the other arguments, each in one place.
        frame += sizeof(ulong) * (1 + Math.Max(count, _arguments.Length) + Instructions.Skip(at).Count(static i => i.Mnemonic == Mnemonic.Push));
        return Instructions.Any(i => i.MemoryBase == Register.RSP && (long)i.MemoryDisplacement64 >= frame);
    }

    private bool FindFramePointer()
    {
        Instruction[] writes = [.. Instructions.Where((_, i) => (_writes[i].Registers & (1 << X64Registers.Rbp)) != 0)];
        if (writes.Where((w, i) => w is { Mnemonic: Mnemonic.Lea, MemoryBase: Register.RSP } or { Mnemonic: Mnemonic.Mov, Op1Register: Register.RSP } || IsHandler(i)).Any())
        {
            return true;
        }

        // Any code gives back its caller's.
        return !IsWhole && !writes.Where((w, i) => w is not ({ Mnemonic: Mnemonic.Pop } or { Mnemonic: Mnemonic.Lea, MemoryBase: Register.RBP }) && !(i == writes.Length - 1 && IsPassed(w))).Any();

        // The code of a handler gets the frame pointer of its method from the runtime.
        bool IsHandler(int at) => IsPassed(writes[at]) && writes.ElementAtOrDefault(at + 1) is { Mnemonic: Mnemonic.Lea, MemoryBase: Register.RBP };

        bool IsPassed(Instruction write) => write is { Mnemonic: Mnemonic.Mov, Op1Kind: OpKind.Memory, MemoryIndex: Register.None } && Number(write.MemoryBase) == FirstArgument;
    }

    /// <summary>What the call at a position reaches; null when that is not known.</summary>
    public CallTarget? Target(int index) => _targets(Instructions[index]);

    /// <summary>Whether an instruction reads a register, by its number.</summary>
    public bool Reads(int index, int register) => (_reads[index] & (1 << register)) != 0;

    /// <summary>The number <see cref="X64Registers"/> gives a general-purpose register or a part of it; null for any other register.</summary>
    public static int? Number(Register register) => register.IsGPR() ? register.GetFullRegister() - Register.RAX : null;

    // Code that is not optimized calls what throws, such as for an index out of range, right behind the branch that skips the call.
    private bool Throws(int index)
    {
        return index > 0 && IsCall(index) && Instructions[index - 1] is { FlowControl: FlowControl.ConditionalBranch } skips && skips.NearBranchTarget == Instructions[index].NextIP
            && Target(index)?.Method?.Name.StartsWith(ThrowHelpers, StringComparison.Ordinal) == true;
    }
}
