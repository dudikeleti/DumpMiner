// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Emit;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Native;
using Iced.Intel;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>A method on the stack of a thread that threw, with its IL, its native code and its variables.</summary>
internal sealed class CrashFrame
{
    private const long MaxSampledBytes = 1 << 16;

    // Of how many loads from the stack the library is asked which variable is there.
    private const int MostLoads = 64;

    // What the runtime's map has for the instructions that set up the method's part of the stack, and for others that are of no IL.
    private const int BeforeCode = -2;
    private const int NoCode = -1;

    private readonly DumpSession _session;
    private readonly StaleObjects _stale;
    private readonly bool _resumed;
    private readonly bool _emptied;
    private readonly Func<ulong, DacFrame?>? _marked;
    private readonly Dictionary<(bool IsArgument, int Index), bool> _overwritten = [];
    private readonly ClrRuntime _runtime;
    private readonly Lazy<ILFlow?> _flow;
    private readonly Lazy<NativeCode?> _native;
    private readonly Lazy<bool> _straight;
    private readonly Lazy<NativeFlow?> _nativeFlow;
    private readonly Lazy<(int Start, int End)?> _statement;
    private readonly Lazy<(int Start, int End)?> _stopped;
    private readonly Lazy<(ulong Start, int Offset)[]> _map;
    private readonly Lazy<HashSet<int>> _mapped;
    private readonly Lazy<int> _next;
    private readonly Lazy<(CodeTier? Tier, bool? Optimized)> _tier;
    private readonly Lazy<bool> _lacksMap;
    private readonly Lazy<int> _waits;
    private readonly Lazy<Dictionary<ulong, (bool IsArgument, int Index)>> _homes;

    /// <summary>Creates the frame.</summary>
    /// <param name="session">The open dump.</param>
    /// <param name="runtime">The runtime.</param>
    /// <param name="reader">Reads the method's IL.</param>
    /// <param name="method">The method that runs.</param>
    /// <param name="address">The instruction that failed, or for a frame that called another, where the call returns to.</param>
    /// <param name="faulted">Whether the instruction at <paramref name="address"/> itself failed.</param>
    /// <param name="live">The frame's registers and variables; null when it is no longer on the stack, or runs on since.</param>
    /// <param name="allRegisters">Whether those are all of its registers: a method that was called does not keep them all.</param>
    /// <param name="stale">Where the frame has old addresses of objects if its code is not optimized. Optimized code has them on the stack too.</param>
    /// <param name="resumed">Whether the runtime can have called the method again, to go on after an await.</param>
    /// <param name="marked">Reads the frame as if it had stopped within another instruction, with a mark in each register; null when nothing is to be read there.</param>
    public CrashFrame(DumpSession session, ClrRuntime runtime, CodeReader reader, ClrMethod method, ulong address, bool faulted, DacFrame? live, bool allRegisters, StaleObjects stale, bool resumed, Func<ulong, DacFrame?>? marked = null)
    {
        _session = session;
        _runtime = runtime;
        Method = method;
        Address = address;
        Faulted = faulted;
        Live = live;
        _stale = stale;
        _resumed = resumed;
        _marked = marked;

        // Of a method that it suspends, the runtime keeps only the variables that are read after the await, but all of a debug build.
        _emptied = resumed && !reader.Compiled.BuiltForDebugging(method.Type.Module);
        _flow = new(() => reader.Method(method) is { } il ? ILFlow.Of(reader, il) : null, LazyThreadSafetyMode.None);
        _native = new(() => NativeCode.At(session, runtime, method.Type.Module, address, returns: !faulted), LazyThreadSafetyMode.None);
        _nativeFlow = new(() => Follow(allRegisters), LazyThreadSafetyMode.None);
        _statement = new(FindStatement, LazyThreadSafetyMode.None);
        _stopped = new(FindStopped, LazyThreadSafetyMode.None);
        _map = new(() => _session.Dac is { } dac ? [.. ReadMap(dac)] : [], LazyThreadSafetyMode.None);
        _mapped = new(FindMapped, LazyThreadSafetyMode.None);
        _next = new(() => _map.Value.FirstOrDefault(m => m.Start > Kept) is { Start: not 0, Offset: >= 0 and var offset } && Flow is { Method: var method } ? method.IndexOf(offset) : -1, LazyThreadSafetyMode.None);
        _waits = new(FindWaits, LazyThreadSafetyMode.None);
        _homes = new(FindHomes, LazyThreadSafetyMode.None);
        _lacksMap = new(() => Flow is not null && _session.Dac?.IlOffset(Kept) is null && !IsWrapper, LazyThreadSafetyMode.None);
        _straight = new(RunsStraight, LazyThreadSafetyMode.None);
        _tier = new(() => reader.Compiled.Tier(method, faulted ? address : address - 1), LazyThreadSafetyMode.None);
    }

