// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

internal static class ClrArrayTypeExtensions
{
    extension(ClrType arrayType)
    {
        /// <summary>
        /// How far from an array's address its elements start: they follow the part of a size that all arrays of the type
        /// share, which also counts the header in front of the address. ClrMD asks the runtime's library, which cannot say it
        /// without the memory of the element's type, such as that of the basic types in a minidump of Windows, and then gives
        /// an address 2 GB away.
        /// </summary>
        public ulong ElementsOffset => (ulong)(arrayType.StaticSize - arrayType.Heap.Runtime.DataTarget.DataReader.PointerSize);
    }
}
