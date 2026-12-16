// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;

namespace DumpMiner.Analysis;

/// <summary>
/// A method body's header and exception clauses as the module stores them (ECMA-335 II.25.4), read from the body's
/// bytes: what IL assembly and System.Reflection.Metadata decode, kept as stored.
/// </summary>
internal sealed record MethodBodyLayout(MethodBodyHeader Header, IReadOnlyList<StoredClause> Clauses)
{
    private const byte TinyFormat = 0x2;
    private const int FatFormat = 0x3;
    private const int MoreSections = 0x8;
    private const byte ExceptionTable = 0x1;
    private const byte FatSection = 0x40;
    private const byte MoreSectionsFollow = 0x80;
    private const int SmallClauseSize = 12;
    private const int FatClauseSize = 24;

    /// <summary>Reads the layout of a whole body, header to its last section; null when the bytes are no body.</summary>
    public static MethodBodyLayout? Read(ReadOnlySpan<byte> body)
    {
        if (body.IsEmpty)
        {
            return null;
        }

        if ((body[0] & 0x3) == TinyFormat)
        {
            return new MethodBodyLayout(new MethodBodyHeader(MethodBodyFormat.Tiny, Convert.ToHexStringLower(body[..1]), null), []);
        }

        if (body.Length < 12 || (BinaryPrimitives.ReadUInt16LittleEndian(body) & 0x3) != FatFormat)
        {
            return null;
        }

        ushort flagsAndSize = BinaryPrimitives.ReadUInt16LittleEndian(body);
        int headerSize = (flagsAndSize >> 12) * 4;
        int codeSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(body[4..]);
        if (headerSize < 12 || codeSize < 0 || (long)headerSize + codeSize > body.Length)
        {
            return null;
        }

        var header = new MethodBodyHeader(MethodBodyFormat.Fat, Convert.ToHexStringLower(body[..headerSize]), flagsAndSize & 0xFFF);
        List<StoredClause> clauses = [];
        bool more = (flagsAndSize & MoreSections) != 0;
        int at = headerSize + codeSize;
        while (more)
        {
            at = (at + 3) & ~3;
            if (at + 4 > body.Length)
            {
                return null;
            }

            byte kind = body[at];
            bool fat = (kind & FatSection) != 0;
            int dataSize = fat ? body[at + 1] | body[at + 2] << 8 | body[at + 3] << 16 : body[at + 1];
            if (dataSize < 4 || at + dataSize > body.Length)
            {
                return null;
            }

            if ((kind & ExceptionTable) != 0)
            {
                int size = fat ? FatClauseSize : SmallClauseSize;
                for (int clause = at + 4; clause + size <= at + dataSize; clause += size)
                {
                    clauses.Add(StoredClause.Read(body.Slice(clause, size), fat));
                }
            }

            at += dataSize;
            more = (kind & MoreSectionsFollow) != 0;
        }

        return new MethodBodyLayout(header, clauses);
    }
}

/// <summary>An exception clause as the method body stores it.</summary>
/// <param name="Flags">The clause's flags: 0 catch, 1 filter, 2 finally, 4 fault.</param>
/// <param name="ClassTokenOrFilterOffset">The catch type's token, or the filter's offset.</param>
/// <param name="Fat">Whether it is in the fat form.</param>
/// <param name="Bytes">Its bytes in hexadecimal.</param>
internal sealed record StoredClause(int Flags, uint ClassTokenOrFilterOffset, bool Fat, string Bytes)
{
    public static StoredClause Read(ReadOnlySpan<byte> clause, bool fat) => new(
        fat ? (int)BinaryPrimitives.ReadUInt32LittleEndian(clause) : BinaryPrimitives.ReadUInt16LittleEndian(clause),
        BinaryPrimitives.ReadUInt32LittleEndian(clause[(fat ? 20 : 8)..]),
        fat,
        Convert.ToHexStringLower(clause));
}
