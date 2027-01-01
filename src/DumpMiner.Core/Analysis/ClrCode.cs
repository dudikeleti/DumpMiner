// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DumpMiner.Dumps;
using DumpMiner.Memory;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Names the method at a code address. For an address that is not jitted code, ClrMD asks the DAC for a code header,
/// and the DAC of .NET 10 and 11 crashes the process on a return buffer stub: the stub precode through which a delegate
/// calls a static method closed over its first argument that returns a struct through a hidden buffer, as the delegates
/// ASP.NET Core compiles for async actions do. So an address in a stub precode heap is read here, and only the method
/// desc the stub keeps goes to the runtime.
/// </summary>
internal static class ClrCode
{
    // The instructions read of a stub: x64's load of the secret parameter, 7 bytes, or Arm64's two loads.
    private const int StubCodeBytes = 8;

    private const int X64LoadBytes = 7;

    private const ulong StubPageSize = 0x4000;

    private const int MemoryPageSize = 0x1000;

    // The stub precode type of a return buffer stub, whose secret parameter is its own data: the target, then the method desc.
    private const ulong ReturnBufferStub = 0x08;

    private static readonly ConditionalWeakTable<ClrRuntime, MemoryRange[]> StubHeaps = new();

    private static readonly ConditionalWeakTable<ClrRuntime, MemoryRange[]> PrecodeHeaps = new();

    private static readonly ConditionalWeakTable<ClrRuntime, MemoryRange[]> DynamicCodeHeaps = new();

    private static readonly ConditionalWeakTable<ClrRuntime, MemoryRange[]> CodeHeaps = new();

    private static readonly ConditionalWeakTable<ClrRuntime, MemoryRange[]> FreeRegions = new();

    /// <summary>
    /// The method whose descriptor is at an address that a person gave, which can be any; null when none is there. What an object or
    /// a stack holds can lead the runtime's library round as a descriptor does, and on Linux and macOS some of it ends this process.
    /// So can what the garbage collector left in memory that it keeps for later.
    /// </summary>
    public static ClrMethod? MethodDescribedAt(ClrRuntime runtime, ulong address) =>
        !runtime.Heap.Segments.Any(s => s.CommittedMemory.Contains(address) || s.ReservedMemory.Contains(address)) && !StackBounds.Read(runtime).Values.Any(s => address >= s.Limit && address < s.Base)
            && !In(FreeRegions.GetValue(runtime, static r => [.. r.EnumerateClrNativeHeaps().Where(MemoryComposition.IsFreeRegion).Select(static h => h.MemoryRange)]), address)
            ? runtime.GetMethodByHandle(address)
            : null;

    /// <summary>The runtime's map of a method's current code to IL; empty when it has none, and where its library cannot be asked for it.</summary>
    public static ImmutableArray<ILToNativeMap> ILMapOf(ClrMethod method) => HasInstances(method) ? method.ILOffsetMap : [];

    /// <summary>Whether the runtime's library can go through the instances of a method: see <see cref="MethodTableCheck.HasInstances"/>.</summary>
    public static bool HasInstances(ClrMethod method) => MethodTableCheck.HasInstances(method.Type.Heap.Runtime.DataTarget.DataReader, method.MethodDesc);

    /// <summary>The method whose code or stub is at <paramref name="address"/>; null when the runtime names none.</summary>
    public static ClrMethod? MethodAt(ClrRuntime runtime, ulong address)
    {
        if (address == 0)
        {
            return null;
        }

        if (!InStubHeap(runtime, address))
        {
            return runtime.GetMethodByInstructionPointer(address);
        }

        IDataReader reader = runtime.DataTarget.DataReader;
        return StubMethodDesc(reader, reader.Architecture, address) is { } methodDesc ? runtime.GetMethodByHandle(methodDesc) : null;
    }