    public ClrMethod Method { get; }

    public ulong Address { get; }

    public bool Faulted { get; }

    public DacFrame? Live { get; }

    public ILFlow? Flow => _flow.Value;

    /// <summary>The instruction the frame stopped at: the one that failed, or the call it made; null when the code is not read.</summary>
    public NativeCode? Native => _native.Value;

    /// <summary>Follows values back from the instruction the frame stopped at; null when the code or the registers are not read.</summary>
    public NativeFlow? NativeFlow => _nativeFlow.Value;

    /// <summary>The position of that instruction in <see cref="Native"/>; -1 when it is not found.</summary>
    public int Stop => Native is not { } native ? -1
        : Faulted && native.IndexOf(Address) is >= 0 and var exact ? exact
        : native.IndexBefore(Address);

    /// <summary>Whether the compiler optimized the code, and so may have put other methods in it.</summary>
    public bool IsOptimized => _tier.Value.Optimized != false;

    /// <summary>
    /// Whether the compiler had no record of what the method's calls reached when it ran before: it optimized the code at once,
    /// and the runtime makes such a record only of the code that a method starts with when it is compiled in tiers.
    /// </summary>
    public bool LacksProfile => _tier.Value.Tier is CodeTier.Untiered or CodeTier.Optimized;

    /// <summary>
    /// Whether the code took over from slower code of the method while that ran a loop. It starts at the loop, and finds the
    /// method's variables on the stack where the other code left them. Most minidumps lack the kind of the code, which then only the code itself shows.
    /// </summary>
    public bool TookOver => _tier.Value.Tier is { } tier ? tier == CodeTier.Tier1Osr : Native?.TakesOver(Flow?.Method.NativeArgumentCount) == true;

    /// <summary>Whether the runtime itself suspends the method, and so gives it the continuation to go on from.</summary>
    public bool TakesContinuation => _session.AsyncMethods?.TakesContinuation(Method.MethodDesc) == true;

    /// <summary>Whether the frame stopped in a handler of an exception, or in the code that runs when a protected region ends.</summary>
    public bool IsInHandler => Flow is { Method: var method } && _session.Dac?.IlOffset(Kept) is >= 0 and var offset
        && method.Regions.Any(r => offset >= r.HandlerOffset && offset < r.HandlerOffset + r.HandlerLength);

    /// <summary>The first operation of the statement the frame stopped in, and the first after it, by position; null when the IL is not read.</summary>
    public (int Start, int End)? Statement => _statement.Value;

    /// <summary>
    /// The operations that the frame can have stopped at, by position: those of <see cref="Statement"/>, and the first ones of the
    /// next where the runtime's map gives their machine code to the statement before (<see cref="ILFlow.OpenBranch"/>).
    /// </summary>
    public (int Start, int End)? Stopped => _stopped.Value;

