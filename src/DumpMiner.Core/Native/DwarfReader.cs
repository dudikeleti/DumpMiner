// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Text;

namespace DumpMiner.Native;

/// <summary>Reads the encodings of DWARF call frame information from bytes copied out of the dump.</summary>
/// <param name="bytes">The bytes.</param>
/// <param name="address">The address in the dumped process of the first byte, which pc-relative pointers are relative to.</param>
/// <param name="dataBase">The address data-relative pointers are relative to: the start of <c>.eh_frame_hdr</c>.</param>
internal ref struct DwarfReader(ReadOnlySpan<byte> bytes, ulong address, ulong dataBase)
{
    public const byte AbsolutePointer = 0x00;
    public const byte Omit = 0xFF;

    private readonly ReadOnlySpan<byte> _bytes = bytes;

    public int Position { get; set; }

    /// <summary>Bytes a pointer of <paramref name="encoding"/> takes; 0 for variable-length and unknown formats.</summary>
    public static int EncodedSize(byte encoding) => (encoding & 0x0F) switch
    {
        0x00 => 8,
        0x02 or 0x0A => 2,
        0x03 or 0x0B => 4,
        0x04 or 0x0C => 8,
        _ => 0,
    };

    public bool TryReadByte(out byte value)
    {
        bool read = Position < _bytes.Length;
        value = read ? _bytes[Position++] : (byte)0;
        return read;
    }

    public bool TryReadUnsigned(int size, out ulong value)
    {
        value = 0;
        if (Position + size > _bytes.Length)
        {
            return false;
        }

        ReadOnlySpan<byte> field = _bytes.Slice(Position, size);
        value = size switch
        {
            1 => field[0],
            2 => BinaryPrimitives.ReadUInt16LittleEndian(field),
            4 => BinaryPrimitives.ReadUInt32LittleEndian(field),
            _ => BinaryPrimitives.ReadUInt64LittleEndian(field),
        };
        Position += size;
        return true;
    }

    public bool TryReadUleb(out ulong value)
    {
        value = 0;
        for (int shift = 0; shift < 64; shift += 7)
        {
            if (!TryReadByte(out byte part))
            {
                return false;
            }

            value |= (ulong)(part & 0x7F) << shift;
            if ((part & 0x80) == 0)
            {
                return true;
            }
        }

        return false;
    }

    public bool TryReadSleb(out long value)
    {
        value = 0;
        int shift = 0;
        byte part;
        do
        {
            if (shift >= 64 || !TryReadByte(out part))
            {
                return false;
            }

            value |= (long)(part & 0x7F) << shift;
            shift += 7;
        }
        while ((part & 0x80) != 0);

        if (shift < 64 && (part & 0x40) != 0)
        {
            value |= -1L << shift;
        }

        return true;
    }

    public bool TryReadString(out string value)
    {
        int end = _bytes[Position..].IndexOf((byte)0);
        if (end < 0)
        {
            value = string.Empty;
            return false;
        }

        value = Encoding.ASCII.GetString(_bytes.Slice(Position, end));
        Position += end + 1;
        return true;
    }

    public bool TryReadBlock(out byte[] block)
    {
        block = [];
        if (!TryReadUleb(out ulong length) || length > (ulong)(_bytes.Length - Position))
        {
            return false;
        }

        block = _bytes.Slice(Position, (int)length).ToArray();
        Position += (int)length;
        return true;
    }

    public bool Skip(ulong count)
    {
        if (count > (ulong)(_bytes.Length - Position))
        {
            return false;
        }

        Position += (int)count;
        return true;
    }

    /// <summary>Reads a pointer in one of the <c>DW_EH_PE</c> encodings; an indirect pointer is returned as the address it is stored at.</summary>
    public bool TryReadEncoded(byte encoding, out ulong value)
    {
        value = 0;
        if (encoding == Omit)
        {
            return false;
        }

        ulong fieldAddress = address + (ulong)Position;
        bool read;
        switch (encoding & 0x0F)
        {
            case 0x00:
                read = TryReadUnsigned(8, out value);
                break;
            case 0x01:
                read = TryReadUleb(out value);
                break;
            case 0x02:
            case 0x03:
            case 0x04:
                read = TryReadUnsigned(EncodedSize(encoding), out value);
                break;
            case 0x09:
                read = TryReadSleb(out long sleb);
                value = (ulong)sleb;
                break;
            case 0x0A:
                read = TryReadUnsigned(2, out value);
                value = (ulong)(long)(short)value;
                break;
            case 0x0B:
                read = TryReadUnsigned(4, out value);
                value = (ulong)(long)(int)value;
                break;
            case 0x0C:
                read = TryReadUnsigned(8, out value);
                break;
            default:
                return false;
        }

        if (!read)
        {
            return false;
        }

        switch (encoding & 0x70)
        {
            case 0x00:
                break;
            case 0x10:
                value += fieldAddress;
                break;
            case 0x30 when dataBase != 0:
                value += dataBase;
                break;
            default:
                // Text-, function- and alignment-relative pointers are not written for x64 Linux.
                return false;
        }

        return true;
    }
}
