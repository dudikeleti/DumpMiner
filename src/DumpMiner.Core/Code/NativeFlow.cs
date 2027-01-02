// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using DumpMiner.Analysis;
using DumpMiner.Native;
using Iced.Intel;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>
/// Follows a value back through a method's native code, from the instruction where the method stopped: through registers
/// and the method's own stack to the object it was loaded from, the call that returned it or the caller that passed it.
/// </summary>
/// <param name="code">The code.</param>
/// <param name="memory">The dump's memory.</param>
/// <param name="registers">
/// The registers where the method stopped; null when they are gone, as after the thread left the method: then values have
/// no number, and only where they came from is known.
/// </param>
/// <param name="known">Which of the registers are the method's own there, a bit for each.</param>
/// <param name="stop">The position of the instruction it stopped at.</param>
/// <param name="ownRegisters">
/// Whether a register gets its value next to where it is used: true of code that is whole, and of a part of code that the
/// compiler did not optimize, which keeps no value in a register from one block to the next.
/// </param>
/// <param name="stale">Where addresses of objects are from before a garbage collection.</param>
/// <param name="setsUp">Whether the instruction at an address sets up the method's part of the stack, before the code of its IL; null when that is not known.</param>
/// <param name="mayPointTo">
/// For code that took over from other code of the method while that ran, whether there can be a pointer to a place that the other
/// code left on the stack; null for code that starts with the method.
/// </param>
internal sealed class NativeFlow(
    NativeCode code, IDataReader memory, X64Registers? registers, int known, int stop, bool ownRegisters = true, StaleObjects stale = StaleObjects.None, Func<ulong, bool>? setsUp = null, Func<ulong, bool>? mayPointTo = null)
{
    /// <summary>Every register is the method's own: where an instruction faulted.</summary>
    public const int AllRegisters = (1 << X64Registers.Count) - 1;

    // Without registers, the stack pointer and the frame pointer still name places, which no memory of the dump is at.
    private const ulong NoStackPointer = 1UL << 60;
    private const ulong NoFramePointer = NoStackPointer + (1UL << 40);

    private const int Rax = 0;
    private const int Rdx = 2;
    private const int Rsi = 6;
    private const int Rdi = 7;
    private const int MaxDepth = 24;

    // Code that gets a value from more places than this tells nothing about where it came from.
    private const int MaxChoices = 32;

    // A method's own part of the stack is smaller; an address further from the stack pointer is something else.
    private const ulong MaxFrameBytes = 1 << 20;

    // How far into a struct whose address a call gets a field of it can be.
    private const ulong MaxStructBytes = 512;

    private readonly Dictionary<(Place Place, int Index), NativeValue?> _resolved = [];
    private readonly Dictionary<int, HashSet<int>> _after = [];
    private readonly Dictionary<int, bool> _passing = [];
    private HashSet<ulong>? _exposed;
    private ulong? _end;
    private Dictionary<int, ulong>? _passed;
    private IReadOnlyList<ulong?>? _guesses;
    private bool _tracing;

    /// <summary>The instructions that load a register from the method's stack, by position, with the register and the place.</summary>
    public IEnumerable<(int At, int Register, ulong Place)> StackLoads => code.Instructions.Index()
        .Where(static i => i.Item is { Mnemonic: Mnemonic.Mov, Op0Kind: OpKind.Register, Op1Kind: OpKind.Memory } && i.Item.MemorySize.GetSize() == sizeof(ulong))
        .Select(i => (i.Index, Register: NativeCode.Number(i.Item.Op0Register), Place: StackAddress(i.Item)))
        .Where(static l => l is { Register: not null, Place: not null }).Select(static l => (l.Index, l.Register!.Value, l.Place!.Value));

    /// <summary>The values that registers had when the method started, of those that a register or the method's stack still holds, by register.</summary>
    public IReadOnlyDictionary<int, ulong> Passed => _passed ??= FindPassed();

    /// <summary>
    /// The pointer that the instruction the method stopped at used, and how far from it the memory it asked for is, which is
    /// null when a register that is gone was part of that; null when none of its operands is near address 0, so that
    /// something else made it fail.
    /// </summary>
    public (NativeValue Pointer, long? Displacement)? NearNull()
    {
        Instruction instruction = code.Instructions[stop];
        if (code.IsCall(stop) && !(NativeCode.Number(instruction.MemoryBase) is { } holder && Value(holder) < NativeFaults.NullPage))
        {
            // A stub or a helper that the call goes through faulted, and the runtime reports that at the call. A stub gets the
            // object of the call first, a helper where to store; the one that copies a reference reads at Rsi and stores at
            // Rdi, and the one that copies a struct takes where to read second. How far from null that is, the register says
            // itself, also where the dump lacks the code that added a field's place to it.
            string helper = code.Target(stop)?.Helper ?? "";
            if (!helper.Contains("ByRef", StringComparison.OrdinalIgnoreCase) && IsNearNull(code.FirstArgument, 0))
            {
                return At(code.FirstArgument, 0, Value(code.FirstArgument));
            }

            foreach (int register in helper.Contains("MemCpy", StringComparison.OrdinalIgnoreCase) && code.Argument(1) is { } source ? [source] : (ReadOnlySpan<int>)[Rsi, Rdi])
            {
                if (Value(register) is < NativeFaults.NullPage and var held)
                {
                    return At(register, 0, held);
                }
            }
        }

        for (int operand = 0; operand < instruction.OpCount; operand++)
        {
            if (instruction.GetOpKind(operand) != OpKind.Memory || instruction.Mnemonic == Mnemonic.Lea || StackAddress(instruction) is not null)
            {
                continue;
            }

            if (instruction is { MemoryBase: Iced.Intel.Register.None, MemoryIndex: Iced.Intel.Register.None, MemoryDisplacement64: < NativeFaults.NullPage and var fixedAt })
            {
                // The compiler knew that the value is null, as of a readonly field that was null when it compiled.
                return (NativeValue.Null, (long)fixedAt);
            }

            if (NativeCode.Number(instruction.MemoryBase) is not { } register)
            {
                continue;
            }

            // Code compiled ahead of time adds how far a field is, which it loads, to the object, in either order.
            int? index = NativeCode.Number(instruction.MemoryIndex);
            if (index is { } other && instruction.MemoryIndexScale == 1 && Value(other) == 0 && Value(register) is > 0)
            {
                (register, index) = (other, register);
            }

            if (IsNearNull(register, instruction.MemoryDisplacement64))
            {
                long? further = index is null ? 0 : Value(index.Value) is { } added ? (long)added * instruction.MemoryIndexScale : null;
                return At(register, (long)instruction.MemoryDisplacement64 + further, Value(register));
            }
        }

        // The copy of a struct or the clearing of an array: its operands are registers alone.
        if (instruction.IsStringInstruction && registers is not null)
        {
            foreach (int register in (ReadOnlySpan<int>)[Rsi, Rdi])
            {
                if (IsNearNull(register, 0))
                {
                    return At(register, 0);
                }
            }
        }

        return null;

        (NativeValue, long?) At(int register, long? displacement, ulong? held = null)
        {
            NativeValue value = Register(register, stop);
            (NativeValue pointer, long? distance) = Flat(value, displacement, held);
            return (ReferenceEquals(pointer, value) ? pointer with { HeldIn = register } : pointer, distance);
        }
    }

    /// <summary>
    /// How many bytes of memory the instruction the method stopped at reads or writes at once; 0 when it is a call, or only
    /// may only test that an object is there. That test can also be of a field whose value nothing uses, of which it then reads a part.
    /// </summary>
    /// <param name="returns">Whether the method returns something in a register that holds no fraction.</param>
    public int AccessSize(bool returns)
    {
        Instruction instruction = code.Instructions[stop];
        bool mayTest = instruction switch
        {
            { Mnemonic: Mnemonic.Cmp, Op1Kind: OpKind.Register } => NativeCode.Number(instruction.Op1Register) is { } compared && compared == NativeCode.Number(instruction.MemoryBase),
            { Mnemonic: Mnemonic.Mov or Mnemonic.Movzx or Mnemonic.Movsx or Mnemonic.Movsxd, Op0Kind: OpKind.Register } => instruction.MemorySize.GetSize() < sizeof(ulong) && NativeCode.Number(instruction.Op0Register) is { } loaded && !code.IsUsed(stop, loaded, returns),
            _ => false,
        };
        return mayTest || code.IsCall(stop) ? 0 : instruction.MemorySize.GetSize();
    }

    // Whether a register can have held an address so low that nothing is there: true when its value is not known.
    private bool IsNearNull(int register, ulong displacement) =>
        Value(register) is not { } value || (value < NativeFaults.NullPage && value + displacement < NativeFaults.NullPage);

    // What a register held where the method stopped; null when that is gone.
    private ulong? Value(int register) => (known & (1 << register)) != 0 && registers is not null && registers.TryGet(register, out ulong value) ? value : null;

    /// <summary>
    /// The call that the instruction the method stopped at prepared the object of: it read the object only to see that it is
    /// not null, or loaded it. Null for any other instruction, and when the call is not known.
    /// </summary>
    public (CallTarget Target, bool Loaded)? Prepared()
    {
        Instruction instruction = code.Instructions[stop];
        bool loads = instruction is { Mnemonic: Mnemonic.Mov, Op0Kind: OpKind.Register, Op1Kind: OpKind.Memory } && instruction.Op0Register.GetSize() == sizeof(ulong) && IsObject(instruction.Op0Register);
        if (!loads && !(instruction is { Mnemonic: Mnemonic.Cmp, Op0Kind: OpKind.Memory, Op1Kind: OpKind.Register, MemoryIndex: Iced.Intel.Register.None, MemoryDisplacement64: 0 }
            && IsObject(instruction.MemoryBase) && IsObject(instruction.Op1Register)))
        {
            return null;
        }

        for (int at = stop + 1; at < code.Instructions.Count && code.Before(at) is [var before] && before == at - 1; at++)
        {
            if (code.IsCall(at))
            {
                return code.Target(at) is { Method: not null } target ? (target, loads) : null;
            }

            if (code.Writes(at, code.FirstArgument))
            {
                break;
            }
        }

        return null;

        bool IsObject(Register register) => NativeCode.Number(register) == code.FirstArgument;
    }

    /// <summary>The number that the instruction the method stopped at compared the start of an object with; null for any other instruction.</summary>
    public ulong? ComparedWith() =>
        code.Instructions[stop] is { Mnemonic: Mnemonic.Cmp, Op0Kind: OpKind.Memory, Op1Kind: OpKind.Register, MemoryIndex: Iced.Intel.Register.None, MemoryDisplacement64: 0 } compared
            && compared.Op1Register.GetSize() == sizeof(ulong) && NativeCode.Number(compared.Op1Register) is { } register ? Value(register) : null;

    /// <summary>
    /// The addresses that the code compares something with. Where the compiler only guessed which method a call by an object or
    /// a delegate reaches, the code compares the type of the object, or the address that the delegate calls, with that of the
    /// guess before it runs what the guess stands for. An address is null when it is not known; there are none at all when the
    /// dump lacks a part of the code.
    /// </summary>
    public IReadOnlyList<ulong?>? Guesses => _guesses ??= code.Comparisons is { } all ? [.. all.SelectMany(Compared).Distinct()] : null;

    private IEnumerable<ulong?> Compared(int index)
    {
        Instruction instruction = code.Instructions[index];
        return Enumerable.Range(0, instruction.OpCount).Where(i => instruction.GetOpKind(i) != OpKind.Memory || instruction.IsIPRelativeMemoryOperand || instruction.MemoryBase == Iced.Intel.Register.None)
            .SelectMany(i => Source(instruction, i, index, 0) is { Kind: NativeValueKind.Choice, Choices: var ways } ? ways : [Source(instruction, i, index, 0)])
            .Where(static v => v is not ({ Kind: NativeValueKind.Passed or NativeValueKind.Returned } or { Kind: NativeValueKind.Loaded, Base: { Kind: not NativeValueKind.Constant } }))
            .Select(static v => v.Kind == NativeValueKind.Constant ? v.Now : null);
    }

    /// <summary>The divisor of the division the method stopped at, when it is 0; null when it stopped at another instruction.</summary>
    public NativeValue? ZeroDivisor()
    {
        Instruction instruction = code.Instructions[stop];
        if (instruction.Mnemonic is not (Mnemonic.Div or Mnemonic.Idiv))
        {
            return null;
        }

        NativeValue divisor = instruction.Op0Kind == OpKind.Memory
            ? Loaded(instruction, stop, 0)
            : NativeCode.Number(instruction.Op0Register) is { } register ? Register(register, stop) : NativeValue.Unknown;
        return divisor.Now is { } now && Truncated(now, instruction.Op0Kind == OpKind.Memory ? instruction.MemorySize.GetSize() : instruction.Op0Register.GetSize()) != 0 ? null : divisor;
    }

    /// <summary>The values that the code found to be null or zero on the only way to where it stopped, the last first.</summary>
    public IEnumerable<NativeValue> FoundZero()
    {
        for (int at = stop, steps = 0; code.IsWhole && steps < code.Instructions.Count && code.Before(at) is [var before]; at = before, steps++)
        {
            if (FoundZero(before, at) is { } found)
            {
                yield return found;
            }
        }
    }

    /// <summary>
    /// For each way to the call the method stopped at, the value that the code found to be null or zero there, unknown when
    /// it took the way for another reason. Empty when the ways are not known.
    /// </summary>
    public IReadOnlyList<NativeValue> Ways()
    {
        if (!code.IsWhole)
        {
            return [];
        }

        int start = StartOfStop();
        return start == 0 ? [NativeValue.Unknown] : [.. code.Before(start).Select(b => FoundZero(b, start) is { } found ? found with { Now = found.Now ?? NotZero(b, start) } : NativeValue.Unknown)];
    }

    // What shows that the code did not come from a branch: where that found zero is something else now, and nothing after the
    // branch wrote there. A zero shows nothing, since other code that led to the stop can have left it.
    private ulong? NotZero(int branch, int start)
    {
        Instruction tested = code.Instructions[code.Before(branch)[0]];
        int size = tested.Op0Kind == OpKind.Memory ? Math.Clamp(tested.MemorySize.GetSize(), 1, sizeof(ulong)) : tested.Op0Register.GetSize();
        ulong? now = tested.Op0Kind == OpKind.Register ? Kept(tested.Op0Register)
            : StackAddress(tested) is { } slot ? At(new Place(-1, slot, size))
            : !tested.IsIPRelativeMemoryOperand && Kept(tested.MemoryBase) is { } pointer && Kept(tested.MemoryIndex) is { } index ? Read(pointer + (index * (ulong)tested.MemoryIndexScale) + tested.MemoryDisplacement64, size)
            : null;
        return now is { } known && Truncated(known, size) is not 0 and var other ? other : null;

        ulong? Kept(Register register) => register == Iced.Intel.Register.None ? 0 : NativeCode.Number(register) is { } number ? At(new Place(number, 0, sizeof(ulong))) : null;

        ulong? At(Place place) => Enumerable.Range(start, stop - start).Any(i => Writes(i, place)) ? null : Known(place, stop);
    }

    /// <summary>The address of the branch that alone leads to where the method stopped; null when several do, or none.</summary>
    public ulong? OnlyBranch => code.IsWhole && code.Before(StartOfStop()) is [var branch] ? code.Instructions[branch].IP : null;

    // The first of the instructions that run one after another up to where the method stopped.
    private int StartOfStop()
    {
        int start = stop;
        while (code.Before(start) is [var before] && code.Instructions[before].FlowControl is not (FlowControl.ConditionalBranch or FlowControl.UnconditionalBranch))
        {
            start = before;
        }

        return start;
    }

    // The value that a branch found to be null or zero when it led to an instruction: equal and not equal, after a test of a
    // value with itself or a comparison with 0. Null for anything else.
    private NativeValue? FoundZero(int branch, int at)
    {
        Instruction taken = code.Instructions[branch];
        if (taken.Mnemonic is not (Mnemonic.Je or Mnemonic.Jne) || code.Before(branch) is not [var test] || taken.NearBranchTarget == taken.NextIP
            || (taken.Mnemonic == Mnemonic.Je) != (code.Instructions[at].IP == taken.NearBranchTarget))
        {
            return null;
        }

        Instruction tested = code.Instructions[test];
        bool withZero = tested.Mnemonic == Mnemonic.Test ? tested.Op1Kind == OpKind.Register && tested.Op0Register == tested.Op1Register
            : tested.Mnemonic == Mnemonic.Cmp && IsImmediate(tested.Op1Kind) && tested.GetImmediate(1) == 0;
        if (!withZero)
        {
            return null;
        }

        NativeValue found = Source(tested, 0, test, 0);
        return found.Now is { } now ? found with { Now = Truncated(now, tested.Op0Kind == OpKind.Memory ? tested.MemorySize.GetSize() : tested.Op0Register.GetSize()) } : found;
    }

    /// <summary>The value a register has where the instruction at a position starts.</summary>
    public NativeValue Register(int register, int index) => Resolve(new Place(register, 0, sizeof(ulong)), index, 0);

    // A pointer plus a constant is the pointer, further away: as far as what the register held, when that is known.
    private static (NativeValue, long?) Flat(NativeValue pointer, long? displacement, ulong? held = null)
    {
        long? distance = displacement + (long?)held;
        if (pointer.Kind == NativeValueKind.Choice)
        {
            // Each way can have added a field's place to a pointer of its own.
            (NativeValue Pointer, long? Displacement)[] ways = [.. pointer.Choices.Select(c => Flat(c, displacement))];
            return (Either(ways.Select(static w => w.Pointer)), distance ?? (Array.TrueForAll(ways, w => w.Displacement == ways[0].Displacement) ? ways[0].Displacement : null));
        }

        while (pointer is { Kind: NativeValueKind.Computed, Base: { } inner, Index: null })
        {
            displacement += pointer.Displacement;
            pointer = inner;
        }

        return (pointer, distance ?? displacement);
    }

    private Dictionary<int, ulong> FindPassed()
    {
        Dictionary<int, ulong> passed = [];
        if (registers is null)
        {
            return passed;
        }

        foreach (int register in Enumerable.Range(0, X64Registers.Count).Where(r => !IsFrame(r)))
        {
            Keep(Register(register, stop));
        }

        foreach (ulong slot in code.Instructions.Where(static i => i is { Mnemonic: Mnemonic.Mov, Op0Kind: OpKind.Memory, Op1Kind: OpKind.Register } && i.MemorySize.GetSize() == sizeof(ulong))
            .Select(i => StackAddress(i)).OfType<ulong>().Distinct())
        {
            Keep(Resolve(new Place(-1, slot, sizeof(ulong)), stop, 0));
        }

        return passed;

        void Keep(NativeValue value)
        {
            if (value is { Kind: NativeValueKind.Passed, Register: { } came, Now: { } now })
            {
                passed.TryAdd(came, now);
            }
        }
    }

    private NativeValue Resolve(Place place, int index, int depth)
    {
        if (_resolved.TryGetValue((place, index), out NativeValue? done))
        {
            // Null while it is being resolved: a loop that carries the value from one round to the next.
            return done ?? NativeValue.Unknown with { Now = Known(place, index) };
        }

        ulong? now = Known(place, index);
        if (depth > MaxDepth)
        {
            return NativeValue.Unknown with { Now = now };
        }

        _resolved[(place, index)] = null;
        List<NativeValue> values = [];
        HashSet<int> seen = [];
        Stack<int> open = new([index]);

        // Calls that may never come back: what the place held on the way through one comes last.
        Stack<int> thrown = [];
        bool isUnsure = false;
        bool fromStart = false;
        bool isOwn = !place.IsRegister && place.Address < End;
        bool isCleared = isOwn;

        // Of a part of the code, the rest can jump to any of its instructions, with another value.
        bool fromElsewhere = !code.IsWhole && !(place.IsRegister && ownRegisters);
        while (open.Count > 0 || thrown.Count > 0)
        {
            if (!open.TryPop(out int at))
            {
                // When no other way leads there, the call returns.
                isUnsure |= values.Count > 0 || fromStart || fromElsewhere || thrown.Count > 1;
                Follow(thrown.Pop());
                continue;
            }

            fromStart |= at == 0 && code.HasStart;
            fromElsewhere |= at == 0 && !code.HasStart;
            foreach (int before in code.Before(at))
            {
                if (!isUnsure && code.MayNotReturn(before, at))
                {
                    thrown.Push(before);
                }
                else
                {
                    Follow(before);
                }
            }
        }

        if (fromStart)
        {
            // Code that took over from other code gets nothing in registers, and finds the method's variables where that left them.
            values.Add(isOwn || (mayPointTo is not null && place.IsRegister) ? NativeValue.Unknown
                : new NativeValue { Kind = NativeValueKind.Passed, Register = place.IsRegister ? place.Register : null, Home = HomeOf(place) });
        }

        // What a method clears before its own code runs, and never writes, is of a struct that a call gets the address of.
        NativeValue shown = isCleared && Taken.Any(t => t < place.Address && place.Address - t < MaxStructBytes) ? NativeValue.Unknown : Either(values);
        NativeValue value = fromElsewhere ? Either([shown, NativeValue.Unknown]) : shown;
        value = value with { Now = now ?? value.Now, OnShownWays = now is null ? shown.Now ?? shown.OnShownWays : null };
        _resolved[(place, index)] = value;
        return value;

        void Follow(int before)
        {
            if (!seen.Add(before))
            {
                return;
            }

            if (!Writes(before, place))
            {
                open.Push(before);
                return;
            }

            // Where a register does not have the number that the code puts there, the code came another way.
            if (place.IsRegister && now is { } held && code.Instructions[before] is { Mnemonic: Mnemonic.Mov } put && IsImmediate(put.Op1Kind)
                && put.Op0Register.GetSize() is var size && Truncated(held, size) != Truncated(put.GetImmediate(1), size))
            {
                return;
            }

            NativeValue written = Written(before, place, depth + 1);
            values.Add(isUnsure ? Unsure(written) : written);
            isCleared = isCleared && written is { Kind: NativeValueKind.Constant, Now: 0 } && setsUp?.Invoke(code.Instructions[before].IP) == true;
        }

        static NativeValue Unsure(NativeValue value) => value with { IsUnsure = true, Choices = [.. value.Choices.Select(static c => c with { IsUnsure = true })] };
    }

    // One of several values, each once: a choice among choices is one among all of theirs.
    private static NativeValue Either(IEnumerable<NativeValue> values)
    {
        List<NativeValue> distinct = [.. values.SelectMany(static v => v.Kind == NativeValueKind.Choice ? v.Choices : (IEnumerable<NativeValue>)[v]).OrderBy(static v => v.IsUnsure)
            .GroupBy(static v => (v.Kind, v.At, v.Register, v.Home, v.Displacement, Fixed: v.Kind == NativeValueKind.Constant ? v.Now : null), static (_, same) => SameNow([.. same]))];
        return distinct switch
        {
            [var only] => only,
            [_, .. { Count: < MaxChoices }] => new NativeValue { Kind = NativeValueKind.Choice, Choices = [.. distinct] },
            _ => NativeValue.Unknown,
        };

        // Of two values that nothing tells apart, what one of them was says nothing of the other.
        static NativeValue SameNow(NativeValue[] same) => Array.TrueForAll(same, v => v.Now == same[0].Now) ? same[0] : same[0] with { Now = null };
    }

    // What the dump shows a place held where the instruction at a position started, when nothing wrote it from there on.
    private ulong? Known(Place place, int index)
    {
        if (registers is null || (place.IsRegister && ((known & (1 << place.Register)) == 0 || !registers.IsKnown(place.Register))))
        {
            return null;
        }

        if (index != stop && After(index).Any(i => Writes(i, place)))
        {
            return null;
        }

        return !place.IsRegister ? Read(place.Address, place.Size)
            : !registers.TryGet(place.Register, out ulong value) || (stale != StaleObjects.None && CanBeObject(value)) ? null
            : value;
    }

    // Whether a number can be the address of an object: a small one is not, nor is one of the thread's stack.
    private bool CanBeObject(ulong value) => value >= NativeFaults.NullPage && !IsOnStack(value);

    private bool IsOnStack(ulong address) => registers is not null && address - registers.StackPointer + MaxFrameBytes <= 2 * MaxFrameBytes;

    // The instructions that can have run from the one at a position, itself included, until the method stopped.
    private HashSet<int> After(int index)
    {
        if (_after.TryGetValue(index, out HashSet<int>? found))
        {
            return found;
        }

        // Those that lead to where it stopped without passing the instruction again; of them, those the instruction leads to.
        HashSet<int> leading = [];
        Stack<int> open = new([stop]);
        while (open.TryPop(out int at))
        {
            foreach (int before in code.Before(at))
            {
                if (leading.Add(before) && before != index)
                {
                    open.Push(before);
                }
            }
        }

        HashSet<int> after = [index];
        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach (int candidate in leading)
            {
                if (!after.Contains(candidate) && code.Before(candidate).Any(after.Contains))
                {
                    grew |= after.Add(candidate);
                }
            }
        }

        _after.Add(index, after);
        return after;
    }

    private bool Writes(int index, Place place)
    {
        if (place.IsRegister)
        {
            return code.Writes(index, place.Register);
        }

        Instruction instruction = code.Instructions[index];
        if (code.IsCall(index))
        {
            return Exposed(place.Address);
        }

        if (instruction.IsStringInstruction || (instruction is { OpCount: > 0, Op0Kind: OpKind.Memory } && NativeCode.Number(instruction.MemoryBase) is { } by && !IsFrame(by)))
        {
            return Exposed(place.Address) && instruction.Mnemonic is not (Mnemonic.Cmp or Mnemonic.Test or Mnemonic.Nop) && !IsPassed(instruction, index);
        }

        return instruction.OpCount > 0 && instruction.Op0Kind == OpKind.Memory && instruction.Mnemonic is not (Mnemonic.Cmp or Mnemonic.Test or Mnemonic.Nop)
            && StackAddress(instruction) is { } address && address < place.Address + (ulong)place.Size && place.Address < address + (ulong)Math.Max(instruction.MemorySize.GetSize(), 1);
    }

    // Whether memory outside the method's stack can have changed since an instruction read it: by the code that ran then, or by
    // the method that it stopped to call.
    private bool MayBeWritten(int index) => index != stop && (code.IsCall(stop) || After(index).Any(i => i != index && (code.IsCall(i) || WritesOutside(code.Instructions[i]))));

    private bool WritesOutside(in Instruction instruction) => instruction.IsStringInstruction
        || (instruction is { OpCount: > 0, Op0Kind: OpKind.Memory, Mnemonic: not (Mnemonic.Cmp or Mnemonic.Test or Mnemonic.Nop) } && StackAddress(instruction) is null);

    // Whether an instruction writes to what an argument points to: nothing on the stack of the method, which came later. To
    // know where a pointer came from can ask what other instructions write, which is not followed further.
    private bool IsPassed(Instruction instruction, int index)
    {
        if (instruction.IsStringInstruction || NativeCode.Number(instruction.MemoryBase) is not { } by || _tracing || mayPointTo is not null)
        {
            return false;
        }

        if (!_passing.TryGetValue(index, out bool passed))
        {
            _tracing = true;
            passed = Resolve(new Place(by, 0, sizeof(ulong)), index, 0).Kind == NativeValueKind.Passed;
            _tracing = false;
            _passing.Add(index, passed);
        }

        return passed;
    }

    // Whether the method takes the address of a place on its stack, so that a call may write there.
    private bool Exposed(ulong address) => Taken.Contains(address) || (mayPointTo is not null && address >= End && mayPointTo(address));

    // The address of a place on the stack that code before this one left a variable in; null for any other place.
    private ulong? HomeOf(Place place) => mayPointTo is null || place.IsRegister || place.Address < End ? null : place.Address;

    // The places on its stack that the method takes the address of.
    private HashSet<ulong> Taken => _exposed ??= [.. code.Instructions.Where(static i => i.Mnemonic == Mnemonic.Lea).Select(i => StackAddress(i)).OfType<ulong>()];

    // Where the method's own part of the stack ends, with the address that it returns to: what is there and beyond is its
    // caller's. 0 when the code's start or the registers are not known.
    private ulong End => _end ??= FindEnd();

    private ulong FindEnd()
    {
        if (!code.HasStart || registers is null || !registers.TryGet(X64Registers.Rsp, out ulong top))
        {
            return 0;
        }

        foreach (Instruction instruction in code.Instructions)
        {
            switch (instruction.Mnemonic)
            {
                case Mnemonic.Push:
                    top += sizeof(ulong);
                    break;
                case Mnemonic.Sub when instruction.Op0Register == Iced.Intel.Register.RSP && IsImmediate(instruction.Op1Kind):
                    return top + instruction.GetImmediate(1);
                case Mnemonic.Vzeroupper or Mnemonic.Lea or Mnemonic.Mov when instruction.Op0Kind == OpKind.Register:
                    break;
                default:
                    return top;
            }
        }

        return top;
    }

    // Whether the code found out what to call as it ran: the runtime's stub for a method of an interface gets its cell in r11,
    // and any other way goes through what an object, or a table that the code got, holds. An address that the code has as a
    // number, or loads from a fixed place, is one that it always calls.
    private bool LooksUp(Instruction call, int index, int depth)
    {
        if (code.Target(index) is not null)
        {
            return false;
        }

        bool loads = call.Op0Kind == OpKind.Memory;
        return (loads && call is { MemoryBase: Iced.Intel.Register.R11, MemoryIndex: Iced.Intel.Register.None, MemoryDisplacement64: 0 })
            || (NativeCode.Number(loads ? call.MemoryBase : call.Op0Register) is { } by && Resolve(new Place(by, 0, sizeof(ulong)), index, depth + 1) is var from
                && (loads ? from.Kind is NativeValueKind.Loaded or NativeValueKind.Returned or NativeValueKind.Passed : from is { Kind: NativeValueKind.Loaded, Base: not null }));
    }

    private NativeValue Written(int index, Place place, int depth)
    {
        Instruction instruction = code.Instructions[index];
        if (code.IsCall(index))
        {
            // A struct of two registers comes back in rax and, but on Windows, in rdx.
            return place is { IsRegister: true, Register: Rax or Rdx } && !code.ReturnsNothing(index)
                ? new NativeValue { Kind = NativeValueKind.Returned, Target = code.Target(index), LooksUp = LooksUp(instruction, index, depth), At = index, Displacement = place.Register == Rax ? 0 : sizeof(ulong) }
                : place.IsRegister ? NativeValue.Unknown : new NativeValue { Kind = NativeValueKind.Exposed, Target = code.Target(index), At = index, Home = HomeOf(place) };
        }

        if (!place.IsRegister)
        {
            return StackAddress(instruction) != place.Address ? NativeValue.Unknown : instruction.Mnemonic == Mnemonic.Mov ? Source(instruction, 1, index, depth) : NativeValue.Unknown;
        }

        switch (instruction.Mnemonic)
        {
            case Mnemonic.Mov or Mnemonic.Movzx or Mnemonic.Movsx or Mnemonic.Movsxd:
                return Source(instruction, 1, index, depth);
            case Mnemonic.Lea:
                return Address(instruction, index, depth);
            case Mnemonic.Xor when instruction.Op1Kind == OpKind.Register && instruction.Op0Register == instruction.Op1Register:
                return NativeValue.Null;
            case Mnemonic.Add or Mnemonic.Sub when IsImmediate(instruction.Op1Kind):
                long added = (long)instruction.GetImmediate(1);
                return Sum(Resolve(place, index, depth), null, 1, instruction.Mnemonic == Mnemonic.Add ? added : -added, index);
            case >= Mnemonic.Cmova and <= Mnemonic.Cmovs:
                return Either([Resolve(place, index, depth), Source(instruction, 1, index, depth)]);
            default:
                return NativeValue.Unknown;
        }
    }

    private NativeValue Source(in Instruction instruction, int operand, int index, int depth)
    {
        OpKind kind = instruction.GetOpKind(operand);
        return kind == OpKind.Register
            ? NativeCode.Number(instruction.GetOpRegister(operand)) is { } register ? Resolve(new Place(register, 0, sizeof(ulong)), index, depth) : NativeValue.Unknown
            : kind == OpKind.Memory ? Loaded(instruction, index, depth)
            : IsImmediate(kind) ? new NativeValue { Kind = NativeValueKind.Constant, Now = instruction.GetImmediate(operand) }
            : NativeValue.Unknown;
    }

    // The value an instruction loads from memory: of the method's stack, what was stored there; else what the memory holds in the dump.
    private NativeValue Loaded(in Instruction instruction, int index, int depth)
    {
        int size = Math.Clamp(instruction.MemorySize.GetSize(), 1, sizeof(ulong));
        if (StackAddress(instruction) is { } slot)
        {
            return Resolve(new Place(-1, slot, size), index, depth);
        }

        NativeValue address = Address(instruction, index, depth);
        if (address.Slot is { } named)
        {
            return Resolve(new Place(-1, named, size), index, depth);
        }

        return new NativeValue
        {
            Kind = NativeValueKind.Loaded,
            Base = address.Base,
            Index = address.Index,
            Scale = address.Scale,
            Displacement = address.Displacement,
            Size = size,
            Now = address.Now is { } at && !MayBeWritten(index) ? Read(at, size) : null,
            At = index,
        };
    }

    // The address a memory operand names.
    private NativeValue Address(in Instruction instruction, int index, int depth)
    {
        if (instruction.IsIPRelativeMemoryOperand)
        {
            return new NativeValue { Kind = NativeValueKind.Constant, Displacement = (long)instruction.IPRelativeMemoryAddress, Now = instruction.IPRelativeMemoryAddress };
        }

        NativeValue? start = NativeCode.Number(instruction.MemoryBase) is { } first ? Resolve(new Place(first, 0, sizeof(ulong)), index, depth) : null;
        NativeValue? offset = NativeCode.Number(instruction.MemoryIndex) is { } second ? Resolve(new Place(second, 0, sizeof(ulong)), index, depth) : null;
        return start is null && offset is null
            ? new NativeValue { Kind = NativeValueKind.Constant, Displacement = (long)instruction.MemoryDisplacement64, Now = instruction.MemoryDisplacement64 }
            : Sum(start, offset, instruction.MemoryIndexScale, (long)instruction.MemoryDisplacement64, index) is var sum && StackAddress(instruction) is { } slot ? sum with { Slot = slot } : sum;
    }

    private static NativeValue Sum(NativeValue? start, NativeValue? offset, int scale, long displacement, int at) => new()
    {
        At = at,
        Kind = NativeValueKind.Computed,
        Base = start,
        Index = offset,
        Scale = scale,
        Displacement = displacement,
        Slot = offset is null && start?.Slot is { } slot ? slot + (ulong)displacement : null,
        Now = (start is null || start.Now is not null) && (offset is null || offset.Now is not null)
            ? unchecked((start?.Now ?? 0) + ((offset?.Now ?? 0) * (ulong)scale) + (ulong)displacement)
            : null,
    };

    // The place on the method's stack that a memory operand names; null when it names other memory.
    private ulong? StackAddress(in Instruction instruction)
    {
        if (instruction.MemoryIndex != Iced.Intel.Register.None || NativeCode.Number(instruction.MemoryBase) is not { } register || !IsFrame(register))
        {
            return null;
        }

        ulong top = NoStackPointer;
        ulong frame = NoFramePointer;
        if (registers is not null && (!registers.TryGet(X64Registers.Rsp, out top) || !registers.TryGet(X64Registers.Rbp, out frame)))
        {
            return null;
        }

        return register == X64Registers.Rsp ? top + instruction.MemoryDisplacement64
            : registers is null || frame - top < MaxFrameBytes ? frame + instruction.MemoryDisplacement64
            : null;
    }

    // Whether a register holds a place on the method's own stack, wherever the code uses it.
    private bool IsFrame(int register) => register == X64Registers.Rsp || (register == X64Registers.Rbp && code.HasFramePointer);

    private ulong? Read(ulong address, int size)
    {
        Span<byte> bytes = stackalloc byte[sizeof(ulong)];
        bytes.Clear();
        return memory.Read(address, bytes[..size]) != size ? null
            : BitConverter.ToUInt64(bytes) is var value && stale == StaleObjects.InRegistersAndStack && IsOnStack(address) && CanBeObject(value) ? null
            : value;
    }

    private static ulong Truncated(ulong value, int size) => size >= sizeof(ulong) ? value : value & ((1UL << (size * 8)) - 1);

    private static bool IsImmediate(OpKind kind) => kind is >= OpKind.Immediate8 and <= OpKind.Immediate32to64;

    // A register, or a place on the method's stack.
    private readonly record struct Place(int Register, ulong Address, int Size)
    {
        public bool IsRegister => Register >= 0;
    }
}