    /// <summary>
    /// Whether the machine code of an operation outside the statement that the frame stopped in can look like a part of it all
    /// the same. The JIT maps only the first of what it makes of a statement. When it optimizes it can find that this does
    /// nothing, such as the call of a getter, and then the map has nothing of the statement: the code seems to be of whatever
    /// machine code comes before it. What a statement computes for a variable can also become a part of the one after it.
    /// </summary>
    public bool IsLeftOut(int operation)
    {
        if (!IsOptimized || Flow is not { } flow)
        {
            return false;
        }

        if (Statement is (var start, _) && flow.IsTestOfValue(operation, start))
        {
            return true;
        }

        if (flow.IsStored(operation) && _mapped.Value.Where(o => o > operation).DefaultIfEmpty(-1).Min() == Statement?.Start)
        {
            return true;
        }

        int before = _mapped.Value.Where(o => o <= operation).DefaultIfEmpty(-1).Max();
        return (flow.IsOfOpenStatement(operation) || before < flow.BlockStart(operation) || IsCopied(operation, flow)) && !IsCodeBefore(operation);
    }

    // Whether the code that the map gives to the statement can be of what comes after it, though that has an entry elsewhere: the
    // JIT copies the code behind a condition to where each of the ways there ends. When a way does nothing before that, such as giving
    // a variable what is in its register already, the map keeps one entry for both, that of the first.
    private bool IsCopied(int operation, ILFlow flow) => Statement is (var start, var end) && (operation < start || operation >= end) && flow.RunsOnTo(start, operation, without: _next.Value);

    /// <summary>
    /// Whether no instruction that the map gives to the statement up to where the frame stopped can be of an operation: that is of
    /// an earlier statement, to which this one does not lead back, and the frame stopped in what runs straight on from the first
    /// instruction of this one.
    /// </summary>
    public bool IsCodeBefore(int operation) => Statement is (var start, _) && operation < start && _straight.Value && !Flow!.Reaches(start, operation);

    /// <summary>
    /// Whether an operation is in a loop that comes after the statement that the frame stopped in, or that starts with it as its
    /// test. Optimized code does what comes out the same in all rounds of a loop once, before the loop and after a first test
    /// of its own, and the map gives that to the statement before it.
    /// </summary>
    public bool IsBeforeLoopOf(int operation)
    {
        return IsOptimized && Statement is (var start, var end) && Flow is { } flow
            && (operation >= end ? flow.Reaches(operation, operation, without: start) || IsTestedBy(flow, start, end) : operation < start && IsTestedBy(flow, start, end));

        bool IsTestedBy(ILFlow flow, int start, int end) => Enumerable.Range(start, end - start).Any(i => !flow.Method.Operations[i].Targets.IsEmpty)
            && (start == 0 || flow.Reaches(0, start, without: operation)) && flow.Reaches(start, operation) && flow.Reaches(operation, start);
    }

    /// <summary>
    /// Whether the dump has the method's IL, but not which of it the machine code is of. .NET 8 writes that to a heap dump on
    /// Windows, and to a minidump, only for the first code of a method and not for what is compiled again.
    /// </summary>
    public bool LacksMap => _lacksMap.Value;

    /// <summary>
    /// Whether the only branch to where the frame stopped is of another statement than the one that the map gives. Of calls
    /// that the compiler joined, it can later have found that all but one are never reached.
    /// </summary>
    public bool IsReachedFromElsewhere => NativeFlow?.OnlyBranch is { } branch && Statement is (var start, var end) && Flow is { Method: var method }
        && _session.Dac?.IlOffset(branch) is >= 0 and var offset && method.IndexOf(offset) is var from && (from < start || from >= end);

