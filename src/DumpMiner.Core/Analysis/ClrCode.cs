// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Names the method at a code address. For an address that is not jitted code, ClrMD asks the DAC for a code header,
/// and the DAC of .NET 10 and 11 crashes the process when the address is the stub precode of a dynamic method, such as
/// the delegates ASP.NET Core and Entity Framework Core compile from expressions. So an address in a stub precode heap
/// is read here: the stub loads its method desc from a data slot it addresses, and only that method desc goes to the
/// runtime, which names the methods of P/Invoke and other stubs and no dynamic method.
/// </summary>
internal static class ClrCode
{
    private const int StubCodeBytes = 7;

    private static readonly ConditionalWeakTable<ClrRuntime, MemoryRange[]> StubHeaps = new();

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
        Span<byte> code = stackalloc byte[StubCodeBytes];
        return reader.Read(address, code) == code.Length
            && MethodDescSlot(reader.Architecture, address, code) is { } slot
            && reader.ReadPointer(slot) is not 0 and var methodDesc
                ? runtime.GetMethodByHandle(methodDesc)
                : null;
    }

    /// <summary>
    /// Where the stub precode at <paramref name="address"/> keeps its method desc, from the stub's first instruction:
    /// <c>mov r10, [rip+disp32]</c> on x64 and <c>ldr x10, literal</c> on Arm64; null for any other code.
    /// </summary>
    public static ulong? MethodDescSlot(Architecture architecture, ulong address, ReadOnlySpan<byte> code) => architecture switch
    {
        Architecture.X64 when code is [0x4C, 0x8B, 0x15, _, _, _, _, ..] =>
            address + StubCodeBytes + (ulong)(long)BinaryPrimitives.ReadInt32LittleEndian(code[3..]),
        Architecture.Arm64 when code.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(code) is var ldr && (ldr & 0xFF00001F) == 0x5800000A =>
            // The literal's offset is a signed count of 4-byte words in bits 5 to 23.
            address + (ulong)((long)((int)(ldr << 8) >> 13) * 4),
        _ => null,
    };

    private static bool InStubHeap(ClrRuntime runtime, ulong address)
    {
        MemoryRange[] heaps = StubHeaps.GetValue(runtime, static r =>
            [.. r.EnumerateClrNativeHeaps().Where(h => h.Kind == NativeHeapKind.NewStubPrecodeHeap).Select(h => h.MemoryRange).Distinct()]);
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
