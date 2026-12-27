// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>
/// Where the runtime can stop a method's native code for a garbage collection, as its GC information records it: at the
/// return address of a call (a safe point), or anywhere in a range of code compiled to be interruptible. The runtime
/// never stops the code elsewhere, as in a prolog or an epilog, so there it never reports what the method's frame holds.
/// Read as the runtime's <c>GcInfoDecoder</c> reads the header, for x64 and Arm64 code.
/// </summary>
/// <param name="CodeLength">Bytes of code the information describes.</param>
/// <param name="SafePoints">The offsets of the return addresses of the calls the code can be stopped at, in order.</param>
/// <param name="InterruptibleRanges">The ranges of offsets compiled to be interruptible, in order; the end is exclusive.</param>
/// <param name="RunningCodeStopsAtSafePoints">
/// Whether the runtime reads a frame that runs the code at a safe point as it reads one stopped there: GC information
/// version 4 and later records a safe point at the return address, which the code runs next; versions 2 and 3 record it
/// one byte earlier, inside the call, where no running code is.
/// </param>
internal sealed record GcInfoHeader(uint CodeLength, uint[] SafePoints, (uint Start, uint End)[] InterruptibleRanges, bool RunningCodeStopsAtSafePoints)
{
    // Header flags (GcInfoHeaderFlags).
    private const uint HasSecurityObject = 0x2;
    private const uint HasGSCookie = 0x4;
    private const uint HasPspSym = 0x8;
    private const uint GenericsInstContextMask = 0x30;
    private const uint HasStackBaseRegister = 0x40;
    private const uint HasEditAndContinueInfo = 0x100;
    private const uint HasReversePInvokeFrame = 0x200;

    // The bytes read at first; more where the safe points and slots need them.
    private const int FirstRead = 256;

    // A method's code is shorter than this; a longer length is not GC information.
    private const uint MaxCodeLength = 64 * 1024 * 1024;

    // A method has fewer slots than this; more is not GC information.
    private const uint MaxSlots = 1 << 20;

    /// <summary>
    /// Whether the runtime reports what a frame that runs the code at <paramref name="offset"/> holds as it would at a
    /// collection: in a range compiled to be interruptible, or at a safe point it reads as such. Elsewhere it reports
    /// the slots untracked by the information, read from the frame's registers as they are, and, in a method with
    /// interruptible ranges, the slots live where the first range starts.
    /// </summary>
    /// <param name="offset">The offset in the code, the cold part counted as if it followed the hot part at once.</param>
    public bool ReportsRunningCodeAt(uint offset) =>
        IsInterruptibleAt(offset)
        || (RunningCodeStopsAtSafePoints && Array.BinarySearch(SafePoints, offset) >= 0);

    /// <summary>
    /// Whether the code at <paramref name="offset"/> is in a range compiled to be interruptible. Of a frame that will not go
    /// on, where an exception was thrown, a collection reports nothing anywhere else.
    /// </summary>
    /// <param name="offset">The offset in the code, the cold part counted as if it followed the hot part at once.</param>
    public bool IsInterruptibleAt(uint offset) => InterruptibleRanges.Any(r => offset >= r.Start && offset < r.End);