    /// <summary>
    /// Of the calls that the machine code of the statement makes to where the frame stopped at one, which that is, from 0, and how
    /// many there are; null when that is not known. Calls keep their order, but for those that optimized code can branch around.
    /// </summary>
    public (int Position, int Count)? AmongCalls
    {
        get
        {
            if (Faulted || Native is not { IsWhole: true } native || Stop is not (>= 0 and var stop) || Called(stop) is not { } called
                || _session.Dac is not { } dac || dac.IlOffset(Kept) is not (>= 0 and var statement))
            {
                return null;
            }

            int[] calls = [.. Enumerable.Range(0, native.Instructions.Count).Where(i => Called(i) == called && dac.IlOffset(native.Instructions[i].NextIP - 1) == statement)];
            return IsOptimized && Enumerable.Range(calls[0], calls[^1] - calls[0]).Any(i => !native.IsCall(i) && native.Instructions[i].FlowControl != Iced.Intel.FlowControl.Next)
                ? null
                : (Array.IndexOf(calls, stop), calls.Length);

            // A fixed address, or the fixed place of a cell that holds the address.
            (bool ByCell, ulong Address)? Called(int index) => !native.IsCall(index) ? null : native.Instructions[index] switch
            {
                { Op0Kind: OpKind.NearBranch64 } direct => (false, direct.NearBranchTarget),
                { Op0Kind: OpKind.Memory, IsIPRelativeMemoryOperand: true } relative => (true, relative.IPRelativeMemoryAddress),
                { Op0Kind: OpKind.Memory, MemoryBase: Register.None, MemoryIndex: Register.None } cell => (true, cell.MemoryDisplacement64),
                _ => null,
            };
        }
    }

    /// <summary>
    /// Whether the method can have waited for a task after the operation at <paramref name="from"/>, or after its start when that
    /// is null, and before the one at <paramref name="to"/>, or before any when that is null, so that the runtime suspended it there.
    /// </summary>
    public bool CanWait(int? from, int? to) => TakesContinuation && Flow is { } flow && Enumerable.Range(0, flow.Method.Operations.Count)
        .Any(i => IsAwait(i) && (from is not { } start || flow.Reaches(start, i)) && (to is not { } end || flow.Reaches(i, end, without: from ?? -1)));

    /// <summary>
    /// Whether an operation of the statement that the frame stopped in comes before the last task that the statement waited for
    /// until then: it ran, so that nothing was missing there. Code that is not optimized keeps the order of the IL.
    /// </summary>
    public bool IsBeforeWait(int operation) => !IsOptimized && Statement is (var start, var end) && operation >= start
        && _waits.Value is > 0 and < int.MaxValue and var passed && operation < Enumerable.Range(start, end - start).Where(IsAwait).Skip(passed - 1).FirstOrDefault(-1);

    /// <summary>What the runtime's data access library reads an argument or a local variable as, where the frame stopped.</summary>
    public DumpValue Variable(ILExpression variable)
    {
        if (Live is null || Flow is not { Method: var method })
        {
            return DumpValue.Unknown;
        }

        DeclaredType? declared = variable switch
        {
            ILArgument argument => method.Parameter(argument.Index)?.Type,
            ILLocal local => local.Index < method.Locals.Length ? method.Locals[local.Index] : null,
            _ => null,
        };
        if (Environment.GetEnvironmentVariable("DMDBG13") == method.Member.Name) {  Console.Error.WriteLine($"  v13 {variable.GetType().Name} stop {Stop} " + string.Join(" ; ", (Live.ReadArguments ?? []).Concat(Live.ReadLocals ?? []).Select(v => v is null ? "null" : $"{v.Name} home {v.Home:x} in {v.InRegister} r{v.Register} end {v.IsEnding} {(v.Bytes is null ? "-" : Convert.ToHexString(v.Bytes))}")) + $" | {string.Join(" ", Enumerable.Range(0, 16).Select(r => Live.Registers.TryGet(r, out ulong q) ? $"{r}:{q:x}" : $"{r}:?"))}"); }
        DumpValue value = Found(variable) is { Bytes: { } bytes } read ? Value(read, bytes, declared) : DumpValue.Unknown;

        // One that still has an object was not emptied.
        return value is { Kind: DumpValueKind.Something } or { Kind: DumpValueKind.Reference, Bits: not 0 } || !IsLeftBehind(variable) ? value : DumpValue.Unknown;
    }

