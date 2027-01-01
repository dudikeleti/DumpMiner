// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using DumpMiner.Native;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Win32.SafeHandles;

namespace DumpMiner.Dumps;

/// <summary>
/// Opens the macOS cores that ClrMD cannot. createdump writes an LC_THREAD command with each thread's registers and, in
/// a segment at a fixed address, each thread's ID and stack pointer in the same order. ClrMD pairs the two by stack
/// pointer, so two threads saved with one stack pointer get one ID, and adding the second throws "An item with the same
/// key has already been added". Some cores hold two threads whose registers are all zero but the status flags.
/// </summary>
internal static class MachOThreadStates
{
    /// <summary>The two addresses at which ClrMD reads createdump's thread list.</summary>
    private static readonly ulong[] ThreadListAddresses = [0x0000_7FFF_FFF0_0000, 0x7FFF_FFFF_0000_0000];

    private const int ThreadListHeaderSize = 24;
    private const int ThreadListEntrySize = 16;
    private const int MaxCommandBytes = 64 * 1024 * 1024;

    /// <summary>The threads whose registers each data target was opened without.</summary>
    internal static readonly ConditionalWeakTable<DataTarget, IReadOnlySet<uint>> HiddenThreads = [];

    /// <summary>
    /// Opens a dump, hiding from ClrMD the thread states of a macOS core that it cannot key apart when none of them holds
    /// an address or integer register (see <see cref="Find"/>). ClrMD then reads the core through a stream, without its
    /// memory-mapped reader, which takes only a path.
    /// </summary>
    public static DataTarget LoadDump(string path, DataTargetOptions options)
    {
        if (Find(path, options.Limits) is not ({ Length: > 0 } commands, var threads))
        {
            return DataTarget.LoadDump(path, options);
        }

        var stream = new MaskedStream(File.OpenRead(path), [.. commands.Select(static at => (at, sizeof(uint)))]);
        DataTarget target = DataTarget.LoadDump(path, stream, leaveOpen: false, options);
        HiddenThreads.Add(target, threads);
        return target;
    }

    /// <summary>
    /// Opens the dump of <paramref name="target"/> once more, so that the runtime's data access library finds no registers
    /// for a thread that has none, and those of <paramref name="managedCallers"/> and <paramref name="throws"/> for their
    /// threads, and so that no thread of <paramref name="lostStacks"/> is walked and that <paramref name="chainEnds"/> are read
    /// (see <see cref="WalkContextReader"/>). It reads through <paramref name="target"/>, which has to stay open. Its heap is
    /// walked about a third slower, without ClrMD's memory-mapped reader.
    /// </summary>
    public static DataTarget WithWalkContexts(
        DataTarget target,
        IReadOnlyDictionary<uint, X64Registers> managedCallers,
        ThrowRegisters? throws,
        IReadOnlySet<uint> lostStacks,
        IReadOnlyDictionary<ulong, ulong> chainEnds,
        DataTargetOptions options)
    {
        var walked = new DataTarget(new WalkContextReader(target.DataReader, managedCallers, throws, lostStacks, chainEnds.Count > 0 ? chainEnds : null), options);
        if (HiddenThreads.TryGetValue(target, out IReadOnlySet<uint>? threads))
        {
            HiddenThreads.Add(walked, threads);
        }

        return walked;
    }

    /// <summary>
    /// Whether the dump lists the thread, but <see cref="LoadDump"/> hid its registers, which were zero but the status
    /// flags: ClrMD has no registers for it, although it had not exited.
    /// </summary>
    public static bool HidRegisters(DataTarget target, uint osThreadId) =>
        HiddenThreads.TryGetValue(target, out IReadOnlySet<uint>? threads) && threads.Contains(osThreadId);

