// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>A process that ends on the exception of one of its threads.</summary>
internal static class ThreadCrash
{
    /// <summary>Reports the facts with the thread in them, and lets the thread crash.</summary>
    public static JsonObject On(ScenarioContext context, string threadName, Action crash, JsonObject facts)
    {
        var proceed = new ManualResetEventSlim();
        Thread thread = ScenarioContext.StartThread(threadName, () =>
        {
            proceed.Wait();
            crash();
        });
        facts["thread"] = new JsonObject { ["name"] = threadName, ["managedThreadId"] = thread.ManagedThreadId };
        context.ReportFacts(facts);
        proceed.Set();
        Thread.Sleep(Timeout.Infinite);
        GC.KeepAlive(crash);
        return facts;
    }

    /// <summary>What the finding is about: the exception that ended the process, and the one that caused it.</summary>
    public static ExpectedFinding Expected(string problem, JsonObject facts) =>
        new(problem, [.. ThreadAndType(facts), Method(facts), .. facts["cause"] is { } cause ? [Subject.Type(cause["exceptionType"]!.GetValue<string>())] : Array.Empty<Subject>()]);

    public static ExpectedFinding Tolerated(JsonObject facts) => new("exception-in-flight", ThreadAndType(facts));

    public static Subject Method(JsonObject thrown) => Subject.Method(thrown["throwingMethod"]!.GetValue<string>());

    private static Subject[] ThreadAndType(JsonObject facts) =>
        [Subject.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>()), Subject.Type(facts["exceptionType"]!.GetValue<string>())];
}