    /// <summary>
    /// The register that has an argument or a local variable where the frame failed, by its number in a CONTEXT record; null when
    /// none is known to. Another variable can have taken over the register of one whose place ends there.
    /// </summary>
    public int? RegisterOf(ILExpression variable) => Found(variable) is { IsEnding: false, Register: var register } ? register : null;

    /// <summary>
    /// Whether a place on the stack where the code before this one left a variable (<see cref="TookOver"/>) is that of an argument
    /// or a local variable; null when the place is not known to be one's.
    /// </summary>
    public bool? IsHome(ulong place, ILExpression variable) => !_homes.Value.TryGetValue(place, out (bool, int) kept) ? null : kept == Key(variable);

    // An argument or a local variable as the library found it. One whose place ends at the instruction that failed is there only
    // when the instruction is the one that reads it last.
    private DacVariable? Found(ILExpression variable)
    {
        if (InFrame(Live, variable) is not { } found || (found.IsEnding && (found.Register is not { } last || Stop < 0 || !Native!.Reads(Stop, last) || !IsBrought(variable, last))))
        {
            return null;
        }

        return found.Register is { } register && IsOverwritten(variable, register) ? null : found;
    }

    // Whether the code came to the instruction that failed with a variable in a register. A place can also end there because the
    // code does that stands before it in memory, such as the way back to the start of a loop, which jumps elsewhere. Where a part
    // of the code is missing, so can a way to the instruction be, on which another variable that got the value of this one has the
    // register. The instruction is then the last to read the variable only if nothing after the read of the program does.
    private bool IsBrought(ILExpression variable, int register) => _marked is null
        || (Native!.Before(Stop) is { Count: > 0 } before
            && before.All(b => Native.Instructions[b] is not { Length: > 1, IP: var address } || InFrame(_marked(address), variable)?.Marked == register)
            && (Native.IsWhole || (variable.At >= 0 && Flow?.IsLiveAt(variable.At + 1, variable) == false)));

    private static (bool IsArgument, int Index) Key(ILExpression variable) => variable is ILArgument { Index: var argument } ? (true, argument) : (false, ((ILLocal)variable).Index);

    // Where the code before this one left the variables. This one loads those that it keeps in registers when it starts, so after
    // that the runtime's record of them says which is which. It has any other where that was, until it loads that too.
    private Dictionary<ulong, (bool IsArgument, int Index)> FindHomes()
    {
        Dictionary<ulong, (bool, int)> homes = [];
        if (!TookOver || _marked is null || Native is not { } native || _nativeFlow.Value is not { } flow)
        {
            return homes;
        }

        int first = native.HasStart ? native.Instructions.Index().FirstOrDefault(i => i.Item.Length > 1 && !SetsUp(i.Item.IP), (-1, default)).Index : -1;
        if (first >= 0 && _marked(native.Instructions[first].IP) is { } start)
        {
            Dictionary<int, ulong> loaded = [];
            foreach ((_, int register, ulong place) in flow.StackLoads.TakeWhile(l => l.At < first))
            {
                loaded[register] = place;
            }

            foreach (((bool, int) key, DacVariable variable) in Variables(start))
            {
                if ((variable.Home ?? (variable.Marked is { } register && loaded.TryGetValue(register, out ulong place) ? place : null)) is { } home)
                {
                    homes.TryAdd(home, key);
                }
            }
        }

        foreach ((int at, _, ulong place) in flow.StackLoads.SkipWhile(l => l.At < first).DistinctBy(static l => l.Place).Where(l => !homes.ContainsKey(l.Place)).Take(MostLoads).ToList())
        {
            if (_marked(native.Instructions[at].IP) is { } frame && Variables(frame).FirstOrDefault(v => v.Variable.Home == place) is { Variable: not null } found)
            {
                homes.TryAdd(place, found.Key);
            }
        }

        return homes;

        static IEnumerable<((bool, int) Key, DacVariable Variable)> Variables(DacFrame frame) =>
            (frame.ReadArguments ?? []).Select(static (v, i) => ((true, i), v!)).Concat((frame.ReadLocals ?? []).Select(static (v, i) => ((false, i), v!))).Where(static v => v.Item2 is not null);
    }

