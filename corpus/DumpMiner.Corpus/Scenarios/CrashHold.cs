// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Runs code that crashes on a thread of its own, and holds the exception for as long as the process lives: in a filter
/// that never answers, where nothing has caught it and the crashing stack is still below, as in a crash dump.
/// </summary>
internal static class CrashHold
{
    // A dump holds each stack whole: the default 8 MB each would make a dump of many crashes the size of all the others.
    private const int StackSize = 512 << 10;

    /// <summary>Returns once the exception is held, with the thread that holds it.</summary>
    /// <param name="name">Name of the thread.</param>
    /// <param name="run">The code that crashes.</param>
    /// <param name="atThrow">
    /// Full name of the exception's type, to hold it where it is thrown instead; null to hold it where nothing catches it.
    /// </param>
    /// <param name="afterThrow">Runs before the exception is held.</param>
    public static (int ManagedThreadId, Exception Exception) Run(string name, Action run, string? atThrow = null, Action? afterThrow = null)
    {
        var never = new ManualResetEventSlim();
        Exception? held = null;
        int threadId = 0;
        bool Wait(Exception exception)
        {
            afterThrow?.Invoke();
            threadId = Environment.CurrentManagedThreadId;
            Volatile.Write(ref held, exception);
            never.Wait();
            return false;
        }

        // The context of the thread flows to the pool's threads that go on with its async methods.
        AsyncLocal<bool> running = new();
        if (atThrow is not null)
        {
            AppDomain.CurrentDomain.FirstChanceException += (_, thrown) =>
            {
                if (running.Value && thrown.Exception.GetType().FullName == atThrow)
                {
                    Wait(thrown.Exception);
                }
            };
        }

        ScenarioContext.StartThread(name, () =>
        {
            running.Value = true;
            try
            {
                run();
            }
            catch (Exception exception) when (Wait(exception))
            {
            }
        }, StackSize);
        ScenarioContext.WaitUntil(() => Volatile.Read(ref held) is not null, $"{name} crashes");
        return (threadId, held!);
    }
}
