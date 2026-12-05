// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;

namespace DumpMiner.Analysis;

/// <summary>The one textual form of addresses in reports: lowercase hexadecimal with a 0x prefix and no padding.</summary>
internal static class Hex
{
    public static string Address(ulong value) => string.Create(CultureInfo.InvariantCulture, $"0x{value:x}");
}