    private bool SetsUp(ulong address) => _session.Dac?.IlOffsets(address, 1, Kept) is [(_, BeforeCode)];

    private static DacVariable? InFrame(DacFrame? frame, ILExpression variable) => variable switch
    {
        ILArgument argument => frame?.ReadArguments?.ElementAtOrDefault(argument.Index),
        ILLocal local => frame?.ReadLocals?.ElementAtOrDefault(local.Index),
        _ => null,
    };

    // Whether the code can have put something else in the register that the library finds a variable in. The JIT stores a
    // variable that it sets once on the stack right there, if it needs the register or a handler can read the variable, and
    // records it as in the register all the same (genSpillLocal), while the register goes to others and the code reads the stack.
    private bool IsOverwritten(ILExpression variable, int register)
    {
        if (Flow is not { } flow)
        {
            return false;
        }

        (bool, int) key = Key(variable);
        if (!_overwritten.TryGetValue(key, out bool overwritten))
        {
            // Without all of its code nothing tells what else the register had. One that no handler reads the JIT stores only
            // where it runs out of registers.
            overwritten = _marked is not null && Stop is >= 0 and var stop && Native is { IsWhole: true } native
                ? native.Setters(register, stop).Any(i => IsOther(native, i)) && !flow.StepsOn(variable)
                : flow.IsKeptForHandlers(variable);
            _overwritten.Add(key, overwritten);
        }

        return overwritten;

        // A variable that gets its next value from its own last one is in the register throughout.
        bool IsOther(NativeCode native, int setter) => native.Instructions[setter] is { Length: > 1, IP: var address } && InFrame(_marked!(address), variable)?.Marked == register && !native.StepsOn(setter, register);
    }

    // Whether the frame no longer has what the statement read before it waited for a task.
    private bool IsLeftBehind(ILExpression variable) => _emptied && variable is ILArgument or ILLocal && Statement is (var start, var end) && Flow is { } flow
        && Enumerable.Range(start, end - start).Where(IsAwait).Take(_waits.Value).Any(i => !flow.IsLiveAt(i + 1, variable));

    /// <summary>What an argument that came in a register was, when the frame still has it in some register or on its stack.</summary>
    public DumpValue Passed(int register, ILArgument argument)
    {
        // The runtime gives a method that it calls again none of its arguments.
        return Flow is not { Method: var method } || NativeFlow?.Passed.TryGetValue(register, out ulong value) != true || (value == 0 && _resumed && method.IsRuntimeAsync)
            ? DumpValue.Unknown
            : Argument(argument.Index, value);
    }

    /// <summary>What an argument is, by the bits that the caller passed.</summary>
    public DumpValue Argument(int argument, ulong value)
    {
        if (Flow is not { Method: var method })
        {
            return DumpValue.Unknown;
        }

        DeclaredType? declared = method.Parameter(argument)?.Type;
        return declared is null ? method.Member.OfStruct ? new DumpValue(DumpValueKind.Struct, value) : DumpValue.Reference(value)
            : declared.IsReference ? DumpValue.Reference(value)
            : declared.Kind == ClrElementType.ByRef ? new DumpValue(DumpValueKind.Struct, value)
            : Number(value, declared.Kind);
    }

