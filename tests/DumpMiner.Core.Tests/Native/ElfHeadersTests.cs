// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.InteropServices;
using DumpMiner.Memory;
using DumpMiner.Native;
using DumpMiner.Tests.TestSupport;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Native;

/// <summary>What an ELF module's own headers say of its memory, against what the kernel says of the modules of this process.</summary>
public sealed class ElfHeadersTests
{
    // Where the runtime or the module itself changes a page later, the headers cannot know it: none of these does.
    private static readonly string[] Libraries = ["libc.so.6", "libm.so.6", "libclrjit.so", "libhostpolicy.so", "libSystem.Native.so"];

    [Fact]
    public void The_headers_of_a_module_give_each_page_the_protection_that_the_loader_gave_it()
    {
        int compared = 0;
        foreach (IGrouping<string, (AddressRange Range, RegionProtection Protection, string Path)> mapped in Mapped(Libraries))
        {
            ulong start = mapped.Min(static m => m.Range.Start);
            using NativeModuleSet modules = FromFile(mapped.Key, start);
            ElfHeaders headers = Assert.IsType<ElfHeaders>(ElfHeaders.TryRead(modules.Find(start)!));
            foreach ((AddressRange range, RegionProtection protection, _) in mapped)
            {
                for (ulong page = range.Start; page < range.End; page += 0x1000, compared++)
                {
                    Assert.True(protection == headers.ProtectionAt(page), $"{mapped.Key}+0x{page - start:x}: the kernel says {protection}, the headers {headers.ProtectionAt(page)?.ToString() ?? "nothing"}.");
                }
            }

            Assert.Null(headers.ProtectionAt(start - 1));
            Assert.Equal(4, mapped.Select(static m => m.Protection).Append(RegionProtection.None).Distinct().Count());
        }

        Assert.InRange(compared, 500, int.MaxValue);
    }

    // The tables are read from the file, as for a dump that holds neither them nor the slots that the loader filled in. The
    // C++ library calls many of its own functions through such slots. Until the first call, a slot can lead to the loader,
    // by the address that the file has there.
    [Fact]
    public void The_functions_that_a_module_links_to_itself_are_those_that_the_loader_found()
    {
        const string Library = "libstdc++.so.6";
        const int OneIn = 5; // Each slot is looked up in all of the tables, which takes a while.
        Assert.SkipWhen(OperatingSystem.IsLinux() && !NativeLibrary.TryLoad(Library, out _), $"{Library} is not on this machine.");
        (AddressRange Range, RegionProtection Protection, string Path)[] mapped = [.. Mapped(Library).SelectMany(static m => m)];
        ulong start = mapped.Min(static m => m.Range.Start);
        using NativeModuleSet modules = FromFile(mapped[0].Path, start);
        NativeModule module = modules.Find(start)!;
        int functions = 0;
        byte[] inFile = new byte[8];
        foreach ((AddressRange range, _, _) in mapped.Where(static m => (m.Protection & RegionProtection.Execute) == 0))
        {
            for (ulong slot = range.Start; slot < range.End; slot += 8 * OneIn)
            {
                ulong loaded = (ulong)Marshal.ReadInt64((nint)slot);
                if (ExportTable.FindLinkedElfFunction(module, slot) is { } function && !(module.TryRead(slot, inFile) && start + BitConverter.ToUInt64(inFile) == loaded))
                {
                    Assert.True(function == loaded, $"{mapped[0].Path}+0x{slot - start:x}: the loader wrote 0x{loaded:x}, the tables give 0x{function:x}.");
                    functions++;
                }
            }
        }

        Assert.InRange(functions, 20, int.MaxValue);
    }

    private static IEnumerable<IGrouping<string, (AddressRange Range, RegionProtection Protection, string Path)>> Mapped(params string[] libraries)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture == Architecture.X64, "Reads the modules of this process as the Linux kernel lists them, with pages of 4 KiB.");
        return Maps().Where(m => libraries.Any(l => Path.GetFileName(m.Path).StartsWith(l, StringComparison.Ordinal))).GroupBy(static m => m.Path);
    }

    private static NativeModuleSet FromFile(string path, ulong start)
    {
        var memory = new RangeMemory(new() { [start] = File.ReadAllBytes(path)[..0x1000] });
        return new NativeModuleSet([Assert.IsType<ModuleInfo>(ModuleInfo.TryCreate(memory, start, path, new DataTargetLimits()), exactMatch: false)], memory, _ => LoadedImageFile.Open(path));
    }

    // start-end rwxp offset device inode path
    private static IEnumerable<(AddressRange Range, RegionProtection Protection, string Path)> Maps() =>
        from line in File.ReadLines("/proc/self/maps")
        let fields = line.Split(' ', 6, StringSplitOptions.RemoveEmptyEntries)
        where fields.Length == 6
        let ends = fields[0].Split('-')
        select (
            new AddressRange(ulong.Parse(ends[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture), ulong.Parse(ends[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture)),
            (fields[1][0] == 'r' ? RegionProtection.Read : 0) | (fields[1][1] == 'w' ? RegionProtection.Write : 0) | (fields[1][2] == 'x' ? RegionProtection.Execute : 0),
            fields[5]);
}
