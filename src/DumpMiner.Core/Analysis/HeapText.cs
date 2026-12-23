// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Compares and hashes the characters of strings of a dump, read in parts, so that a string of a gigabyte costs no more
/// memory than a short one.
/// </summary>
internal sealed class HeapText(IMemoryReader memory) : IDisposable
{
    private const int PartChars = 32 * 1024;

    private readonly char[] _part = new char[PartChars];
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

    /// <summary>Whether the string of <paramref name="length"/> characters at <paramref name="address"/> is <paramref name="text"/>; null when it cannot be read.</summary>
    public bool? Equals(ulong address, int length, string text, StringComparison comparison) =>
        length != text.Length ? false : StartsWith(address, length, text, comparison);

    public bool? StartsWith(ulong address, int length, string text, StringComparison comparison) => MatchesAt(address, length, 0, text, comparison);

    public bool? EndsWith(ulong address, int length, string text, StringComparison comparison) => MatchesAt(address, length, length - text.Length, text, comparison);

    public bool? Contains(ulong address, int length, string text, StringComparison comparison)
    {
        // Each part starts with the last characters of the one before, so that a match across two parts is in one whole.
        int step = _part.Length - (text.Length - 1);
        for (int start = 0; start + text.Length <= length; start += step)
        {
            Span<char> part = _part.AsSpan(0, Math.Min(_part.Length, length - start));
            if (!Read(address, start, part))
            {
                return null;
            }

            if (((ReadOnlySpan<char>)part).Contains(text, comparison))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The first 128 bits of the SHA-256 of the characters; null when they cannot be read.</summary>
    public UInt128? Hash(ulong address, int length)
    {
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        bool read = true;
        for (int start = 0; start < length && read; start += _part.Length)
        {
            Span<char> part = _part.AsSpan(0, Math.Min(_part.Length, length - start));
            read = Read(address, start, part);
            if (read)
            {
                _hash.AppendData(MemoryMarshal.AsBytes(part));
            }
        }

        _hash.GetHashAndReset(digest);
        return read ? MemoryMarshal.Read<UInt128>(digest) : null;
    }

    public void Dispose() => _hash.Dispose();

    private bool? MatchesAt(ulong address, int length, int start, string text, StringComparison comparison)
    {
        if (start < 0 || length - start < text.Length)
        {
            return false;
        }

        Span<char> there = text.Length <= _part.Length ? _part.AsSpan(0, text.Length) : new char[text.Length];
        return Read(address, start, there) ? ((ReadOnlySpan<char>)there).Equals(text, comparison) : null;
    }

    // A string is its method table, its length as an int, then its characters.
    private bool Read(ulong address, int start, Span<char> characters)
    {
        Span<byte> bytes = MemoryMarshal.AsBytes(characters);
        return memory.Read(address + (ulong)memory.PointerSize + sizeof(int) + ((ulong)start * sizeof(char)), bytes) == bytes.Length;
    }
}