    /// <summary>
    /// Reads the safe points and interruptible ranges of the GC information at <paramref name="address"/>, and past
    /// them its table of slots, which the runtime reads for every frame of the code it reports.
    /// </summary>
    /// <param name="read">Reads the memory the information is in.</param>
    /// <param name="address">Where the GC information starts.</param>
    /// <param name="architecture">The dumped process's architecture; only x64 and Arm64 code is read.</param>
    /// <param name="version">The version of the format, which the runtime sets; see <see cref="VersionOf(DumpSession, ClrRuntime)"/>.</param>
    public static GcInfoReading Read(ReadMemory read, ulong address, Architecture architecture, int version)
    {
        if (address == 0 || architecture is not (Architecture.X64 or Architecture.Arm64) || version is < 1 or > 5)
        {
            return default;
        }

        bool arm64 = architecture == Architecture.Arm64;
        // Versions 2 and 3 write the kind of value the method returns; versions before 4 record a safe point one byte
        // before the return address, and write the slots of a security object and of the PSP symbol.
        bool returnKind = version is 2 or 3;
        bool before4 = version < 4;
        var bits = new BitReader(read, address);
        GcInfoHeader? header = null;
        try
        {
            bool slim = bits.Read(1) == 0;
            uint flags;
            uint codeLength;
            if (slim)
            {
                flags = bits.Read(1) == 1 ? HasStackBaseRegister : 0;
                bits.Skip(returnKind ? 2 : 0);
                codeLength = Code(bits.Unsigned(8));
            }
            else
            {
                // Version 1 has no flag of a reverse P/Invoke frame.
                flags = bits.Read(version == 1 ? 9 : 10);
                bits.Skip(returnKind ? 4 : 0);
                codeLength = Code(bits.Unsigned(8));
                uint securityObject = before4 ? flags & HasSecurityObject : 0;
                if ((flags & HasGSCookie) != 0)
                {
                    bits.Unsigned(5); // prolog size
                    bits.Unsigned(3); // epilog size
                }
                else if ((flags & GenericsInstContextMask) != 0 || securityObject != 0)
                {
                    bits.Unsigned(5); // prolog size
                }

                if (securityObject != 0)
                {
                    bits.Signed(6);
                }

                if ((flags & HasGSCookie) != 0)
                {
                    bits.Signed(6);
                }

                if (before4 && (flags & HasPspSym) != 0)
                {
                    bits.Signed(6);
                }

                if ((flags & GenericsInstContextMask) != 0)
                {
                    bits.Signed(6);
                }

                if ((flags & HasStackBaseRegister) != 0)
                {
                    bits.Unsigned(arm64 ? 2 : 3);
                }

                if ((flags & HasEditAndContinueInfo) != 0)
                {
                    bits.Unsigned(4);
                    if (arm64)
                    {
                        bits.Unsigned(4);
                    }
                }

                if ((flags & HasReversePInvokeFrame) != 0)
                {
                    bits.Signed(6);
                }

                bits.Unsigned(3); // outgoing argument and scratch area
            }

            if (codeLength == 0 || codeLength > MaxCodeLength)
            {
                return default;
            }

            uint safePointCount = bits.Unsigned(arm64 ? 3 : 2);
            uint rangeCount = slim ? 0 : bits.Unsigned(1);
            // Offsets are counted in instructions of 4 bytes on Arm64, and in bytes on x64.
            uint normalized = Offset(codeLength);
            if (safePointCount > normalized || rangeCount > normalized)
            {
                return default;
            }

            int offsetBits = CeilingOfLog2(normalized);
            var safePoints = new uint[safePointCount];
            for (int i = 0; i < safePoints.Length; i++)
            {
                safePoints[i] = Code(offsetBits == 0 ? 0 : bits.Read(offsetBits)) + (before4 ? 1u : 0u);
                if (i > 0 && safePoints[i] <= safePoints[i - 1])
                {
                    return default;
                }
            }

            var ranges = new (uint Start, uint End)[rangeCount];
            uint lastEnd = 0;
            for (int i = 0; i < ranges.Length; i++)
            {
                uint start = checked(lastEnd + bits.Unsigned(6));
                uint end = checked(start + bits.Unsigned(6) + 1);
                if (end > normalized)
                {
                    return default;
                }

                ranges[i] = (Code(start), Code(end));
                lastEnd = end;
            }

            header = new GcInfoHeader(codeLength, safePoints, ranges, RunningCodeStopsAtSafePoints: !before4);
            return SkipSlotTable(bits, arm64) ? new GcInfoReading(header, Missing: false) : default;
        }
        catch (EndOfStreamException)
        {
            return new GcInfoReading(header, Missing: true);
        }
        catch (OverflowException)
        {
            return default;
        }

        uint Code(uint value) => arm64 ? value << 2 : value;
        uint Offset(uint value) => arm64 ? value >> 2 : value;
    }

    /// <summary>
    /// The GC information of the native code that holds <paramref name="address"/>, found through the runtime's data
    /// access library and read as it reads it, from the dump or from the module's file, and the address's offset in that
    /// code; null where the address is in no managed method's code, or the format of its information is not known.
    /// </summary>
    /// <param name="session">The open dump.</param>
    /// <param name="runtime">The runtime whose code it is.</param>
    /// <param name="address">An address in the code.</param>
    public static (GcInfoReading Reading, uint Offset)? Of(DumpSession session, ClrRuntime runtime, ulong address)
    {
        if (session.Dac is not { } dac || dac.CodeHeaderAt(address) is not { } code || VersionOf(session, runtime) is not { } version)
        {
            return null;
        }

        // Offsets count through the code as if its rarely run part followed the rest at once.
        uint hotSize = code.HotSize > 0 ? code.HotSize : code.Size;
        uint? offset = address >= code.Start && address - code.Start < hotSize ? (uint)(address - code.Start)
            : code.ColdSize > 0 && address >= code.ColdStart && address - code.ColdStart < code.ColdSize ? hotSize + (uint)(address - code.ColdStart)
            : null;
        return offset is { } at ? (Read(dac.Read, code.GCInfo, runtime.DataTarget.DataReader.Architecture, version), at) : null;
    }

    /// <summary>
    /// The version of the format of the GC information the runtime writes, which its version sets; null when that is
    /// not known. A runtime runs only code precompiled with GC information of its own format: .NET 10 loads ReadyToRun
    /// images of major version 16 and later, which hold version 4; .NET 11 those of 26 and later, which hold version 5.
    /// </summary>
    public static int? VersionOf(DumpSession session, ClrRuntime runtime) =>
        session.Summary.Runtimes.FirstOrDefault(r => r.RuntimeModulePath == runtime.ClrInfo.ModuleInfo.FileName) is { } summary
            ? VersionOf(summary.Kind, summary.Version)
            : null;

