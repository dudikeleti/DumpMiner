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
    private const uint HasGSCookie = 0x4;
    private const uint HasPspSym = 0x8;
    private const uint GenericsInstContextMask = 0x30;
    private const uint HasStackBaseRegister = 0x40;
    private const uint HasEditAndContinueInfo = 0x100;
    private const uint HasReversePInvokeFrame = 0x200;
    private const int FlagBits = 10;

    // The bytes read at first; more where the safe points need them.
    private const int FirstRead = 256;

    // A method's code is shorter than this; a longer length is not GC information.
    private const uint MaxCodeLength = 64 * 1024 * 1024;

    /// <summary>
    /// Whether the runtime reports what a frame that runs the code at <paramref name="offset"/> holds as it would at a
    /// collection: in a range compiled to be interruptible, or at a safe point it reads as such. Elsewhere it reports
    /// the slots untracked by the information, read from the frame's registers as they are, and, in a method with
    /// interruptible ranges, the slots live where the first range starts.
    /// </summary>
    /// <param name="offset">The offset in the code, the cold part counted as if it followed the hot part at once.</param>
    public bool ReportsRunningCodeAt(uint offset) =>
        InterruptibleRanges.Any(r => offset >= r.Start && offset < r.End)
        || (RunningCodeStopsAtSafePoints && Array.BinarySearch(SafePoints, offset) >= 0);

    /// <summary>
    /// Reads the safe points and interruptible ranges of the GC information at <paramref name="address"/>; null where
    /// the dump lacks it, for an architecture other than x64 and Arm64, or where it does not decode as GC information.
    /// </summary>
    /// <param name="read">Reads the dump's memory.</param>
    /// <param name="address">Where the GC information starts.</param>
    /// <param name="architecture">The dumped process's architecture.</param>
    /// <param name="returnKind">
    /// Whether the headers hold the return kind and the PSP symbol, as those of GC information versions 2 and 3 do,
    /// which runtimes before .NET 10 write, .NET Framework included; see <see cref="HoldsReturnKind(DumpSession, ClrRuntime)"/>.
    /// </param>
    public static GcInfoHeader? Read(ReadMemory read, ulong address, Architecture architecture, bool returnKind)
    {
        if (address == 0 || architecture is not (Architecture.X64 or Architecture.Arm64))
        {
            return null;
        }

        bool arm64 = architecture == Architecture.Arm64;
        var bits = new BitReader(read, address);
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
                flags = bits.Read(FlagBits);
                bits.Skip(returnKind ? 4 : 0);
                codeLength = Code(bits.Unsigned(8));
                if ((flags & HasGSCookie) != 0)
                {
                    bits.Unsigned(5); // prolog size
                    bits.Unsigned(3); // epilog size
                }
                else if ((flags & GenericsInstContextMask) != 0)
                {
                    bits.Unsigned(5); // prolog size
                }

                if ((flags & HasGSCookie) != 0)
                {
                    bits.Signed(6);
                }

                if (returnKind && (flags & HasPspSym) != 0)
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
                return null;
            }

            uint safePointCount = bits.Unsigned(arm64 ? 3 : 2);
            uint rangeCount = slim ? 0 : bits.Unsigned(1);
            // Offsets are counted in instructions of 4 bytes on Arm64, and in bytes on x64.
            uint normalized = Offset(codeLength);
            if (safePointCount > normalized || rangeCount > normalized)
            {
                return null;
            }

            int offsetBits = CeilingOfLog2(normalized);
            var safePoints = new uint[safePointCount];
            for (int i = 0; i < safePoints.Length; i++)
            {
                // Versions 2 and 3 record a safe point one byte before the return address.
                safePoints[i] = Code(offsetBits == 0 ? 0 : bits.Read(offsetBits)) + (returnKind ? 1u : 0u);
                if (i > 0 && safePoints[i] <= safePoints[i - 1])
                {
                    return null;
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
                    return null;
                }

                ranges[i] = (Code(start), Code(end));
                lastEnd = end;
            }

            return new GcInfoHeader(codeLength, safePoints, ranges, RunningCodeStopsAtSafePoints: !returnKind);
        }
        catch (Exception e) when (e is EndOfStreamException or OverflowException)
        {
            return null;
        }

        uint Code(uint value) => arm64 ? value << 2 : value;
        uint Offset(uint value) => arm64 ? value >> 2 : value;
    }

    /// <summary>
    /// The GC information of the native code that holds <paramref name="address"/>, found through the runtime's data
    /// access library and read as it reads it, from the dump or from the module's file, and the address's offset in that
    /// code; null where the address is in no managed method's code, neither holds the information, or its format is not
    /// read (x86 code, or a runtime of unknown version).
    /// </summary>
    /// <param name="session">The open dump.</param>
    /// <param name="runtime">The runtime whose code it is.</param>
    /// <param name="address">An address in the code.</param>
    public static (GcInfoHeader Header, uint Offset)? Of(DumpSession session, ClrRuntime runtime, ulong address)
    {
        if (session.Dac is not { } dac || dac.CodeHeaderAt(address) is not { } code || HoldsReturnKind(session, runtime) is not { } returnKind)
        {
            return null;
        }

        // Offsets count through the code as if its rarely run part followed the rest at once.
        uint hotSize = code.HotSize > 0 ? code.HotSize : code.Size;
        uint? offset = address >= code.Start && address - code.Start < hotSize ? (uint)(address - code.Start)
            : code.ColdSize > 0 && address >= code.ColdStart && address - code.ColdStart < code.ColdSize ? hotSize + (uint)(address - code.ColdStart)
            : null;
        return offset is { } at && Read(dac.Read, code.GCInfo, runtime.DataTarget.DataReader.Architecture, returnKind) is { } header
            ? (header, at)
            : null;
    }

    /// <summary>
    /// Whether the runtime writes GC information whose headers hold the return kind, as runtimes before .NET 10 do (GC
    /// information versions 2 and 3), or not, as .NET 10 (version 4) and .NET 11 (version 5) do; null when the runtime's
    /// version is not known. A runtime runs only code precompiled with the GC information of its own format: .NET 10
    /// loads ReadyToRun images of major version 16 and later, which hold version 4; .NET 11 those of 26 and later,
    /// which hold version 5.
    /// </summary>
    public static bool? HoldsReturnKind(DumpSession session, ClrRuntime runtime) =>
        session.Summary.Runtimes.FirstOrDefault(r => r.RuntimeModulePath == runtime.ClrInfo.ModuleInfo.FileName) is { } summary
            ? HoldsReturnKind(summary.Kind, summary.Version)
            : null;

    /// <summary>Whether a runtime of <paramref name="kind"/> and product <paramref name="version"/> writes the return kind in its headers; null when the version is not known.</summary>
    internal static bool? HoldsReturnKind(RuntimeKind kind, string? version) => kind switch
    {
        RuntimeKind.Framework => true,
        _ when Version.TryParse(version?.Split('-', 2)[0], out Version? parsed) && parsed.Major > 0 => parsed.Major < 10,
        _ => null,
    };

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
