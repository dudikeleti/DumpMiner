// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Dumps;

/// <summary>Reads process memory; returns the number of bytes read, which is less than requested where memory is missing.</summary>
internal delegate int ReadMemory(ulong address, Span<byte> buffer);
