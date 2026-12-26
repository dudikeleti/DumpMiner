// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>The exception that the runtime keeps for a thread as the last one thrown there.</summary>
internal static class ThrownExceptions
{
    extension(ClrThread thread)
    {
        /// <summary>
        /// The exception; null when the thread has none, or when a damaged dump lost the object, where ClrMD's
        /// <see cref="ClrThread.CurrentException"/> throws.
        /// </summary>
        public ClrException? LastThrown => Read(thread).Exception;

        /// <summary>Whether the runtime keeps an exception for the thread, and the dump lost it.</summary>
        public bool LostItsException => Read(thread).Lost;
    }

    private static (ClrException? Exception, bool Lost) Read(ClrThread thread)
    {
        try
        {
            return (thread.CurrentException, false);
        }
        catch (InvalidOperationException)
        {
            return (null, true);
        }
    }
}