    /// <summary>
    /// The file offsets of the LC_THREAD commands that ClrMD would give one thread ID, and the IDs listed for them, when
    /// none of them holds an address or integer register and hiding them leaves the other IDs apart. Empty
    /// when the file is not a core in createdump's layout within ClrMD's <paramref name="limits"/>, when ClrMD keys every
    /// thread apart, or when a state it cannot key holds a register: that dump fails to open as before rather than
    /// lose the registers.
    /// </summary>
    internal static (long[] Commands, IReadOnlySet<uint> ThreadIds) Find(string path, DataTargetLimits limits)
    {
        using SafeFileHandle file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        long length = RandomAccess.GetLength(file);
        Span<byte> header = stackalloc byte[DumpFormat.MachOHeaderSize];
        if (!DumpFormat.TryRead(file, 0, header)
            || BinaryPrimitives.ReadUInt32LittleEndian(header) != DumpFormat.MachOMagic64
            || BinaryPrimitives.ReadUInt32LittleEndian(header[12..]) != DumpFormat.MachOCore)
        {
            return ([], new HashSet<uint>());
        }

        Layout? layout = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) switch
        {
            DumpFormat.MachOX64 => new(Registers: 4, FloatingPoint: 5, RegisterBytes: 168, StackPointerAt: 56, IntegerBytes: 136),
            DumpFormat.MachOArm64 => new(Registers: 6, FloatingPoint: 17, RegisterBytes: 272, StackPointerAt: 248, IntegerBytes: 264),
            _ => null,
        };
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(header[16..]);
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(header[20..]);
        if (layout is not { } threadLayout || count > limits.MaxMachOLoadCommands || size == 0 || size > Math.Min(MaxCommandBytes, length - header.Length))
        {
            return ([], new HashSet<uint>());
        }

        byte[] commands = new byte[size];
        if (!DumpFormat.TryRead(file, header.Length, commands))
        {
            return ([], new HashSet<uint>());
        }

        List<(uint Id, ulong StackPointer)>? listed = null;
        var states = new List<(long Offset, ulong StackPointer, bool Zero)>();
        int at = 0;
        for (uint i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> command = commands.AsSpan(at);
            uint commandSize = command.Length >= 8 ? BinaryPrimitives.ReadUInt32LittleEndian(command[4..]) : 0;
            if (commandSize < 8 || commandSize > command.Length)
            {
                return ([], new HashSet<uint>());
            }

            command = command[..(int)commandSize];
            switch (BinaryPrimitives.ReadUInt32LittleEndian(command))
            {
                case DumpFormat.MachOSegment64 when commandSize >= 72 && ThreadListAddresses.Contains(BinaryPrimitives.ReadUInt64LittleEndian(command[24..])):
                    // createdump writes one thread list.
                    if (listed is not null || ReadThreadList(file, length, BinaryPrimitives.ReadUInt64LittleEndian(command[40..]), limits) is not { } list)
                    {
                        return ([], new HashSet<uint>());
                    }

                    listed = list;
                    break;
                case DumpFormat.MachOThread:
                    if (State(command[8..], threadLayout) is not var (stackPointer, zero))
                    {
                        return ([], new HashSet<uint>());
                    }

                    states.Add((header.Length + at, stackPointer, zero));
                    break;
            }

            at += (int)commandSize;
        }

        // ClrMD keys a state by the ID listed last for its stack pointer, else by its index.
        listed ??= [];
        Dictionary<ulong, uint> threadIds = listed.GroupBy(static t => t.StackPointer).ToDictionary(static g => g.Key, static g => g.Last().Id);
        var unkeyed = Keys(states, threadIds).GroupBy(static s => s.Key).Where(static g => g.Count() > 1).SelectMany(static g => g.Select(static s => s.State)).ToList();
        if (unkeyed.Count == 0 || unkeyed.Any(static s => !s.Zero))
        {
            return ([], new HashSet<uint>());
        }

        // Hiding states moves the index of those after them, which an unlisted state is keyed by.
        var hidden = unkeyed.Select(static s => s.Offset).ToHashSet();
        var kept = states.Where(s => !hidden.Contains(s.Offset)).ToList();
        if (Keys(kept, threadIds).Select(static s => s.Key).Distinct().Count() != kept.Count)
        {
            return ([], new HashSet<uint>());
        }

        var stackPointers = unkeyed.Select(static s => s.StackPointer).ToHashSet();
        return ([.. hidden.Order()], listed.Where(t => stackPointers.Contains(t.StackPointer)).Select(static t => t.Id).ToHashSet());

