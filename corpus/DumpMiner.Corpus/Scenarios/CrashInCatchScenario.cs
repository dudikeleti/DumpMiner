// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Interop;
using DumpMiner.Corpus.Scenarios.Uploads;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// The process ends inside a catch block, for something other than the exception that the block caught. The thread still
/// holds that exception, which a careless rule takes for the cause.
/// </summary>
internal sealed class CrashInCatchScenario : Scenario
{
    private readonly Action _crash;
    private readonly Func<JsonObject> _facts;
    private readonly bool _native;

    private CrashInCatchScenario(string name, string title, string description, Action crash, Func<JsonObject> facts, bool native)
    {
        Name = name;
        Title = title;
        Description = description;
        _crash = crash;
        _facts = facts;
        _native = native;
    }

    public static CrashInCatchScenario FailFast { get; } = new(
        "fail-fast-in-catch",
        "Process ended by Environment.FailFast in a catch block",
        "The PhotoUpload thread writes the index of the photos and the disk is full. PhotoStore.WriteIndex catches the " +
        "IOException and calls Environment.FailFast with it, since an index written in part would lose uploads. The " +
        "exception was caught: the call ended the process.",
        PhotoStore.WriteIndex,
        static () => new JsonObject
        {
            ["caller"] = "DumpMiner.Corpus.Scenarios.Uploads.PhotoStore.WriteIndex",
            ["message"] = PhotoStore.Lost,
            ["innerExceptionType"] = typeof(IOException).FullName,
        },
        native: false);

    public static CrashInCatchScenario NativeCrash { get; } = new(
        "native-crash-in-catch",
        "Native crash in a P/Invoke call that a catch block makes",
        "The PhotoUpload thread writes a photo and the disk is full. PhotoStore.WritePhoto catches the IOException and " +
        "clears the photo's preview, which was never allocated, so the C runtime's memset writes at address 0: SIGSEGV. " +
        "The exception was caught, and the thread still holds it, but the native crash ended the process.",
        PhotoStore.WritePhoto,
        static () => new JsonObject
        {
            ["caller"] = "DumpMiner.Corpus.Scenarios.Interop.PixelBuffer.Clear",
            ["nativeMethod"] = PixelBuffer.NativeMethod,
            ["signal"] = 11,
            ["faultAddress"] = "0x0",
            ["caughtExceptionType"] = typeof(IOException).FullName,
        },
        native: true);

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override string Problem => "fatal-error";

    public override DumpTrigger Trigger => DumpTrigger.Crash;

    // A macOS core records no crash, so the thread of a native crash cannot be told apart there, and the corpus has not
    // shown that the runtime writes these dumps on macOS.
    public override bool RunsOnMacOS => false;

    // The dumps that the runtime writes on Windows record no crash. Where the thread also holds an exception that it caught,
    // nothing there tells the native crash from a running thread yet.
    public override bool NeedsGlibc => _native;

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new(Problem, [Subject.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>()), Subject.Method(facts["caller"]!.GetValue<string>())])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        using var started = new ManualResetEventSlim();
        var proceed = new ManualResetEventSlim();
        int threadId = 0;
        ScenarioContext.StartThread("PhotoUpload", () =>
        {
            threadId = Environment.CurrentManagedThreadId;
            started.Set();
            proceed.Wait();
            _crash();
        });

        started.Wait();
        JsonObject facts = _facts();
        facts["thread"] = new JsonObject { ["name"] = "PhotoUpload", ["managedThreadId"] = threadId };
        context.ReportFacts(facts);
        proceed.Set();
        Thread.Sleep(Timeout.Infinite);
        return facts;
    }
}
