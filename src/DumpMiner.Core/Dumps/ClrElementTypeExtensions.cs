// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

internal static class ClrElementTypeExtensions
{
    extension(ClrElementType type)
    {
        /// <summary>Whether a value of the type is a number, a character or a truth value.</summary>
        public bool IsPrimitive => type is (>= ClrElementType.Boolean and <= ClrElementType.Double) or ClrElementType.NativeInt or ClrElementType.NativeUInt;
    }
}