/// <summary>
/// Where a frame has addresses of objects from before a garbage collection. One moves objects, and writes their new addresses
/// only where code that goes on will look for them.
/// </summary>
internal enum StaleObjects
{
    /// <summary>Nowhere: there was none since.</summary>
    None,

    /// <summary>In the registers. Code that is not optimized keeps on the stack what it needs later, and the collection wrote the new addresses there.</summary>
    InRegisters,

    /// <summary>Also on the stack: in optimized code, and where an exception ended code that cannot be interrupted there.</summary>
    InRegistersAndStack,
}

/// <summary>Where native code got a value.</summary>
internal enum NativeValueKind
{
    /// <summary>Not followed: a computation that is no address, or a path too long.</summary>
    Unknown,

    /// <summary>A constant, or a fixed address.</summary>
    Constant,

    /// <summary>Loaded from memory, at the address the value's parts say.</summary>
    Loaded,

    /// <summary>An address made of the value's parts.</summary>
    Computed,

    /// <summary>What a call returned.</summary>
    Returned,

    /// <summary>In a variable whose address the method takes, and a call may have written it.</summary>
    Exposed,

    /// <summary>There when the method started.</summary>
    Passed,

    /// <summary>One of several, by the way the code took.</summary>
    Choice,
}

/// <summary>A value of native code and where the code got it.</summary>
internal sealed record NativeValue
{
    public static NativeValue Unknown { get; } = new() { Kind = NativeValueKind.Unknown };