    /// <summary>
    /// The method desc the stub precode at <paramref name="address"/> keeps; null when it keeps none or the code is not
    /// a stub precode. A stub's data is its secret parameter, its target and its type, each a pointer.
    /// </summary>
    public static ulong? StubMethodDesc(IMemoryReader memory, Architecture architecture, ulong address)
    {
        // A dump can leave out the stubs' code, which is executable, and keep their data, which the runtime puts one
        // interleaving page after the code: 16 KiB on x64 and Arm64, more only on Arm64 Unix with larger memory pages.
        Span<byte> code = stackalloc byte[StubCodeBytes];
        ulong? slot = memory.Read(address, code) == code.Length ? DataSlot(architecture, address, code)
            : architecture is Architecture.X64 or Architecture.Arm64 ? address + StubPageSize
            : null;
        if (slot is not { } data)
        {
            return null;
        }

        ulong pointer = (ulong)memory.PointerSize;
        ulong secret = memory.ReadPointer(data);
        ulong methodDesc = memory.ReadPointer(data + (2 * pointer)) == ReturnBufferStub ? memory.ReadPointer(secret + pointer) : secret;
        return methodDesc == 0 ? null : methodDesc;
    }

    /// <summary>
    /// The method table that the chunk of the method descriptor at <paramref name="methodDesc"/> records, read as .NET 8 and
    /// later lay it out, and a .NET whose version the dump does not tell, as on Linux; null for an earlier runtime, or when
    /// the dump lacks it.
    /// </summary>
    public static ulong? MethodTableOf(ClrRuntime runtime, ulong methodDesc)
    {
        IDataReader memory = runtime.DataTarget.DataReader;
        ulong pointer = (ulong)memory.PointerSize;
        return runtime.ClrInfo is { Flavor: ClrFlavor.Core, Version.Major: 0 or >= 8 } && MethodTableCheck.ChunkOf(memory, methodDesc) is { } chunk && chunk < methodDesc
            && memory.ReadPointer(chunk, out ulong table) && table != 0 && table % pointer == 0
                ? table
                : null;
    }

    /// <summary>
    /// Where the stub precode at <paramref name="address"/> keeps its data, from the instruction that loads the secret
    /// parameter: the first, <c>mov r10, [rip+disp32]</c>, on x64; on Arm64 the second, <c>ldr x12, literal</c>, after
    /// <c>ldr x10, literal</c> of the target, the next pointer of the data. Null for any other code.
    /// </summary>
    public static ulong? DataSlot(Architecture architecture, ulong address, ReadOnlySpan<byte> code) => architecture switch
    {
        Architecture.X64 when code is [0x4C, 0x8B, 0x15, _, _, _, _, ..] =>
            address + X64LoadBytes + (ulong)(long)BinaryPrimitives.ReadInt32LittleEndian(code[3..]),
        Architecture.Arm64 when code.Length >= 8
            && LiteralSlot(address, code, register: 10) is { } target
            && LiteralSlot(address + 4, code[4..], register: 12) is { } secret
            && target == secret + 8 => secret,
        _ => null,
    };

    // Where ldr x<register>, literal at address loads from: the literal's offset is a signed count of 4-byte words in
    // bits 5 to 23.
    private static ulong? LiteralSlot(ulong address, ReadOnlySpan<byte> code, uint register) =>
        BinaryPrimitives.ReadUInt32LittleEndian(code) is var ldr && (ldr & 0xFF00001F) == (0x58000000 | register)
            ? address + (ulong)((long)((int)(ldr << 8) >> 13) * 4)
            : null;

    /// <summary>Whether <paramref name="address"/> is in a heap of stub precodes, whose method ClrMD's lookup can crash on.</summary>
    public static bool InStubHeap(ClrRuntime runtime, ulong address) => In(StubHeaps.GetValue(runtime, static r => Heaps(r, NativeHeapKind.NewStubPrecodeHeap)), address);

    /// <summary>
    /// Whether <paramref name="address"/> is in a heap of precodes, stub or fixup: the stubs a call to a method goes
    /// through, which jump to the method's code, or to the runtime to compile it, and keep nothing on the stack.
    /// </summary>
    public static bool InPrecodeHeap(ClrRuntime runtime, ulong address) =>
        In(PrecodeHeaps.GetValue(runtime, static r => Heaps(r, NativeHeapKind.NewStubPrecodeHeap, NativeHeapKind.FixupPrecodeHeap)), address);

    /// <summary>
    /// Whether the compiled code of a managed method is at <paramref name="address"/>, rather than a stub that leads to it.
    /// ClrMD names no method for the code of a dynamic one, such as a compiled regular expression's, and names a
    /// precode's method as if the precode were its code. Before .NET 10 it also names the method that a native function of
    /// the runtime implements, at the function's first instruction.
    /// </summary>
    public static bool IsCompiledCode(ClrRuntime runtime, ulong address) =>
        In(DynamicCodeHeaps.GetValue(runtime, static r => Heaps(r, NativeHeapKind.HostCodeHeap)), address)
        || (!InPrecodeHeap(runtime, address) && !InRuntime(runtime, address) && runtime.GetMethodByInstructionPointer(address) is not null);

