// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

internal static class ClrRuntimeExtensions
{
    extension(ClrRuntime runtime)
    {
        /// <summary>Gets the runtime's own library; null when the dump lacks its record, where ClrMD's property gives null too, though it says otherwise.</summary>
        public ClrModule? CoreLibrary => runtime.BaseClassLibrary;

        /// <summary>Gets what the runtime says of its thread pool; null when the dump does not have it. ClrMD fails on a dump that lacks the record of the runtime's own library.</summary>
        public ClrThreadPool? KnownThreadPool => runtime.CoreLibrary is null ? null : runtime.ThreadPool;
    }
}