    private DumpValue Value(DacVariable variable, byte[] bytes, DeclaredType? declared)
    {
        Span<byte> padded = stackalloc byte[sizeof(ulong)];
        padded.Clear();
        bytes.AsSpan(0, Math.Min(bytes.Length, sizeof(ulong))).CopyTo(padded);
        ulong bits = BitConverter.ToUInt64(padded);
        if ((variable.Flags & (DacValueFlags.Reference | DacValueFlags.String | DacValueFlags.Array)) != 0
            || declared?.IsReference == true)
        {
            return bits != 0 && Stale == StaleObjects.InRegistersAndStack ? DumpValue.Something : DumpValue.Reference(bits);
        }

        return declared?.Kind switch
        {
            // Of optimized code, the library can name a place on the stack where the struct is not.
            ClrElementType.Struct => variable.Home is { } home && !IsOptimized ? new DumpValue(DumpValueKind.Struct, home, IsStale: Stale == StaleObjects.InRegistersAndStack) : DumpValue.Unknown,
            // The this of a struct's method is where the struct is.
            null => (variable.Flags & DacValueFlags.Pointer) != 0 && (Stale != StaleObjects.InRegistersAndStack || _runtime.Heap.GetSegmentByAddress(bits) is null) ? new DumpValue(DumpValueKind.Struct, bits) : DumpValue.Unknown,
            { } kind => Number(bits, kind),
        };
    }

    // A register or a slot of the stack holds more than a small number.
    private static DumpValue Number(ulong bits, ClrElementType kind) => kind switch
    {
        ClrElementType.Int8 => DumpValue.Number((sbyte)bits),
        ClrElementType.Int16 => DumpValue.Number((short)bits),
        ClrElementType.Int32 => DumpValue.Number((int)bits),
        ClrElementType.UInt8 or ClrElementType.Boolean => DumpValue.Number((byte)bits),
        ClrElementType.UInt16 or ClrElementType.Char => DumpValue.Number((ushort)bits),
        ClrElementType.UInt32 => DumpValue.Number((uint)bits),
        ClrElementType.Int64 or ClrElementType.UInt64 or ClrElementType.NativeInt or ClrElementType.NativeUInt => new DumpValue(DumpValueKind.Number, bits),
        _ => DumpValue.Unknown,
    };

    private StaleObjects Stale => _stale != StaleObjects.None && IsOptimized ? StaleObjects.InRegistersAndStack : _stale;

    // An address of the instruction the frame stopped at.
    private ulong Kept => Faulted ? Address : Address - 1;

    // Whether the method only calls another that the runtime can suspend.
    private bool IsWrapper => _session.AsyncMethods?.IsWrapper(Method.MethodDesc) == true;

    private bool IsAddressed((bool IsArgument, int Index) variable) => Flow?.IsAddressed(variable.IsArgument ? new ILArgument(0, variable.Index) : new ILLocal(0, variable.Index)) != false;

    private NativeFlow? Follow(bool allRegisters)
    {
        return Native is { } native && Stop is >= 0 and var stop
            ? new NativeFlow(native, _session.Target.DataReader, Live?.Registers, allRegisters ? NativeFlow.AllRegisters : NativeFlow.AllRegisters & ~native.Volatile, stop, native.IsWhole || !IsOptimized, Stale,
                SetsUp, TookOver ? place => !_homes.Value.TryGetValue(place, out (bool IsArgument, int Index) kept) || IsAddressed(kept) : null)
            : null;
    }

    // The runtime's map gives where the native code of some IL offsets starts, at least of each statement's first.
    private (int, int)? FindStatement()
    {
        if (Flow is not { Method: var method } || _session.Dac?.IlOffset(Kept) is not { } offset || IsWrapper)
        {
            return null;
        }

        int all = method.Operations.Count;

        if (offset < 0)
        {
            return (0, all);
        }

        int start = Math.Max(method.IndexOf(offset), 0);
        int end = _mapped.Value.Where(o => o > start).DefaultIfEmpty(all).Min();

        // The map can give a call an entry of its own, after the check that its object is not null.
        return (start, end < all && method.Operations[end].Code is { FlowControl: System.Reflection.Emit.FlowControl.Call } ? end + 1 : end);
    }

