// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DumpMiner.Corpus.Scenarios.Campaigns;

/// <summary>A shop's campaign, whose discount was compiled to machine code.</summary>
internal sealed class Campaign(string name, nint compiled)
{
    public string Name => name;

    /// <summary>The address of the function that returns the discount.</summary>
    public nint Compiled => compiled;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public unsafe int DiscountPercent() => ((delegate* unmanaged<int>)compiled)();
}

/// <summary>Compiles discounts to machine code, each to a page of one block of memory.</summary>
internal sealed partial class DiscountCompiler
{
    private const int PagesInBlock = 2;
    private const int ReadWrite = 0x3; // PROT_READ | PROT_WRITE
    private const int ReadExecute = 0x5; // PROT_READ | PROT_EXEC
    private const int PrivateAnonymous = 0x22; // MAP_PRIVATE | MAP_ANONYMOUS
    private const uint CommitReserve = 0x3000; // MEM_COMMIT | MEM_RESERVE
    private const uint PageReadWrite = 0x04;
    private const uint PageExecuteRead = 0x20;

    private readonly nint _block = OperatingSystem.IsWindows()
        ? VirtualAlloc(0, (nuint)(PagesInBlock * Environment.SystemPageSize), CommitReserve, PageReadWrite)
        : Map(0, (nuint)(PagesInBlock * Environment.SystemPageSize), ReadWrite, PrivateAnonymous, -1, 0);

    private int _pages;

    /// <summary>Writes a function that returns <paramref name="percent"/> to the next page, and returns its address.</summary>
    public unsafe nint Compile(short percent)
    {
        nint page = _block + (_pages++ * Environment.SystemPageSize);
        var code = new Span<byte>((void*)page, 8);
        if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(code, 0x5280_0000 | (uint)percent << 5); // mov w0, #percent
            BinaryPrimitives.WriteUInt32LittleEndian(code[4..], 0xD65F_03C0); // ret
        }
        else
        {
            code[0] = 0xB8; // mov eax, percent
            BinaryPrimitives.WriteInt32LittleEndian(code[1..], percent);
            code[5] = 0xC3; // ret
        }

        return page;
    }

    /// <summary>Lets the function at <paramref name="page"/> run, and no longer change.</summary>
    public static void MakeExecutable(nint page)
    {
        bool done = OperatingSystem.IsWindows()
            ? VirtualProtect(page, (nuint)Environment.SystemPageSize, PageExecuteRead, out _)
            : Protect(page, (nuint)Environment.SystemPageSize, ReadExecute) == 0;
        if (!done)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    [LibraryImport("libc", EntryPoint = "mmap", SetLastError = true)]
    private static partial nint Map(nint address, nuint length, int protection, int flags, int file, nint offset);

    [LibraryImport("libc", EntryPoint = "mprotect", SetLastError = true)]
    private static partial int Protect(nint address, nuint length, int protection);

    [LibraryImport("kernel32", SetLastError = true)]
    private static partial nint VirtualAlloc(nint address, nuint size, uint allocationType, uint protection);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool VirtualProtect(nint address, nuint size, uint protection, out uint before);
}