        static IEnumerable<((long Offset, ulong StackPointer, bool Zero) State, uint Key)> Keys(List<(long Offset, ulong StackPointer, bool Zero)> states, Dictionary<ulong, uint> threadIds) =>
            states.Select((state, index) => (state, threadIds.TryGetValue(state.StackPointer, out uint id) ? id : (uint)index));
    }

    /// <summary>
    /// The stack pointer of an LC_THREAD command and whether its address and integer registers are all zero, for a command
    /// as createdump writes it: those registers, the floating-point state, and less than 16 bytes of alignment. Null for
    /// any other layout, whose registers ClrMD versions read differently.
    /// </summary>
    private static (ulong StackPointer, bool Zero)? State(ReadOnlySpan<byte> body, Layout layout)
    {
        if (!TryReadState(ref body, out uint flavor, out ReadOnlySpan<byte> registers) || flavor != layout.Registers || registers.Length < layout.RegisterBytes
            || !TryReadState(ref body, out flavor, out _) || flavor != layout.FloatingPoint || body.Length >= 16)
        {
            return null;
        }

        return (BinaryPrimitives.ReadUInt64LittleEndian(registers[layout.StackPointerAt..]), !registers[..layout.IntegerBytes].ContainsAnyExcept((byte)0));
    }

    /// <summary>Reads one state of an LC_THREAD command: its flavor, then its size in 32-bit words, then the state.</summary>
    private static bool TryReadState(ref ReadOnlySpan<byte> body, out uint flavor, out ReadOnlySpan<byte> state)
    {
        flavor = 0;
        state = [];
        if (body.Length < 8 || BinaryPrimitives.ReadUInt32LittleEndian(body[4..]) is var words && words > (uint)(body.Length - 8) / 4)
        {
            return false;
        }

        flavor = BinaryPrimitives.ReadUInt32LittleEndian(body);
        state = body.Slice(8, (int)words * 4);
        body = body[(8 + state.Length)..];
        return true;
    }

    /// <summary>
    /// createdump's thread list at <paramref name="offset"/>, as ClrMD reads it: empty for a segment at that address
    /// without the list's signature, which ClrMD reads as memory; null when it cannot be read.
    /// </summary>
    private static List<(uint Id, ulong StackPointer)>? ReadThreadList(SafeFileHandle file, long length, ulong offset, DataTargetLimits limits)
    {
        Span<byte> header = stackalloc byte[ThreadListHeaderSize];
        if (length < ThreadListHeaderSize || offset > (ulong)(length - ThreadListHeaderSize) || !DumpFormat.TryRead(file, (long)offset, header))
        {
            return null;
        }

        if (!header[..16].TrimEnd((byte)0).SequenceEqual("THREADINFO"u8))
        {
            return [];
        }

        uint threads = BinaryPrimitives.ReadUInt32LittleEndian(header[20..]);
        if (threads > limits.MaxThreads || (long)threads * ThreadListEntrySize > length - ThreadListHeaderSize - (long)offset)
        {
            return null;
        }

        byte[] entries = new byte[threads * ThreadListEntrySize];
        if (!DumpFormat.TryRead(file, (long)offset + ThreadListHeaderSize, entries))
        {
            return null;
        }

        var list = new List<(uint Id, ulong StackPointer)>((int)threads);
        for (int i = 0; i < entries.Length; i += ThreadListEntrySize)
        {
            list.Add((BinaryPrimitives.ReadUInt32LittleEndian(entries.AsSpan(i)), BinaryPrimitives.ReadUInt64LittleEndian(entries.AsSpan(i + 8))));
        }

        return list;
    }

    /// <summary>Where the general-purpose registers sit in an LC_THREAD command of one processor.</summary>
    /// <param name="Registers">The flavor of the general-purpose registers: x86_THREAD_STATE64 or ARM_THREAD_STATE64.</param>
    /// <param name="FloatingPoint">The flavor createdump writes next: x86_FLOAT_STATE64 or ARM_NEON_STATE64.</param>
    /// <param name="RegisterBytes">The size of the registers.</param>
    /// <param name="StackPointerAt">Where the stack pointer is among them: rsp, or sp.</param>
    /// <param name="IntegerBytes">
    /// The size of the registers that hold addresses and integers, which come first: rax to rip, or x0 to pc. The status
    /// flags and segment registers after them can be set in a thread saved without registers, as on macOS on arm64.
    /// </param>
    private readonly record struct Layout(uint Registers, uint FloatingPoint, int RegisterBytes, int StackPointerAt, int IntegerBytes);
}
