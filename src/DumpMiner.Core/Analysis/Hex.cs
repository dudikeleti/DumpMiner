// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;

namespace DumpMiner.Analysis;

/// <summary>
/// The one textual form of addresses in reports, lowercase hexadecimal with a 0x prefix and no padding, and of metadata
/// tokens, padded to 8 digits so that the table byte leads.
/// </summary>
internal static class Hex
{
    public static string Address(ulong value) => string.Create(CultureInfo.InvariantCulture, $"0x{value:x}");

    /// <summary>The value of an address <see cref="Address(ulong)"/> wrote.</summary>
    public static ulong ParseAddress(string address) => ulong.Parse(address.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    /// <summary>The token as text; null for a nil token, whose row number (the low 24 bits) is 0, as the runtime gives arrays.</summary>
    public static string? Token(int token) => (token & 0x00FFFFFF) == 0 ? null : string.Create(CultureInfo.InvariantCulture, $"0x{(uint)token:x8}");
}
