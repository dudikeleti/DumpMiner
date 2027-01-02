// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>The exception that the runtime keeps for a thread as the last one thrown there, and the ones that it holds.</summary>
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

    extension(ClrException exception)
    {
        /// <summary>The inner exception; null when there is none, or when a damaged dump lost the object, where ClrMD's <see cref="ClrException.Inner"/> throws.</summary>
        public ClrException? Held => Read(() => exception.Inner).Exception;

        /// <summary>Whether the exception has an inner one, and a damaged dump lost the object.</summary>
        public bool LostItsCause => Read(() => exception.Inner).Lost;
    }

    private static (ClrException? Exception, bool Lost) Read(ClrThread thread) => Read(() => thread.CurrentException);

    private static (ClrException? Exception, bool Lost) Read(Func<ClrException?> read)
    {
        try
        {
            return (read(), false);
        }
        catch (InvalidOperationException)
        {
            return (null, true);
        }
    }
}