    /// <summary>The null that code puts in a register.</summary>
    public static NativeValue Null { get; } = new() { Kind = NativeValueKind.Constant, Now = 0 };

    public required NativeValueKind Kind { get; init; }

    /// <summary>
    /// The value: as the registers or the stack hold it where the method stopped, or for memory of the heap, as the dump holds
    /// it when nothing can have written there since. Null when the dump does not show it.
    /// </summary>
    public ulong? Now { get; init; }

    /// <summary>
    /// The value on the ways to it that the code shows, also when code that the dump lacks can lead there with another one, so
    /// that <see cref="Now"/> is not known. Null when it is not known there either, and where <see cref="Now"/> was read itself.
    /// </summary>
    public ulong? OnShownWays { get; init; }

    /// <summary>What an address starts from; null for a fixed one.</summary>
    public NativeValue? Base { get; init; }

    /// <summary>What is added to it, times <see cref="Scale"/>.</summary>
    public NativeValue? Index { get; init; }

    public int Scale { get; init; }

    public long Displacement { get; init; }

    /// <summary>The place on the method's own stack that an address names; null for any other.</summary>
    public ulong? Slot { get; init; }

    /// <summary>How many bytes were loaded.</summary>
    public int Size { get; init; }

    /// <summary>What the call reaches; null when that is not known.</summary>
    public CallTarget? Target { get; init; }