    /// <summary>Whether <paramref name="address"/> is in the runtime's own library, which has no code of managed methods.</summary>
    public static bool InRuntime(ClrRuntime runtime, ulong address) =>
        runtime.ClrInfo.ModuleInfo is var library && address - library.ImageBase < ModuleImage.Size(library, runtime.DataTarget.DataReader, map: null);

    /// <summary>
    /// Whether the compiled code of a managed method made the call that returns to <paramref name="returnAddress"/>. All
    /// else in the memory the JIT compiler keeps code in are jumps, which call nothing. So this also finds a method the
    /// runtime cannot name: the heap dumps that .NET 10 writes on Windows lack what comes before the code of a method that
    /// the runtime's walk does not list, such as one that crashed in a helper of the runtime.
    /// </summary>
    public static bool IsCompiledCaller(ClrRuntime runtime, ulong returnAddress) =>
        In(CodeHeaps.GetValue(runtime, static r => Heaps(r, NativeHeapKind.LoaderCodeHeap, NativeHeapKind.HostCodeHeap)), returnAddress)
        || IsCompiledCode(runtime, returnAddress);

    /// <summary>
    /// Whether the runtime's module keeps an address in the page of <paramref name="address"/>, which is code in no
    /// module: then that code is the runtime's own. So is its write barrier, which stores a reference in an object: the
    /// runtime runs a copy of it that it can change, in memory that no list of its heaps names.
    /// </summary>
    public static bool InRuntimeCopy(ClrRuntime runtime, IDataReader memory, ulong address)
    {
        ulong page = address & ~(ulong)(MemoryPageSize - 1);
        ModuleInfo module = runtime.ClrInfo.ModuleInfo;
        byte[] buffer = new byte[MemoryPageSize];
        for (ulong at = module.ImageBase; at < module.ImageBase + (ulong)module.ImageSize; at += MemoryPageSize)
        {
            int read = Math.Max(memory.Read(at, buffer), 0);
            foreach (ulong word in MemoryMarshal.Cast<byte, ulong>(buffer.AsSpan(0, read)))
            {
                if (word - page < MemoryPageSize)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static MemoryRange[] Heaps(ClrRuntime runtime, params ReadOnlySpan<NativeHeapKind> kinds)
    {
        List<MemoryRange> heaps = [];
        // ClrMD's list of all native heaps has the runtime's handles too, and its library ends the process where a dump lost those.
        foreach (ClrNativeHeapInfo heap in runtime.EnumerateJitManagers().SelectMany(static m => m.EnumerateNativeHeaps()).Concat(LoaderHeaps.Of(runtime)))
        {
            if (kinds.Contains(heap.Kind) && !heaps.Contains(heap.MemoryRange))
            {
                heaps.Add(heap.MemoryRange);
            }
        }

        return [.. heaps];
    }

    /// <summary>
    /// The heaps the JIT compiler keeps code in. The runtime's data access library walks a loader code heap by its kind;
    /// ClrMD walks it at an address it adjusts by the runtime's version, which it reads as 0.0 from a dump of Linux: there
    /// it reads one empty heap at 0 for .NET 10. It is asked only where <paramref name="dac"/> cannot tell.
    /// </summary>
    internal static IEnumerable<ClrNativeHeapInfo> Heaps(ClrJitManager manager, DacProcess? dac) =>
        dac?.CodeHeaps(manager.Address) is { } heaps
            ? heaps.Select(static h => new ClrNativeHeapInfo(new MemoryRange(h.Start, h.Start + h.Size), h.Host ? NativeHeapKind.HostCodeHeap : NativeHeapKind.LoaderCodeHeap, ClrNativeHeapState.Active))
            : manager.EnumerateNativeHeaps().Where(static h => h.MemoryRange.Start != 0);

    private static bool In(MemoryRange[] heaps, ulong address)
    {
        foreach (MemoryRange heap in heaps)
        {
            if (heap.Contains(address))
            {
                return true;
            }
        }

        return false;
    }
}
