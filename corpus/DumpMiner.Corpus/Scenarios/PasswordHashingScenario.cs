// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.SignIns;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Threads that compute in a library: one written in .NET, and the operating system's, through .NET.</summary>
internal sealed class PasswordHashingScenario : Scenario
{
    private const int SignIns = 3;
    private const int Archives = 2;

    public override string Name => "password-hashing";

    public override string Title => "Requests that each compute a slow hash in a library";

    public override string Description =>
        "Three requests run SignInCheck.Verify, which has the library KeyStretch hash the password with far too many rounds, " +
        "and two threads run ArchiveKeys.Derive, which derives a key with Rfc2898DeriveBytes.Pbkdf2, whose rounds run in " +
        "native code. None waits for anything, so the process burns five processors. The method to look at is the one that " +
        "calls the library.";

    public override string Problem => "high-cpu";

    public override JsonObject Arrange(ScenarioContext context)
    {
        // The pool starts a thread for each request at once.
        ThreadPool.GetMinThreads(out int workers, out int completionPorts);
        ThreadPool.SetMinThreads(Math.Max(workers, SignIns + 1), completionPorts);
        var check = new SignInCheck();
        var signIns = new int[SignIns];
        for (int i = 0; i < SignIns; i++)
        {
            int request = i;
            Task.Run(() =>
            {
                signIns[request] = Environment.CurrentManagedThreadId;
                check.Verify($"correct horse battery staple {request}");
            });
        }

        var archives = new int[Archives];
        for (int i = 0; i < Archives; i++)
        {
            int archive = i;
            ScenarioContext.StartThread($"Archive-{archive + 1}", () =>
            {
                archives[archive] = Environment.CurrentManagedThreadId;
                ArchiveKeys.Derive($"archive {archive}", [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16]);
            });
        }

        ScenarioContext.WaitUntil(() => check.Checking == SignIns && ArchiveKeys.Deriving == Archives, "every hash is under way");
        Thread.Sleep(500);
        return new JsonObject
        {
            ["groups"] = new JsonArray(
                new JsonObject
                {
                    ["method"] = $"{KeyStretchLibrary.TypeName}.{KeyStretchLibrary.MethodName}",
                    ["caller"] = "DumpMiner.Corpus.Scenarios.SignIns.SignInCheck.Verify",
                    ["threads"] = new JsonArray([.. signIns.Select(static t => (JsonNode)t)]),
                },
                new JsonObject
                {
                    ["method"] = "DumpMiner.Corpus.Scenarios.SignIns.ArchiveKeys.Derive",
                    ["threads"] = new JsonArray([.. archives.Select(static t => (JsonNode)t)]),
                }),
        };
    }

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [.. facts["groups"]!.AsArray().Select(group => new ExpectedFinding(
            Problem,
            [.. new[] { group!["method"], group["caller"] }.OfType<JsonNode>().Select(static m => Subject.Method(m.GetValue<string>()))]))];
}