    /// <summary>Whether the code found out what to call as it ran, by an object or by the types that it ran for.</summary>
    public bool LooksUp { get; init; }

    /// <summary>The register a passed value came in; null when it came on the stack.</summary>
    public int? Register { get; init; }

    /// <summary>The place on the stack where the code that this one took over from had left the value, or what a call can have written there since; null for any other.</summary>
    public ulong? Home { get; init; }

    /// <summary>The register that the instruction which failed had it in; null when that is not known, and for any other value.</summary>
    public int? HeldIn { get; init; }

    /// <summary>The position of the instruction that made the value.</summary>
    public int At { get; init; } = -1;

    public ImmutableArray<NativeValue> Choices { get; init; } = [];

    /// <summary>Whether it is the value that the instruction which failed found null or zero, and not one of several which are known that can be it.</summary>
    public bool WasMissing { get; init; }

    /// <summary>Whether, of several values, it is one that only a way through a call leads to which may never return.</summary>
    public bool IsUnsure { get; init; }

    /// <summary>The null that the code itself puts there, on one of the ways or on all; null when it does not.</summary>
    public NativeValue? CodeNull => this is { Kind: NativeValueKind.Constant, Now: 0 } ? this : Choices.FirstOrDefault(static c => c is { Kind: NativeValueKind.Constant, Now: 0 });