    /// <summary>
    /// The version of the GC information a runtime of <paramref name="kind"/> and product <paramref name="version"/>
    /// writes: 1 for .NET Core 1, 3 up to .NET 9 (version 2, of .NET Core 2, reads the same), 4 for .NET 10, 5 from
    /// .NET 11; null when the version is not known, as for .NET Framework, whose format no published source records.
    /// </summary>
    internal static int? VersionOf(RuntimeKind kind, string? version) => kind switch
    {
        RuntimeKind.Framework => null,
        _ when Version.TryParse(version?.Split('-', 2)[0], out Version? parsed) && parsed.Major > 0 => parsed.Major switch
        {
            1 => 1,
            < 10 => 3,
            10 => 4,
            _ => 5,
        },
        _ => null,
    };

    // Reads past the table of the slots the information describes: the registers, the stack slots it tracks and those
    // it does not, each written in full or as a step from the one before; false where it is not a table of slots.
    private static bool SkipSlotTable(BitReader bits, bool arm64)
    {
        uint registers = bits.Read(1) == 1 ? bits.Unsigned(arm64 ? 3 : 2) : 0;
        (uint stack, uint untracked) = bits.Read(1) == 1 ? (bits.Unsigned(2), bits.Unsigned(1)) : (0u, 0u);
        if ((ulong)registers + stack + untracked > MaxSlots)
        {
            return false;
        }

        if (registers > 0)
        {
            bits.Unsigned(3);
            uint flags = bits.Read(2);
            for (uint i = 1; i < registers; i++)
            {
                if (flags != 0)
                {
                    bits.Unsigned(3);
                    flags = bits.Read(2);
                }
                else
                {
                    bits.Unsigned(2);
                }
            }
        }

        SkipStackSlots(bits, stack);
        SkipStackSlots(bits, untracked);
        return true;

        static void SkipStackSlots(BitReader bits, uint count)
        {
            if (count == 0)
            {
                return;
            }

            bits.Read(2); // base
            bits.Signed(6);
            uint flags = bits.Read(2);
            for (uint i = 1; i < count; i++)
            {
                bits.Read(2);
                if (flags != 0)
                {
                    bits.Signed(6);
                    flags = bits.Read(2);
                }
                else
                {
                    bits.Unsigned(4);
                }
            }
        }
    }

    // CeilOfLog2 of the runtime: the bits of an offset below the normalized code length.
    private static int CeilingOfLog2(uint value) => value <= 1 ? 0 : 32 - System.Numerics.BitOperations.LeadingZeroCount(value - 1);

    /// <summary>
    /// The runtime's bit stream: bits in order from the least significant bit of each byte, numbers in chunks of a base
    /// count of bits, each followed by a bit that says whether another chunk follows.
    /// </summary>
    private sealed class BitReader(ReadMemory read, ulong address)
    {
        private byte[] _bytes = [];
        private long _position;

        public uint Read(int count)
        {
            ulong value = 0;
            for (int i = 0; i < count; i++, _position++)
            {
                value |= (ulong)Bit(_position) << i;
            }

            return checked((uint)value);
        }

        public void Skip(int count) => _position += count;

        public uint Unsigned(int chunkBits)
        {
            ulong result = 0;
            for (int shift = 0; ; shift += chunkBits)
            {
                uint chunk = Read(chunkBits + 1);
                if (shift >= 32)
                {
                    throw new OverflowException();
                }

                result |= (ulong)(chunk & ((1u << chunkBits) - 1)) << shift;
                if ((chunk & (1u << chunkBits)) == 0)
                {
                    return checked((uint)result);
                }
            }
        }

        public long Signed(int chunkBits)
        {
            long result = 0;
            for (int shift = 0; ; shift += chunkBits)
            {
                uint chunk = Read(chunkBits + 1);
                if (shift >= 63)
                {
                    throw new OverflowException();
                }

                result |= (long)(chunk & ((1u << chunkBits) - 1)) << shift;
                if ((chunk & (1u << chunkBits)) == 0)
                {
                    int unused = 64 - (shift + chunkBits);
                    return unused > 0 ? (result << unused) >> unused : result;
                }
            }
        }

        private int Bit(long position)
        {
            long index = position >> 3;
            if (index >= _bytes.Length)
            {
                Fill(index);
            }

            return (_bytes[index] >> (int)(position & 7)) & 1;
        }

        private void Fill(long index)
        {
            int length = (int)Math.Min(Math.Max(FirstRead, (index + 1) * 2), 1 << 20);
            if (index >= length)
            {
                throw new EndOfStreamException();
            }

            byte[] bytes = new byte[length];
            int count = read(address, bytes);
            if (count <= index)
            {
                throw new EndOfStreamException();
            }

            _bytes = bytes.AsSpan(0, count).ToArray();
        }
    }
}

/// <summary>What reading a method's GC information found.</summary>
/// <param name="Header">Where the runtime can stop the code; null where it was not read.</param>
/// <param name="Missing">
/// Whether the memory read, the dump's and the module file's, ends before the information's table of slots does. The
/// runtime reads that table for every frame of the code it reports, so it then reports nothing such a frame holds.
/// </param>
internal readonly record struct GcInfoReading(GcInfoHeader? Header, bool Missing);