    // Whether the machine code runs straight from the first instruction that the map gives to the statement to where the frame
    // stopped. A call can be one that does not return, with the code of any other statement behind it.
    private bool RunsStraight()
    {
        if (Native is not { } native || Stop is not (>= 0 and var at) || _session.Dac is not { } dac || dac.IlOffset(Kept) is not (>= 0 and var statement))
        {
            return false;
        }

        while (dac.IlOffsets(native.Instructions[at].IP - 1, 1, Kept) is [var (_, offset)])
        {
            if (offset != statement)
            {
                return true;
            }

            if (native.Before(at) is not [var before] || before != at - 1 || native.IsCall(before))
            {
                return false;
            }

            at = before;
        }

        return false;
    }

    // How many awaits of the statement come before where the frame stopped: at most, when its machine code is not known. Code
    // that is not optimized keeps their order.
    private int FindWaits() => Native is { IsWhole: true } native && Stop is >= 0 and var stop && _session.Dac is { } dac && dac.IlOffset(Kept) is >= 0 and var statement
        ? Enumerable.Range(0, stop).Count(i => native.CanSuspend(i) && dac.IlOffset(native.Instructions[i].NextIP - 1) == statement)
        : int.MaxValue;

    // The operations that the runtime's map has machine code of, by position. The code that suspends the method, at the end of
    // its native code, has entries too, each in the middle of a statement.
    private HashSet<int> FindMapped()
    {
        if (Flow is not { Method: var method } flow || _session.Dac is not { } dac)
        {
            return [];
        }

        // The prolog has no operation, and nor has the epilog, behind which comes what the JIT put there.
        List<int?> entries = [.. _map.Value.Select(static m => m.Offset).Where(static o => o != NoCode).Select(o => o == BeforeCode ? null as int? : o < 0 ? -1 : method.IndexOf(o))];
        HashSet<int> mapped = [];
        bool isBehind = false;
        int? last = null;
        foreach (int? entry in entries)
        {
            isBehind = entry is { } at && (at < 0 || isBehind);
            last = entry is >= 0 and var operation && (!isBehind || !IsPartOfOther(operation) || (last < operation && last >= flow.BlockStart(operation))) ? operation : null;
            if (last is { } start && !IsAwait(start))
            {
                mapped.Add(start);
            }
        }

        if (dac.IlOffset(Kept) is >= 0 and var stopped && method.IndexOf(stopped) is var own && !IsAwait(own))
        {
            mapped.Add(own);
        }

        return mapped;

        // The JIT puts code that hardly ever runs, such as what throws in a method that it put into this one, behind the end of the
        // rest, with an entry of its own. A statement does not start there when it follows on another one in the IL and that has code
        // before the end: its own has too then, and no entry when nothing was left of the other one, since only one of them gets that. It
        // does where it comes straight after one that starts there.
        bool IsPartOfOther(int operation) => IsOptimized && flow.BlockStart(operation) is var block && entries.Exists(e => e >= block && e < operation);
    }

    // Whether an operation waits for a task in a method that the runtime itself suspends.
    private bool IsAwait(int operation) => TakesContinuation
        && Flow?.CallAt(operation) is { Method: { Type: "System.Runtime.CompilerServices.AsyncHelpers", Name: var name } } && name.Contains("Await", StringComparison.Ordinal);

    private (int, int)? FindStopped() => Statement is (var start, var end) && Flow is { } flow && flow.OpenBranch(end) is { } branch ? (start, branch + 1) : Statement;

    // The IL offsets that the runtime's map has of the code that ran. The map it gives for the method as a whole can be of
    // another version of its code, or lacking, but asking for each byte of very large code takes long.
    private IEnumerable<(ulong Start, int Offset)> ReadMap(DacProcess dac)
    {
        IReadOnlyList<(ulong Start, ulong Size)> regions = NativeCode.Regions(_session, Kept);
        return regions.Sum(static r => (long)r.Size) <= MaxSampledBytes
            ? regions.SelectMany(r => dac.IlOffsets(r.Start, r.Size, Kept))
            : ClrCode.ILMapOf(Method).Select(static m => (m.StartAddress, m.ILOffset));
    }
}
