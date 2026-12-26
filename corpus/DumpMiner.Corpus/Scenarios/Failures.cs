// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace DumpMiner.Corpus.Scenarios.Failures;

/// <summary>What went wrong so far, kept for a status page.</summary>
internal static class FailureLog
{
    public static readonly List<Exception> Kept = [];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Try(Action work)
    {
        try
        {
            work();
        }
        catch (Exception e)
        {
            Kept.Add(e);
        }
    }
}

/// <summary>Asks another service, and hands on what went wrong there as if it had happened here.</summary>
internal static class Relay
{
    /// <summary>The stack that a service in another language sends with its answer.</summary>
    public const string RemoteStack = "at com.acme.billing.Ledger.post(Ledger.java:42)\n\tat com.acme.billing.Service.answer(Service.java:17)";

    /// <summary>Throws the exception of the call again, with the stack it had.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Forward()
    {
        try
        {
            Send();
        }
        catch (TimeoutException e)
        {
            ExceptionDispatchInfo.Capture(e).Throw();
        }
    }

#if !NETFRAMEWORK
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Receive() => throw ExceptionDispatchInfo.SetRemoteStackTrace(new IOException("The ledger is closed."), RemoteStack);
#endif

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Send() => throw new TimeoutException("The service did not answer.");
}
