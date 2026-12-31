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

        /// <summary>Gets what the runtime says of its thread pool; null when the dump does not have it. ClrMD fails on a dump that lacks the record of the runtime's own library, or of a type that the counters have.</summary>
        public ClrThreadPool? KnownThreadPool
        {
            get
            {
                try
                {
                    return runtime.CoreLibrary is null ? null : runtime.ThreadPool;
                }
                catch (ArgumentException)
                {
                    return null;
                }
            }
        }
    }

    extension(ClrThreadPool pool)
    {
        /// <summary>Gets the log of the changes that the pool made to its number of threads, oldest first; empty when a damaged dump lost it, where ClrMD fails.</summary>
        public IReadOnlyList<HillClimbingLogEntry> KnownHillClimbingLog
        {
            get
            {
                try
                {
                    return [.. pool.EnumerateHillClimbingLog()];
                }
                catch (Exception e) when (e is InvalidOperationException or ArgumentException)
                {
                    return [];
                }
            }
        }
    }
}
