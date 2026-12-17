// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Catalog;
using DumpMiner.Corpus.Scenarios.Interop;
using DumpMiner.Corpus.Scenarios.Ledger;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>The runtime ends the process without an exception that code threw: a stack overflow, a fail-fast, a native crash.</summary>
internal sealed partial class FatalErrorScenario : Scenario
{
    private const string BreadcrumbsType = "DumpMiner.Corpus.Scenarios.Catalog.Breadcrumbs";

    private const uint OverflowRoomBytes = 64 * 1024;

    private readonly Variant _variant;

    private FatalErrorScenario(string name, string title, string description, Variant variant)
    {
        Name = name;
        Title = title;
        Description = description;
        _variant = variant;
    }

    private enum Variant
    {
        StackOverflow,
        FailFast,
        NativeCrash,
    }

    public static FatalErrorScenario StackOverflow { get; } = new(
        "stack-overflow",
        "Crash on a stack overflow in mutual recursion",
        "The MenuBuilder thread renders the breadcrumb trail of a category that was moved under its own child. " +
        "Breadcrumbs.Trail calls Breadcrumbs.Prefix for the parent, which calls Breadcrumbs.Trail again, around the " +
        "cycle until the thread's stack runs out. The runtime cannot recover from a stack overflow: it writes a crash " +
        "dump and ends the process without running any handler.",
        Variant.StackOverflow);

    public static FatalErrorScenario FailFast { get; } = new(
        "fail-fast",
        "Process ended by Environment.FailFast",
        "The LedgerPoster thread posts a journal batch whose debits and credits differ. LedgerBook.Post calls " +
        "Environment.FailFast with a message that says so and an InvalidDataException, so that no ledger out of " +
        "balance is written. The runtime writes a crash dump and ends the process at once; its own exception for the " +
        "fatal error, an ExecutionEngineException, holds the InvalidDataException as its inner exception.",
        Variant.FailFast);

    public static FatalErrorScenario NativeCrash { get; } = new(
        "native-crash",
        "Native crash in a P/Invoke call",
        "The ImageEncoder thread clears a pixel buffer whose allocation failed. PixelBuffer.Clear passes the null " +
        "pointer to the C runtime's memset through P/Invoke, and memset writes at address 0: an access violation in " +
        "native code (SIGSEGV on Linux). No managed exception is thrown; the runtime writes a crash dump and the process " +
        "ends.",
        Variant.NativeCrash);

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override string Problem => "fatal-error";

    public override DumpTrigger Trigger => DumpTrigger.Crash;

    // A macOS core records no crash, so the thread of a native crash cannot be told apart there, and the corpus has not
    // shown that the runtime writes these dumps on macOS.
    public override bool RunsOnMacOS => false;

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts)
    {
        Subject thread = Subject.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>());
        return _variant switch
        {
            // The .NET 10 runtime on Windows writes the dump of a stack overflow from a handler that the stack walk cannot
            // get past, so the thread can show no managed frame, and the dump then shows the thread but not the methods.
            Variant.StackOverflow when OperatingSystem.IsWindows() => [new(Problem, [thread])],
            Variant.StackOverflow => [new(Problem, [thread, .. facts["recursion"]!.AsArray().Select(m => Subject.Method(m!.GetValue<string>()))])],
            _ => [new(Problem, [thread, Subject.Method(facts["caller"]!.GetValue<string>())])],
        };
    }

    public override JsonObject Arrange(ScenarioContext context)
    {
        using var started = new ManualResetEventSlim();
        var proceed = new ManualResetEventSlim();
        int threadId = 0;
        (string threadName, Action crash, JsonObject facts) = _variant switch
        {
            Variant.StackOverflow => ("MenuBuilder", CycleOfCategories(), new JsonObject
            {
                ["exceptionType"] = typeof(StackOverflowException).FullName,
                ["recursion"] = new JsonArray($"{BreadcrumbsType}.Prefix", $"{BreadcrumbsType}.Trail"),
            }),
            Variant.FailFast => ("LedgerPoster", PostOutOfBalance(out JournalBatch batch), new JsonObject
            {
                ["caller"] = "DumpMiner.Corpus.Scenarios.Ledger.LedgerBook.Post",
                ["message"] = LedgerBook.OutOfBalance(batch),
                ["innerExceptionType"] = typeof(InvalidDataException).FullName,
            }),
            _ => ("ImageEncoder", static () => PixelBuffer.Clear(nint.Zero, 4096), new JsonObject
            {
                ["caller"] = "DumpMiner.Corpus.Scenarios.Interop.PixelBuffer.Clear",
                ["nativeMethod"] = PixelBuffer.NativeMethod,
                // SIGSEGV on Linux; an access violation on Windows.
                ["signal"] = OperatingSystem.IsWindows() ? null : 11,
                ["exceptionCode"] = OperatingSystem.IsWindows() ? "0xc0000005" : null,
                // memset writes the null pointer it was given first, in the C library, whose signal frame a Linux core keeps.
                ["faultAddress"] = "0x0",
                ["faultModule"] = OperatingSystem.IsLinux() ? "libc.so.6" : null,
            }),
        };

        ScenarioContext.StartThread(threadName, () =>
        {
            threadId = Environment.CurrentManagedThreadId;
            if (_variant == Variant.StackOverflow)
            {
                KeepRoomForTheOverflow();
            }

            started.Set();
            proceed.Wait();
            crash();
        });

        started.Wait();
        facts["thread"] = new JsonObject { ["name"] = threadName, ["managedThreadId"] = threadId };
        context.ReportFacts(facts);
        proceed.Set();
        Thread.Sleep(Timeout.Infinite);
        return facts;
    }

    private static Action CycleOfCategories()
    {
        var outdoor = new Category("Outdoor");
        var camping = new Category("Camping") { Parent = outdoor };
        var tents = new Category("Tents") { Parent = camping };

        // Outdoor was moved under Camping, its own child.
        outdoor.Parent = camping;
        return () => Breadcrumbs.Trail(tents);
    }

    // Windows runs the handler of a stack overflow on what is left of the thread's stack, after writing the exception's
    // record there, and that record grows with the processor's register state. The runtime asks Windows to keep room for
    // its handler on its first thread only, so without this the overflow can end the process with an access violation
    // before the runtime writes the dump.
    private static void KeepRoomForTheOverflow()
    {
        uint bytes = OverflowRoomBytes;
        if (OperatingSystem.IsWindows() && !SetThreadStackGuarantee(ref bytes))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetThreadStackGuarantee(ref uint stackSizeInBytes);

    private static Action PostOutOfBalance(out JournalBatch batch)
    {
        var posted = new JournalBatch("B-1042", Debits: 1200.00m, Credits: 1150.00m);
        batch = posted;
        return () => LedgerBook.Post(posted);
    }
}
