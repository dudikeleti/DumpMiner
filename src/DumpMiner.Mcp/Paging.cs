// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace DumpMiner.Mcp;

/// <summary>
/// Opaque cursors for paged results. A cursor holds the offset of the next page and a fingerprint of the query, so
/// it cannot be used with other arguments.
/// </summary>
internal static class Paging
{
    /// <summary>The offset a <paramref name="cursor"/> continues from; 0 without a cursor.</summary>
    /// <exception cref="ArgumentException">The cursor is malformed or belongs to another query.</exception>
    public static int OffsetOf(string? cursor, string query)
    {
        if (cursor is null)
        {
            return 0;
        }

        string[] parts;
        try
        {
            parts = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(cursor)).Split('.');
        }
        catch (FormatException)
        {
            throw new ArgumentException("The cursor is not one this server returned.");
        }

        if (parts is not [var offset, var fingerprint] || fingerprint != Fingerprint(query) || !int.TryParse(offset, NumberStyles.None, CultureInfo.InvariantCulture, out int value))
        {
            throw new ArgumentException("The cursor belongs to another query or is not one this server returned. Call the tool again without a cursor.");
        }

        return value;
    }

    /// <summary>Describes the page of <paramref name="count"/> items from <paramref name="offset"/> in a list of <paramref name="total"/>.</summary>
    public static Page PageOf(int total, int offset, int count, string query)
    {
        int next = offset + count;
        return new Page
        {
            Total = total,
            Truncated = next < total,
            NextCursor = next < total ? Base64Url.EncodeToString(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{next}.{Fingerprint(query)}"))) : null,
        };
    }

    private static string Fingerprint(string query) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(query)).AsSpan(0, 8));
}