    /// <summary>What a call returned that it is, or was read from; null when it is not known to be of one call.</summary>
    public NativeValue? OfCall => Kind == NativeValueKind.Returned ? this : Kind == NativeValueKind.Loaded ? Base?.OfCall : null;

    /// <summary>What calls returned that it is, or was read from, on any of the ways to it.</summary>
    public IEnumerable<NativeValue> OfCalls => Kind == NativeValueKind.Returned ? [this] : [.. Base?.OfCalls ?? [], .. Choices.SelectMany(static c => c.OfCalls)];

    /// <summary>The value, known to have been null or zero: without the ways that the registers show to have given another.</summary>
    public NativeValue WhenMissing()
    {
        if (Kind != NativeValueKind.Choice)
        {
            return this with { WasMissing = true };
        }

        // What memory holds can have been written since.
        ImmutableArray<NativeValue> left = Choices.RemoveAll(static c => c is { Kind: NativeValueKind.Passed or NativeValueKind.Returned or NativeValueKind.Constant, Now: not (null or 0) });
        return left switch
        {
            [] => Unknown with { HeldIn = HeldIn },
            [var only] => only with { HeldIn = HeldIn, WasMissing = true },
            _ => this with { Choices = left.Count(static c => c.Kind != NativeValueKind.Unknown) == 1 ? [.. left.Select(static c => c with { WasMissing = true })] : left },
        };
    }
}
