// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;

namespace DumpMiner.Dumps;

internal static class DumpOSExtensions
{
    extension(DumpOS os)
    {
        /// <summary>Gets the operating system this process runs on.</summary>
        public static DumpOS Current =>
            OperatingSystem.IsWindows() ? DumpOS.Windows : OperatingSystem.IsMacOS() ? DumpOS.MacOS : DumpOS.Linux;

        /// <summary>Gets the ClrMD platform of the operating system.</summary>
        public OSPlatform Platform => os switch
        {
            DumpOS.Windows => OSPlatform.Windows,
            DumpOS.MacOS => OSPlatform.OSX,
            _ => OSPlatform.Linux,
        };

        /// <summary>Gets the format of the operating system's native libraries.</summary>
        public ModuleFormat NativeModuleFormat => os switch
        {
            DumpOS.Windows => ModuleFormat.PE,
            DumpOS.MacOS => ModuleFormat.MachO,
            _ => ModuleFormat.Elf,
        };

        /// <summary>Returns the operating system of a ClrMD platform.</summary>
        public static DumpOS From(OSPlatform platform) =>
            platform == OSPlatform.Windows ? DumpOS.Windows
            : platform == OSPlatform.OSX ? DumpOS.MacOS
            : DumpOS.Linux;
    }
}
