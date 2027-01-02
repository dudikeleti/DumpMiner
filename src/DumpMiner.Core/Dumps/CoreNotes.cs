// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>
/// The notes of a Linux core, which hold its threads' registers and its list of files, are a part of the file that is no
/// memory of the process: their header has address 0. ClrMD's memory-mapped reader (4.2) takes them for what the process
/// had there, so that a read near address 0, as through a null reference, gives bytes of the notes instead of nothing.
/// </summary>
internal static class CoreNotes
{
    /// <summary>
    /// Takes the notes off the memory that ClrMD's memory-mapped reader reads. Linux lets no ordinary process map address 0.
    /// Any other reader has no such list, and stays as it is.
    /// </summary>
    public static void LeaveOutOfMemory(IDataReader reader)
    {
        if (reader.TargetPlatform == OSPlatform.Linux
            && reader.GetType().GetField("_segments", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(reader) is Array { Length: > 0 } segments
            && segments.GetValue(0) is { } first
            && first.GetType().GetField("VirtualAddress") is { } start && start.GetValue(first) is 0UL)
        {
            // An empty segment holds no address, and the places of the others stay the same.
            segments.SetValue(Activator.CreateInstance(first.GetType()), 0);
        }
    }
}
