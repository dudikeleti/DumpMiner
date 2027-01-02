// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DumpMiner.Native;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;

namespace DumpMiner.Dumps;

/// <summary>
/// Reads a dump as <paramref name="dump"/> does, and gives the runtime's data access library the registers from which it
/// finds what is on each thread's stack, where what the dump saved leads it wrong:
/// <list type="bullet">
/// <item>
/// A thread that the dump has no registers for gets zeros where ClrMD's readers leave the buffer as it was. The library does
/// not look at whether it got registers before it reads what a thread's stack references: it walks from what the buffer
/// holds, which an earlier walk can have left there. From a managed method of another thread, it reports what that thread
/// references, and misses what this one does. From zeros it starts at the frame that managed code leaves on the stack
/// before it calls native code.
/// </item>
/// <item>
/// A thread in <paramref name="managedCallers"/> gets the registers of the managed code that called the native code it runs
/// (see <see cref="ManagedCallers"/>).
/// </item>
/// <item>
/// A thread that throws an exception gets the registers of the code that threw it from <paramref name="throws"/>.
/// </item>
/// <item>
/// A thread in <paramref name="lostStacks"/>, whose stack the dump lost (see <see cref="LostStacks"/>), is not walked at all.
/// </item>
/// </list>
/// It also gives the library what is in <paramref name="repairs"/>.
/// </summary>
/// <remarks><paramref name="dump"/> is its owner's to dispose.</remarks>
internal sealed class WalkContextReader(IDataReader dump, IReadOnlyDictionary<uint, X64Registers> managedCallers, ThrowRegisters? throws = null, IReadOnlySet<uint>? lostStacks = null, LibraryRepairs? repairs = null) : IDataReader, IThreadReader, IDumpInfoProvider, IMemoryRegionReader
{
    /// <summary>Gets the dump's own reader, which gives each thread the registers the dump saved for it.</summary>
    public IDataReader Dump => dump;

    /// <summary>Gets what the library reads in place of what the dump has; null for most dumps.</summary>
    public LibraryRepairs? Repairs => repairs;

    /// <summary>
    /// The registers of the managed code that called the native code the thread runs, from which its stack is walked; null
    /// for a thread whose own registers are used.
    /// </summary>
    public X64Registers? ManagedCaller(uint osThreadId) => managedCallers.GetValueOrDefault(osThreadId);

    /// <summary>Whether the dump lost the thread's stack, so that nothing is known of it but the registers.</summary>
    public bool LacksStack(uint osThreadId) => lostStacks?.Contains(osThreadId) == true;

    public string DisplayName => dump.DisplayName;

    public bool IsThreadSafe => dump.IsThreadSafe;

    public OSPlatform TargetPlatform => dump.TargetPlatform;

    public Architecture Architecture => dump.Architecture;

    public int ProcessId => dump.ProcessId;

    public int PointerSize => dump.PointerSize;

    public bool IsMiniOrTriage => ((IDumpInfoProvider)dump).IsMiniOrTriage;

    public bool IsCreatedByDotNetRuntime => ((IDumpInfoProvider)dump).IsCreatedByDotNetRuntime;

    public bool GetThreadContext(uint threadID, uint contextFlags, Span<byte> context) => GetThreadContext(threadID, contextFlags, context, unknown: 0);

    /// <summary>
    /// Reads a thread's registers, with <paramref name="unknown"/> in those whose value is lost: native code need not keep
    /// every register of the managed code that called it.
    /// </summary>
    public bool GetThreadContext(uint threadID, uint contextFlags, Span<byte> context, ulong unknown)
    {
        if (!dump.GetThreadContext(threadID, contextFlags, context))
        {
            context.Clear();
            return false;
        }

        if (managedCallers.TryGetValue(threadID, out X64Registers? caller) && context.Length >= Unsafe.SizeOf<AMD64Context>())
        {
            caller.CopyTo(ref MemoryMarshal.AsRef<AMD64Context>(context), unknown);
        }

        return true;
    }

    public IEnumerable<uint> EnumerateOSThreadIds() => ((IThreadReader)dump).EnumerateOSThreadIds();

    public ulong GetThreadTeb(uint osThreadId) => ((IThreadReader)dump).GetThreadTeb(osThreadId);

    public IEnumerable<ModuleInfo> EnumerateModules() => dump.EnumerateModules();

    public IEnumerable<MemoryRegion> EnumerateMemoryRegions() => ((IMemoryRegionReader)dump).EnumerateMemoryRegions();

    public void FlushCachedData() => dump.FlushCachedData();

    public int Read(ulong address, Span<byte> buffer)
    {
        int read = throws?.Read(dump, address, buffer) ?? dump.Read(address, buffer);
        if (repairs is not null)
        {
            repairs.Put(address, buffer[..read]);
        }

        return read;
    }

    public bool Read<T>(ulong address, out T value)
        where T : unmanaged => dump.Read(address, out value);

    public T Read<T>(ulong address)
        where T : unmanaged => dump.Read<T>(address);

    public bool ReadPointer(ulong address, out ulong value) => dump.ReadPointer(address, out value);

    public ulong ReadPointer(ulong address) => dump.ReadPointer(address);
}
