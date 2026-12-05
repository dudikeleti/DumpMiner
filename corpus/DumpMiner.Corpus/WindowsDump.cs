// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace DumpMiner.Corpus;

/// <summary>Writes Windows dumps with dbghelp, for processes that have no .NET diagnostics channel (.NET Framework).</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsDump
{
    [Flags]
    private enum MiniDumpType : uint
    {
        Normal = 0,
        WithFullMemory = 0x2,
        WithHandleData = 0x4,
        WithUnloadedModules = 0x20,
        WithFullMemoryInfo = 0x800,
        WithThreadInfo = 0x1000,
        IgnoreInaccessibleMemory = 0x20000,
    }

    /// <summary>Writes a full-memory dump, the kind <c>procdump -ma</c> and Task Manager write.</summary>
    public static void WriteFull(Process process, string path) => Write(
        process,
        path,
        MiniDumpType.WithFullMemory | MiniDumpType.WithHandleData | MiniDumpType.WithUnloadedModules |
        MiniDumpType.WithFullMemoryInfo | MiniDumpType.WithThreadInfo | MiniDumpType.IgnoreInaccessibleMemory);

    /// <summary>Writes a minidump with the thread stacks and the module list, but neither the heap nor the module images.</summary>
    public static void WriteMini(Process process, string path) => Write(process, path, MiniDumpType.Normal);

    private static void Write(Process process, string path, MiniDumpType type)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        if (!MiniDumpWriteDump(process.SafeHandle, (uint)process.Id, file.SafeFileHandle, type, 0, 0, 0))
        {
            throw new CorpusException($"MiniDumpWriteDump failed: {Marshal.GetLastPInvokeErrorMessage()}");
        }
    }

    [DllImport("dbghelp.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MiniDumpWriteDump(
        SafeProcessHandle process,
        uint processId,
        SafeFileHandle file,
        MiniDumpType dumpType,
        nint exceptionParam,
        nint userStreamParam,
        nint callbackParam);
}
