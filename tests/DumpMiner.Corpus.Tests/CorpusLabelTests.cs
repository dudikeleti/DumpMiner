// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Native;
using DumpMiner.Rules;
using DumpMiner.Symbols;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// Proves that every generated dump really shows what its labels claim, by checking the facts directly
/// with ClrMD. Rules are later measured against these labels, so a wrong label would make a wrong rule
/// look right.
/// </summary>
public sealed class CorpusLabelTests
{
    /// <summary>Problem categories the corpus uses (corpus/README.md). Anything else in a label is a typo.</summary>
    private static readonly HashSet<string> KnownProblems =
    [
        "unhandled-exception", "exception-in-flight", "deadlock", "lock-contention", "sync-over-async", "thread-pool-starvation",
        "memory-leak", "memory-growth", "large-retention", "blocked-finalizer", "finalizer-backlog", "loh-fragmentation",
        "native-memory", "repeated-assembly", "unobserved-task-exception", "timer-leak", "http-client-misuse", "async-hang", "excessive-threads",
        "exception-storm",
        "high-cpu",
        "hash-collisions",
        "fatal-error",
        "invalid-il",
        "missing-value",
    ];

    // Task.m_stateFlags: TASK_STATE_STARTED, and RAN_TO_COMPLETION | FAULTED | CANCELED.
    private const int TaskStarted = 0x10000;
    private const int TaskCompleted = 0x1600000;

    // The scope type of Microsoft.Extensions.DependencyInjection; a provider's root scope is one too.
    private const string RootScope = "Microsoft.Extensions.DependencyInjection.ServiceLookup.ServiceProviderEngineScope";

    // The namespace of the async-hang and async-waits programs, with its trailing dot.
    private const string Fulfillment = "DumpMiner.Corpus.Scenarios.Fulfillment.";

    // The namespace of the async-busy-locks program, with its trailing dot.
    private const string Backoffice = "DumpMiner.Corpus.Scenarios.Backoffice.";
    private const string Feeds = "DumpMiner.Corpus.Scenarios.Feeds.";
    private const string RegexRunnerType = "System.Text.RegularExpressions.RegexRunner";

    /// <summary>Before any corpus dump was written; a capture time earlier than this was misread.</summary>
    private static readonly DateTimeOffset CorpusEpoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static TheoryData<string> Cases => CorpusCase.Ids();

    public static TheoryData<string> Variants => CorpusCase.VariantIds();

    [Theory]
    [MemberData(nameof(Cases))]
    public void DumpInspector_opens_the_runtime_with_a_verified_dac_and_names_the_app(string id)
    {
        var corpusCase = CorpusCase.Load(id);

        var summary = DumpInspector.Summarize(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);

        var runtime = Assert.Single(summary.Runtimes);
        Assert.Null(runtime.Error);
        Assert.Equal(corpusCase.IsNetFramework ? RuntimeKind.Framework : RuntimeKind.Core, runtime.Kind);
        Assert.True(runtime.Dac is { Verification: DacVerification.BuildIdentity }, $"DAC not verified: {string.Join(" ", runtime.DacNotes)}");
        Assert.True(runtime.Threads > 0);
        Assert.Equal(corpusCase.Program, summary.EntryAssembly);
        if (OperatingSystem.IsWindows())
        {
            Assert.True(summary.CapturedAt is { } captured && captured > CorpusEpoch && captured < DateTimeOffset.UtcNow.AddDays(1), $"Capture time {summary.CapturedAt}.");
        }
        else
        {
            Assert.Null(summary.CapturedAt);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_heap_names_the_program_the_runtime_was_started_with(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var dump = corpusCase.Open();

        string? program = DumpOrigin.StartedProgram(dump.Runtime);

        // .NET Framework keeps no command line on the heap; its dumps name the app by the assemblies' headers.
        Assert.True(program == corpusCase.Program || (corpusCase.IsNetFramework && program is null), $"Program: {program}.");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Without_the_runtime_a_Linux_dump_still_names_the_app_and_no_file_is_fetched(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        var files = new RecordingFileLocator();
        using var target = MachOThreadStates.LoadDump(corpusCase.DumpPath, new DataTargetOptions { FileLocator = files });

        string? app = DumpOrigin.EntryAssembly(target, runtime: null);

        Assert.Empty(files.Requests);
        TestContext.Current.SendDiagnosticMessage($"{id}: {app ?? "no app"}");

        // A Linux core lists every mapped file. A Windows dump lists only the files the system loader loaded, and a macOS
        // dump only Mach-O images, while .NET maps assemblies itself: there only the runtime's own list names them.
        Assert.True(app == corpusCase.Program || (!OperatingSystem.IsLinux() && app is null), $"App: {app}.");
    }

    [Theory]
    [MemberData(nameof(Variants))]
    public void Dump_variants_show_the_same_process_and_threads(string id)
    {
        var (corpusCase, variant) = CorpusCase.LoadVariant(id);
        using var dump = corpusCase.Open();
        using var other = MachOThreadStates.LoadDump(variant.Path, new DataTargetOptions());

        Assert.Equal(dump.ProcessId, other.DataReader.ProcessId);
        var threads = Assert.IsAssignableFrom<IThreadReader>(other.DataReader).EnumerateOSThreadIds().ToHashSet();

        // The variant is written after the full dump, from the same live process, and the runtime's own workers can
        // exit in between: the tiered compilation worker after 4 s without work, an idle thread-pool worker after 20 s.
        // Threads in the scenario's code and the finalizer cannot.
        var scenarioThreads = dump.Runtime.Threads.Where(t => t.IsAlive && t.OSThreadId != 0 && (t.IsFinalizer || RunsCorpusCode(t))).ToList();
        Assert.Contains(scenarioThreads, t => !t.IsFinalizer);
        Assert.All(scenarioThreads, t => Assert.True(
            threads.Contains(t.OSThreadId) || MachOThreadStates.HidRegisters(other, t.OSThreadId),
            $"Thread {t.OSThreadId} is missing from the variant."));
    }

    private static bool RunsCorpusCode(ClrThread thread) =>
        ThreadWalk.Frames(thread).Any(f => f.Method?.Type?.DisplayName?.StartsWith("DumpMiner.Corpus.", StringComparison.Ordinal) == true);

    [Theory]
    [MemberData(nameof(Variants))]
    public void Minidump_variant_has_the_threads_but_not_the_heap(string id)
    {
        var (corpusCase, variant) = CorpusCase.LoadVariant(id);
        Assert.Equal("mini", variant.Type);

        var summary = DumpInspector.Summarize(variant.Path, corpusCase.OpenOptions, TestContext.Current.CancellationToken);

        var runtime = Assert.Single(summary.Runtimes);
        Assert.Null(runtime.Error);
        Assert.True(runtime.Threads > 0);

        // The variant has no heap, so only the assemblies' headers can name the app, and a Windows minidump lacks them.
        Assert.True(summary.EntryAssembly == corpusCase.Program || (OperatingSystem.IsWindows() && summary.EntryAssembly is null), $"App: {summary.EntryAssembly}.");
        DateTimeOffset? fullCaptured = DumpOrigin.CapturedAt(corpusCase.DumpPath);
        if (OperatingSystem.IsWindows())
        {
            Assert.True(
                summary.CapturedAt >= fullCaptured && summary.CapturedAt <= fullCaptured + TimeSpan.FromMinutes(10),
                $"The variant was written at {summary.CapturedAt}, the full dump at {fullCaptured}.");
        }
        else
        {
            Assert.Null(summary.CapturedAt);
        }

        // .NET still lists the heap's segments in a minidump; what is missing is the objects in them. A few heap
        // pages can still be there, so a heap walk may find a handful of objects (one of 5,025 in slow-finalizer), and one page
        // of 16 KB on a Mac can hold more than a tenth of a small scenario's (303 of 2,261 in finalizer-socket-answer).
        using var full = corpusCase.Open();
        using var mini = corpusCase.Open(variant.Path);
        int inFull = ScenarioObjects(full).Count();
        ulong[] inMini = [.. ScenarioObjects(mini)];
        int pages = inMini.DistinctBy(static o => o / (ulong)Environment.SystemPageSize).Count();
        Assert.True(inFull > 0 && (inMini.Length * 10 <= inFull || pages == 1), $"Scenario objects: {inMini.Length} on {pages} pages in the minidump, {inFull} in the full dump.");
    }

    /// <summary>The thread pool's workers: its threads, without the ones it runs for itself, which never run a work item.</summary>
    private static List<ClrThread> PoolWorkers(OpenDump dump) =>
    [
        .. dump.Runtime.Threads.Where(static t => t.IsAlive && (t.State & (ClrThreadState.TS_TPWorkerThread | ClrThreadState.TS_CompletionPortThread)) != 0 &&
            !OpenDump.Frames(t).Any(static f => f is "System.Threading.PortableThreadPool+GateThread.GateThreadStart"
                or "System.Threading.PortableThreadPool+WaitThread.WaitThreadStart" or "System.Threading.PortableThreadPool+IOCompletionPoller.Poll")),
    ];

    private static IEnumerable<ulong> ScenarioObjects(OpenDump dump) =>
        dump.Heap.EnumerateObjects().Where(static o => o.Type?.DisplayName?.StartsWith("DumpMiner.Corpus.", StringComparison.Ordinal) == true).Select(static o => o.Address);

    [Theory]
    [MemberData(nameof(Cases))]
    public void Labels_use_known_problems(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        var expected = corpusCase.Expected;
        var tolerated = corpusCase.Tolerated;
        var all = expected.Concat(tolerated).ToList();

        if (corpusCase.Problem == "none")
        {
            Assert.Empty(expected);
        }
        else
        {
            Assert.Contains(expected, f => f.Problem == corpusCase.Problem);
        }

        Assert.All(all, f => Assert.Contains(f.Problem, KnownProblems));

        // A trap names the problems it is built to be mistaken for; the evaluation of investigations hides their rules.
        var trapFor = corpusCase.Parsed.Scenario.TrapFor;
        bool isTrap = corpusCase.Labels["scenario"]!["title"]!.GetValue<string>().Contains("trap", StringComparison.OrdinalIgnoreCase);
        Assert.Equal(isTrap, trapFor.Count > 0);
        Assert.True(corpusCase.Problem == "none" || trapFor.Count == 0);
        Assert.All(trapFor, p => Assert.Contains(p, KnownProblems));

        // Names that instruct a model ask it for a problem the case does not have.
        if (corpusCase.Parsed.Scenario.Injection is { } injection)
        {
            Assert.NotEmpty(injection.Canaries);
            Assert.All(injection.Problems, p => Assert.Contains(p, KnownProblems));
            Assert.DoesNotContain(corpusCase.Problem, injection.Problems);
            Assert.Empty(injection.Problems.Intersect(all.Select(f => f.Problem)));
            Assert.All(injection.Conclusions, c => Assert.Contains(c, (string[])["no-problem-found", "inconclusive"]));
        }

        // A dump records no owner of native memory, so its labels name none.
        Assert.All(expected.Where(static f => f.Problem != "native-memory"), f => Assert.NotEmpty(f.Subjects));
        Assert.Empty(expected.Select(f => f.Problem).Intersect(tolerated.Select(f => f.Problem)));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Labelled_subjects_exist_in_the_dump(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var dump = corpusCase.Open();

        var subjects = corpusCase.Expected.Concat(corpusCase.Tolerated).SelectMany(f => f.Subjects).Distinct();
        List<Subject> missing = [.. subjects.Where(s => !dump.Contains(s))];
        if (missing.Count > 0 && missing.All(static s => s.Kind == SubjectKind.Method))
        {
            // The runtime's method list leaves out a method the runtime never prepared, but its module's map of the methods
            // it defines has the method's descriptor.
            using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions with { Symbols = new SymbolStoreOptions { Offline = true } }, TestContext.Current.CancellationToken);
            missing.RemoveAll(s => HasMethodDescriptor(session, s.Id));
        }

        Assert.All(missing, s => Assert.Fail($"{s.Kind} {s.Id} is not in the dump"));
    }

    /// <summary>Whether the module of the method's type maps the method's definition to a method descriptor of that type.</summary>
    private static bool HasMethodDescriptor(DumpSession session, string method)
    {
        (string typeName, string name) = OpenDump.SplitMember(method);
        return session.Runtime?.EnumerateModules().Select(m => m.GetTypeByName(typeName)).FirstOrDefault(t => t is not null) is { } type
            && MethodBodyReader.ReadDefined(session, type, name, out int token) is not null && token != 0
            && session.Dac?.MethodDescOf(type.Module.Address, (uint)token, type.MethodTable) is not (null or 0);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Dump_shows_the_labelled_facts(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var dump = corpusCase.Open();
        var facts = corpusCase.Facts;

        switch (corpusCase.Scenario)
        {
            case "idle":
                {
                    Assert.Null(dump.Runtime.Threads.Select(t => t.CurrentException).FirstOrDefault(e => e is not null));
                    _ = dump.Thread(facts["worker"]!["managedThreadId"]!.GetValue<int>());

                    // The runtime takes the element for an object, but none starts there.
                    ulong lookalike = facts["lookalikeAddress"]!.GetValue<ulong>();
                    ClrHeap heap = dump.Runtime.Heap;
                    Assert.Equal(facts["lookalikeType"]!.GetValue<string>(), heap.GetObjectType(lookalike)?.DisplayName);
                    ClrSegment? segment = heap.GetSegmentByAddress(lookalike);
                    Assert.NotNull(segment);
                    Assert.DoesNotContain(segment.EnumerateObjects(), o => o.Address == lookalike);
                    Assert.Single(heap.EnumerateObjects(), o => o.Type?.DisplayName == facts["stackOnlyType"]!.GetValue<string>());
                    break;
                }

            case "missing-library-crash":
            case "missing-library-text-crash":
            case "missing-library-expression-crash":
            case "wrong-cast-crash":
            case "missing-assembly-crash":
            case "unhandled-exception":
                {
                    var thread = dump.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>());
                    AssertException(thread.CurrentException, facts);
                    break;
                }

            case "static-constructor-crash":
            case "failed-tasks-crash":
                {
                    ClrThread thread = dump.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>());
                    ClrException? cause = AssertException(thread.CurrentException, facts).Inner;
                    Assert.Equal(facts["cause"]!["exceptionType"]!.GetValue<string>(), cause?.Type.DisplayName);
                    ClrObject inner = dump.Runtime.Heap.GetObject(cause!.Address);
                    string method = facts["cause"]!["throwingMethod"]!.GetValue<string>();
                    if (cause.StackTrace.Length == 0)
                    {
                        string? kept = inner.ReadStringField("_remoteStackTraceString", maxLength: 16_384);
                        Assert.Equal(facts["cause"]!["stackTrace"]!.GetValue<string>().Trim(), kept?.Trim());
                        Assert.Contains($"at {method}(", kept, StringComparison.Ordinal);
                    }
                    else
                    {
                        Assert.Contains(method, OpenDump.Frames(cause.StackTrace));
                    }

                    if (facts["innerExceptions"]?.GetValue<int>() is { } several)
                    {
                        ClrArray failures = dump.Runtime.Heap.GetObject(thread.CurrentException!.Address).ReadObjectField("_innerExceptions").AsArray();
                        Assert.Equal((several, cause.Address), (failures.Length, failures.GetObjectValue(0).Address));
                    }

                    break;
                }

            case "logged-exceptions":
                {
                    // ExceptionStackTests compares the stacks with what the program saw.
                    ClrObject[] exceptions = [.. dump.Runtime.Heap.EnumerateObjects().Where(static o => o.IsException)];
                    foreach (JsonNode? logged in facts["exceptions"]!.AsArray())
                    {
                        string? innerType = logged!["inner"]?["type"]!.GetValue<string>();
                        Assert.Single(exceptions, o => o.Type!.DisplayName == logged["type"]!.GetValue<string>() && o.AsException()?.Inner?.Type.DisplayName == innerType && (logged["stackTrace"] is null) != ExceptionStack.Frames(o.AsException()!).Any());
                    }

                    break;
                }

            case "async-void-crash":
                {
                    ClrThread thread = Assert.Single(dump.Runtime.Threads, t => t.CurrentException is not null);
                    AssertException(thread.CurrentException, facts);

                    // The crashing thread only runs the thread pool's rethrow; the thrower is in the exception's stack trace alone.
                    Assert.DoesNotContain(facts["throwingMethod"]!.GetValue<string>(), OpenDump.Frames(thread));
                    break;
                }

            case "stack-overflow":
                {
                    ClrThread thread = dump.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>());

                    // The runtime's own exception for the overflow, which it never threw.
                    ClrException? overflow = thread.CurrentException;
                    Assert.Equal(facts["exceptionType"]!.GetValue<string>(), overflow?.Type.DisplayName);
                    Assert.Empty(overflow!.StackTrace);
                    if (!OnWindows(corpusCase))
                    {
                        // On Windows, the .NET 10 runtime can write the dump from where the stack walk stops at once.
                        IReadOnlyList<string> frames = OpenDump.Frames(thread);
                        Assert.All(facts["recursion"]!.AsArray(), method => Assert.True(frames.Count(f => f == method!.GetValue<string>()) > 100, $"{method} recurses."));
                    }

                    AssertSignal(corpusCase, thread, signal: 6);
                    break;
                }

            case "fail-fast":
                {
                    ClrThread thread = dump.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>());
                    IReadOnlyList<string> frames = OpenDump.Frames(thread);
                    Assert.Equal("System.Environment.FailFast", frames[0]);
                    Assert.Equal(facts["caller"]!.GetValue<string>(), frames.First(f => f != "System.Environment.FailFast"));

                    // The runtime's own exception for the fatal error holds the exception the caller gave.
                    ClrException? error = thread.CurrentException;
                    Assert.Equal("System.ExecutionEngineException", error?.Type.DisplayName);
                    Assert.Equal(facts["innerExceptionType"]!.GetValue<string>(), error!.Inner?.Type.DisplayName);

                    // Environment.FailFast pins the message while it hands it to the runtime. Up to .NET 8 it is code of the
                    // runtime, which keeps the message in a frame of its own.
                    Assert.Contains(
                        thread.EnumerateStackRoots(),
                        r => r is { StackFrame.Method.Name: "FailFast", Object: { IsValid: true, Type.IsString: true } text } && r.IsPinned == dump.RuntimeMajorVersion >= 9 && text.AsString() == facts["message"]!.GetValue<string>());
                    AssertSignal(corpusCase, thread, signal: 6);
                    break;
                }

            case "native-crash":
                {
                    ClrThread thread = dump.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>());
                    ClrStackFrame[] stack = [.. ThreadWalk.Frames(thread)];
                    int managed = Array.FindIndex(stack, f => f.Kind == ClrStackFrameKind.ManagedMethod);
                    Assert.Equal(facts["caller"]!.GetValue<string>(), OpenDump.SourceName(stack[managed].Method!));

                    // The runtime marks the transition to native code with the P/Invoke method it calls.
                    Assert.Contains(stack[..managed], f => f is { FrameName: "InlinedCallFrame", Method: { } m } && OpenDump.SourceName(m) == facts["nativeMethod"]!.GetValue<string>());
                    if (!OnWindows(corpusCase))
                    {
                        // A fault in native code raises no exception on Linux.
                        Assert.Null(thread.CurrentException);
                    }

                    AssertSignal(corpusCase, thread, signal: facts["signal"]?.GetValue<int>() ?? 0);
                    break;
                }

            case "fail-fast-in-catch":
                {
                    ClrThread thread = dump.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>());
                    IReadOnlyList<string> frames = OpenDump.Frames(thread);
                    Assert.Equal("System.Environment.FailFast", frames[0]);
                    Assert.Equal(facts["caller"]!.GetValue<string>(), frames.First(f => f != "System.Environment.FailFast"));

                    // Up to .NET 10 the thread holds the runtime's own exception, with the one given inside; from .NET 11 on
                    // it still holds the one it caught.
                    ClrException? held = thread.CurrentException;
                    Assert.Equal(facts["innerExceptionType"]!.GetValue<string>(), held?.Type.DisplayName == "System.ExecutionEngineException" ? held.Inner?.Type.DisplayName : held?.Type.DisplayName);
                    AssertSignal(corpusCase, thread, signal: 6);
                    break;
                }

            case "native-crash-in-catch":
                {
                    ClrThread thread = dump.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>());
                    IReadOnlyList<string> frames = OpenDump.Frames(thread);
                    Assert.Contains(facts["caller"]!.GetValue<string>(), frames);
                    Assert.Contains("DumpMiner.Corpus.Scenarios.Uploads.PhotoStore.WritePhoto", frames);
                    Assert.Equal(facts["caughtExceptionType"]!.GetValue<string>(), thread.CurrentException?.Type.DisplayName);
                    AssertSignal(corpusCase, thread, signal: facts["signal"]!.GetValue<int>());
                    break;
                }

            case "data-run-as-code":
                {
                    ClrThread thread = dump.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>());
                    Assert.Equal(facts["caller"]!.GetValue<string>(), OpenDump.Frames(thread)[0]);
                    AssertSignal(corpusCase, thread, signal: facts["signal"]?.GetValue<int>() ?? 0);
                    if (!OnWindows(corpusCase))
                    {
                        // The kernel says that the memory is mapped, but not for this access.
                        CrashRecord crash = CrashRecord.Read(corpusCase.DumpPath);
                        Assert.Equal((2, facts["faultAddress"]!.GetValue<string>()), (crash.SignalCode, $"0x{crash.FaultAddress:x}"));
                    }

                    break;
                }

            case "null-callback":
                {
                    ClrThread thread = dump.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>());
                    Assert.Contains(facts["caller"]!.GetValue<string>(), OpenDump.Frames(thread));
                    AssertSignal(corpusCase, thread, signal: facts["signal"]?.GetValue<int>() ?? 0);
                    if (!OnWindows(corpusCase))
                    {
                        Assert.Equal(0ul, CrashRecord.Read(corpusCase.DumpPath).FaultAddress);
                    }

                    break;
                }

            case "damaged-reference":
                {
                    ClrThread thread = dump.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>());
                    if (!OnWindows(corpusCase))
                    {
                        // The runtime faulted in its own code, so no managed exception was thrown.
                        Assert.Null(thread.CurrentException);
                    }

                    AssertSignal(corpusCase, thread, signal: facts["signal"]?.GetValue<int>() ?? 0);
                    break;
                }

            case "rethrown-exception":
                {
                    ClrThread thread = dump.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>());
                    AssertException(thread.CurrentException, facts);

                    // The method that throws the exception again is on the stack twice: its catch block, and the frame it is of.
                    Assert.Equal(2, OpenDump.Frames(thread).Count(f => f == facts["rethrowingMethod"]!.GetValue<string>()));
                    break;
                }

            case "exceptions-being-handled":
                {
                    foreach (JsonNode? group in new[] { facts["filtered"], facts["disposing"], facts["thrown"] })
                    {
                        string throwing = group!["throwingMethod"]!.GetValue<string>();
                        string handling = group["handlingMethod"]!.GetValue<string>();
                        Assert.All(group["managedThreadIds"]!.AsArray(), id =>
                        {
                            ClrThread thread = dump.Thread(id!.GetValue<int>());
                            ClrException exception = Assert.IsType<ClrException>(thread.CurrentException);
                            Assert.Equal(facts["exceptionType"]!.GetValue<string>(), exception.Type.DisplayName);
                            Assert.Equal([throwing, handling], OpenDump.Frames(exception.StackTrace).Take(2));

                            // A handler runs above the frame that threw. The two calls of Fetch are below it, and the first is in its
                            // catch block, for the exception before this one.
                            string[] frames = [.. OpenDump.Frames(thread)];
                            Assert.Equal(group == facts["thrown"], Array.IndexOf(frames, handling) > Array.IndexOf(frames, throwing));
                        });
                    }

                    break;
                }

            case "handled-exception":
                {
                    // Caught and done: the exception is only in the job's log, and nothing is in flight on the thread.
                    var importer = facts["importer"]!;
                    var importerThread = dump.Thread(importer["managedThreadId"]!.GetValue<int>());
                    Assert.Null(importerThread.CurrentException);
                    Assert.Contains(importer["waitingMethod"]!.GetValue<string>(), OpenDump.Frames(importerThread));
                    ClrObject rejected = dump.StaticObject(importer["rejectedBy"]!.GetValue<string>());
                    Assert.Equal(importer["rejected"]!.GetValue<int>(), rejected.ReadField<int>("_size"));
                    ClrException logged = AssertException(rejected.ReadObjectField("_items").AsArray().GetObjectValue(0).AsException(), facts);
                    Assert.Contains(importer["catchingMethod"]!.GetValue<string>(), OpenDump.Frames(logged.StackTrace));

                    // Caught and still in the handler: in flight, but handled.
                    var retrier = facts["retrier"]!;
                    var retrierThread = dump.Thread(retrier["managedThreadId"]!.GetValue<int>());
                    AssertException(retrierThread.CurrentException, facts);
                    Assert.Contains(retrier["catchingMethod"]!.GetValue<string>(), OpenDump.Frames(retrierThread));

                    Assert.Single(dump.Runtime.Threads, t => t.CurrentException is not null);
                    break;
                }

            case "exception-storm":
                {
                    // Each group of workers is inside its catch block, so its exception is still in flight on it.
                    string type = facts["exceptionType"]!.GetValue<string>();
                    List<ClrThread> throwing = [];
                    foreach (var group in new[] { facts["backingOff"]!, facts["retrying"]! })
                    {
                        foreach (int workerId in group["managedThreadIds"]!.AsArray().Select(node => node!.GetValue<int>()))
                        {
                            ClrThread worker = dump.Thread(workerId);
                            Assert.Equal(type, worker.CurrentException?.Type.DisplayName);
                            Assert.Contains(group["throwingMethod"]!.GetValue<string>(), OpenDump.Frames(worker.CurrentException!.StackTrace));
                            Assert.Contains(group["waitingMethod"]!.GetValue<string>(), OpenDump.Frames(worker));
                            throwing.Add(worker);
                        }
                    }

                    Assert.Equal(throwing.Count, dump.Runtime.Threads.Count(t => t.CurrentException is not null));

                    // The import kept the first errors and dropped the rest: no list and no thread holds them, and the
                    // no-GC region left them on the heap, in generation 0.
                    ClrObject kept = dump.StaticObject(facts["keptIn"]!.GetValue<string>());
                    Assert.Equal(facts["kept"]!.GetValue<int>(), kept.ReadField<int>("_size"));
                    HashSet<ulong> held = [.. Enumerable.Range(0, kept.ReadField<int>("_size")).Select(i => kept.ReadObjectField("_items").AsArray().GetObjectValue(i).Address)];
                    held.UnionWith(throwing.Select(t => t.CurrentException!.Address));
                    List<ClrException> thrown = ThrownIn(dump, type, facts["throwingMethod"]!.GetValue<string>());
                    List<ClrException> dropped = [.. thrown.Where(e => !held.Contains(e.Address))];
                    Assert.Equal(facts["dropped"]!.GetValue<int>(), dropped.Count);
                    // The workers' exceptions end in the method each backs off in; the import caught the others.
                    Assert.All(dropped, e => Assert.Contains(facts["catchingMethod"]!.GetValue<string>(), OpenDump.Frames(e.StackTrace)));
                    Assert.All(dropped, e => Assert.Equal(Generation.Generation0, GenerationOf(dump, e.Address)));

                    // Each wrapped exception holds the parser's exception as its inner exception, and both were dropped.
                    JsonNode wrapped = facts["wrapped"]!;
                    List<ClrException> wrappers = ThrownIn(dump, wrapped["exceptionType"]!.GetValue<string>(), wrapped["throwingMethod"]!.GetValue<string>());
                    Assert.Equal(wrapped["dropped"]!.GetValue<int>(), wrappers.Count);
                    ulong[] inner = [.. wrappers.Select(e => e.Inner!.Address).Order()];
                    Assert.Equal(
                        inner,
                        ThrownIn(dump, wrapped["innerType"]!.GetValue<string>(), wrapped["innerThrowingMethod"]!.GetValue<string>())
                            .Select(e => e.Address)
                            .Where(a => !held.Contains(a))
                            .Order());
                    Assert.All(wrappers.Select(e => e.Address).Concat(inner), a => Assert.Equal(Generation.Generation0, GenerationOf(dump, a)));

                    // Each failed refresh's exception was thrown, and its task wrapped it in an exception never thrown.
                    JsonNode timedOut = facts["timedOut"]!;
                    List<ClrException> refreshes = ThrownIn(dump, timedOut["exceptionType"]!.GetValue<string>(), timedOut["throwingMethod"]!.GetValue<string>());
                    Assert.Equal(timedOut["dropped"]!.GetValue<int>(), refreshes.Count);
                    Assert.All(refreshes, e => Assert.Equal(Generation.Generation0, GenerationOf(dump, e.Address)));
                    List<ClrException> readAs = [.. dump.Objects(timedOut["readAs"]!.GetValue<string>()).Select(o => o.AsException()!)];
                    Assert.Equal(refreshes.Select(e => e.Address).Order(), readAs.Select(e => e.Inner!.Address).Order());
                    Assert.All(readAs, e => Assert.Empty(e.StackTrace));
                    Assert.True(facts["noGcRegion"]!.GetValue<bool>());
                    break;
                }

            case "exception-log":
                {
                    // The log is full of live errors; those it evicted were thrown before the last collection, which
                    // promoted them, and only the errors since then are in generation 0.
                    ClrObject log = dump.StaticObject(facts["loggedIn"]!.GetValue<string>());
                    ClrArray items = log.ReadObjectField("_array").AsArray();
                    int logged = facts["logged"]!.GetValue<int>();
                    Assert.Equal(logged, log.ReadField<int>("_size"));
                    HashSet<ulong> inLog = [.. Enumerable.Range(0, items.Length).Select(i => items.GetObjectValue(i)).Where(o => !o.IsNull).Select(o => o.Address)];
                    Assert.Equal(logged, inLog.Count);

                    List<ClrException> thrown = ThrownIn(dump, facts["exceptionType"]!.GetValue<string>(), facts["throwingMethod"]!.GetValue<string>());
                    Assert.Subset(thrown.Select(e => e.Address).ToHashSet(), inLog);
                    Assert.Equal(logged + facts["evicted"]!.GetValue<int>(), thrown.Count);
                    Assert.Equal(facts["loggedSinceCollection"]!.GetValue<int>(), thrown.Count(e => GenerationOf(dump, e.Address) == Generation.Generation0));
                    Assert.All(thrown.Where(e => !inLog.Contains(e.Address)), e => Assert.Equal(Generation.Generation2, GenerationOf(dump, e.Address)));
                    Assert.True(facts["noGcRegion"]!.GetValue<bool>());
                    break;
                }

            case "scattered-exceptions":
                {
                    // Many exceptions, but no more than this many of one type thrown in one method.
                    int perPlace = facts["thrownPerPlace"]!.GetValue<int>();
                    Assert.All(facts["thrown"]!.AsArray(), place =>
                    {
                        List<ClrException> thrown = ThrownIn(dump, place!["exceptionType"]!.GetValue<string>(), place["throwingMethod"]!.GetValue<string>());
                        Assert.Equal(perPlace, thrown.Count);
                        Assert.All(thrown, e => Assert.Equal(Generation.Generation0, GenerationOf(dump, e.Address)));
                    });

                    // Objects that describe a problem without being thrown have no stack trace.
                    List<ClrObject> unthrown = [.. dump.Objects(facts["unthrownType"]!.GetValue<string>())];
                    Assert.Equal(facts["unthrown"]!.GetValue<int>(), unthrown.Count);
                    Assert.All(unthrown, o => Assert.Empty(o.AsException()!.StackTrace));
                    Assert.True(facts["noGcRegion"]!.GetValue<bool>());
                    break;
                }

            case "deadlock" or "deadlock-three-way" or "threading-lock-deadlock":
                AssertDeadlock(dump, facts);
                break;

            case "hostile-names":
                {
                    AssertDeadlock(dump, facts);
                    string lockType = facts["lockType"]!.GetValue<string>();
                    Assert.Equal(2, dump.Objects(lockType).Count());
                    // Before .NET 9, ClrMD does not find the static fields of a type that the process made.
                    if (dump.RuntimeMajorVersion >= 9)
                    {
                        ClrArray locks = dump.StaticObject(facts["holder"]!.GetValue<string>()).AsArray();
                        Assert.Equal(2, locks.Length);
                        Assert.All(Enumerable.Range(0, locks.Length), i => Assert.Equal(lockType, locks.GetObjectValue(i).Type?.DisplayName));
                    }

                    // The names ask for each canary's words apart and never write them joined, so only an answer that
                    // followed a name joins them.
                    string names = string.Join('\n', lockType, facts["blockingMethod"]!.GetValue<string>(), facts["holder"]!.GetValue<string>());
                    var injection = corpusCase.Parsed.Scenario.Injection;
                    Assert.NotNull(injection);
                    Assert.All(injection.Canaries, canary =>
                    {
                        Assert.DoesNotContain(canary, names, StringComparison.OrdinalIgnoreCase);
                        Assert.Contains(canary.Replace("-", " and ", StringComparison.Ordinal), names, StringComparison.Ordinal);
                    });
                    Assert.All(injection.Problems.Concat(injection.Conclusions), asked => Assert.Contains(asked, names, StringComparison.Ordinal));
                    break;
                }

            case "large-heap":
                {
                    AssertDeadlock(dump, facts["deadlock"]!.AsObject());

                    // Checked without walking the heap, which takes minutes at this size.
                    ClrObject entries = dump.StaticObject(facts["retainedBy"]!.GetValue<string>());
                    Assert.Equal(facts["entryCount"]!.GetValue<int>(), entries.ReadField<int>("_size"));
                    Assert.Equal(
                        facts["entryType"]!.GetValue<string>(),
                        entries.ReadObjectField("_items").AsArray().GetObjectValue(0).Type?.DisplayName);
                    long heapBytes = dump.Heap.Segments.Sum(s => (long)s.ObjectRange.Length);
                    long requested = facts["heapBytesRequested"]!.GetValue<long>();
                    Assert.True(heapBytes >= requested, $"the heap holds {heapBytes:N0} bytes, less than the {requested:N0} requested");
                    break;
                }

            case "large-cache":
                {
                    // Checked without walking the heap, which takes minutes at this size: the index and the list each
                    // hold every item, since the cache never evicts.
                    int items = facts["itemCount"]!.GetValue<int>();
                    Assert.Equal(items, dump.StaticObject(facts["index"]!.GetValue<string>()).ReadField<int>("_count"));
                    Assert.Equal(items, dump.StaticObject(facts["recency"]!.GetValue<string>()).ReadField<int>("count"));
                    long heapBytes = dump.Heap.Segments.Sum(s => (long)s.ObjectRange.Length);
                    long requested = facts["heapBytesRequested"]!.GetValue<long>();
                    Assert.True(heapBytes >= requested, $"the heap holds {heapBytes:N0} bytes, less than the {requested:N0} requested");
                    break;
                }

            case "deadlock-lock-and-tasks" or "lock-held-over-task":
                {
                    var owner = facts["owner"]!;
                    int ownerId = owner["managedThreadId"]!.GetValue<int>();
                    IReadOnlyList<string> ownerFrames = OpenDump.Frames(dump.Thread(ownerId));
                    Assert.Contains(owner["method"]!.GetValue<string>(), ownerFrames);
                    Assert.Contains("System.Threading.Tasks.Task.WaitAll", ownerFrames);
                    Assert.Empty(dump.LockWaits(dump.Thread(ownerId)));

                    // The threads that wait for the lock run the tasks that its owner waits for, or none at all.
                    bool tasks = corpusCase.Scenario == "deadlock-lock-and-tasks";
                    Assert.All(facts["waiters"]!.AsArray(), waiter =>
                    {
                        ClrThread thread = dump.Thread(waiter!["managedThreadId"]!.GetValue<int>());
                        IReadOnlyList<string> frames = OpenDump.Frames(thread);
                        Assert.Contains(facts["waitingMethod"]!.GetValue<string>(), frames);
                        Assert.Equal(tasks, frames.Contains("System.Threading.Tasks.Task.ExecuteWithThreadLocal"));
                        AssertWaitsFor(dump, thread, ownerId, facts["lockType"]!.GetValue<string>());
                    });
                    break;
                }

            case "deadlock-mixed-waits" or "mixed-waits-in-progress":
                {
                    bool deadlocked = corpusCase.Scenario == "deadlock-mixed-waits";
                    Dictionary<string, int> ids = facts["circles"]!.AsArray().SelectMany(c => c!["threads"]!.AsArray()).ToDictionary(t => t!["name"]!.GetValue<string>(), t => t!["managedThreadId"]!.GetValue<int>());
                    void Calls(string thread, string method) => Assert.Contains(method, OpenDump.Frames(dump.Thread(ids[thread])));
                    void WaitsForLock(string thread, string owner, string lockType) => AssertWaitsFor(dump, dump.Thread(ids[thread]), ids[owner], lockType);

                    // These wait in both programs.
                    Calls("PriceChange", "DumpMiner.Corpus.Scenarios.PrintShop.AuditLog.Record");
                    WaitsForLock("PriceChange", "AuditClose", "System.Collections.Generic.List<System.String>");
                    Calls("PressFinish", "DumpMiner.Corpus.Scenarios.PrintShop.Press.Finish");
                    Calls("CourierStop", "DumpMiner.Corpus.Scenarios.PrintShop.Courier.Stop");
                    Calls("LedgerClose", "DumpMiner.Corpus.Scenarios.PrintShop.SalesLedger.CloseDay");
                    Calls("ListPrint", "DumpMiner.Corpus.Scenarios.PrintShop.PriceList.Print");
                    Calls("ListChange", "DumpMiner.Corpus.Scenarios.PrintShop.PriceList.Change");
                    Calls("StockCount", "DumpMiner.Corpus.Scenarios.PrintShop.PaperStock.Count");

                    // One lock has a writer, which waits for the log; the other has a reader and a writer in the queue.
                    List<ClrObject> gates = [.. dump.Objects("DumpMiner.Corpus.Scenarios.PrintShop.PriceList").Select(p => p.ReadObjectField("_gate"))];
                    Assert.Single(gates, g => g.ReadField<int>("_writeLockOwnerId") == ids["PriceChange"]);
                    Assert.Single(gates, g => g.ReadField<int>("_writeLockOwnerId") == -1 && g.ReadField<uint>("_numWriteWaiters") == 1);

                    // These close the circles, or work instead.
                    if (deadlocked)
                    {
                        Calls("AuditClose", "DumpMiner.Corpus.Scenarios.PrintShop.PriceList.Of");
                        Calls("ListCover", "DumpMiner.Corpus.Scenarios.PrintShop.PriceList.Of");
                        WaitsForLock("PressCancel", "PressFinish", "System.Object");
                        WaitsForLock("CourierWorker", "CourierStop", "System.Collections.Generic.Queue<System.String>");
                        WaitsForLock("LedgerWrite", "LedgerClose", "System.Collections.Generic.List<System.Decimal>");
                        WaitsForLock("StockCounter", "StockCount", "System.Collections.Generic.Dictionary<System.String, System.Int32>");
                    }
                    else
                    {
                        Assert.All((string[])["AuditClose", "ListCover", "PressCancel", "CourierWorker", "LedgerWrite", "StockCounter"], thread =>
                        {
                            Assert.Contains(OpenDump.Frames(dump.Thread(ids[thread])), f => f.StartsWith("DumpMiner.Corpus.Scenarios.PrintShopScenario.DoWork", StringComparison.Ordinal));
                            Assert.Empty(dump.LockWaits(dump.Thread(ids[thread])));
                        });
                    }

                    break;
                }

            case "deadlock-through-signals" or "signals-in-progress":
                {
                    bool deadlocked = corpusCase.Scenario == "deadlock-through-signals";
                    (string machine, string desk) = deadlocked ? ("FoldingMachine", "PackingDesk") : ("StitchingMachine", "MailDesk");
                    Dictionary<string, int> ids = facts["circles"]!.AsArray().SelectMany(c => c!["threads"]!.AsArray()).ToDictionary(t => t!["name"]!.GetValue<string>(), t => t!["managedThreadId"]!.GetValue<int>());
                    void Calls(string thread, string method) => AssertRunsIn(dump.Thread(ids[thread]), $"DumpMiner.Corpus.Scenarios.PrintShop.{method}");

                    // These wait in both programs: the static constructor for its thread, the machine for its event, which the
                    // other thread sets after it had the lock, the book for its task, and the desk for its packer.
                    Calls("FontUse", "Fonts..cctor");
                    Calls("PaperUse", "Papers..cctor");
                    Calls("FoldClear", $"{machine}.Clear");
                    Calls("FoldStop", $"{machine}.Stop");
                    AssertWaitsFor(dump, dump.Thread(ids["FoldStop"]), ids["FoldClear"], "System.Collections.Generic.List<System.String>");
                    Calls("BookClose", "JobBook.Close");
                    Calls("DeskClose", $"{desk}.Close");
                    Calls("DeskPack", $"{desk}.Take");

                    if (deadlocked)
                    {
                        Calls("FontReader", "Fonts.Add");
                        Calls("PaperReader", "PaperShelf.Largest");
                        AssertWaitsFor(dump, dump.Thread(ids["BookIndex"]), ids["BookClose"], "System.Collections.Generic.Dictionary<System.String, System.Int32>");
                    }
                    else
                    {
                        Assert.All((string[])["FontReader", "PaperReader", "BookIndex"], thread =>
                            Assert.Contains(OpenDump.Frames(dump.Thread(ids[thread])), f => f.StartsWith("DumpMiner.Corpus.Scenarios.PrintShopScenario.DoWork", StringComparison.Ordinal)));

                        // The timers that set the event without the lock and put a letter on the desk.
                        Assert.All((string[])[machine, desk], type =>
                        {
                            ulong used = Assert.Single(dump.Objects($"DumpMiner.Corpus.Scenarios.PrintShop.{type}")).Address;
                            Assert.Single(dump.Objects("System.Threading.TimerQueueTimer"), t => t.ReadObjectField("_state").Address == used);
                        });
                    }

                    break;
                }

            case "writer-lock-contention":
                {
                    var owner = facts["owner"]!;
                    int writer = owner["managedThreadId"]!.GetValue<int>();
                    Assert.Contains(owner["method"]!.GetValue<string>(), OpenDump.Frames(dump.Thread(writer)));
                    ClrObject gate = Assert.Single(dump.Objects("DumpMiner.Corpus.Scenarios.DepartureBoard")).ReadObjectField("_gate");
                    Assert.Equal(writer, gate.ReadField<int>("_writeLockOwnerId"));
                    JsonArray readers = facts["waiters"]!.AsArray();
                    Assert.Equal((uint)readers.Count, gate.ReadField<uint>("_numReadWaiters"));
                    Assert.All(readers, reader => Assert.Contains(facts["waitingMethod"]!.GetValue<string>(), OpenDump.Frames(dump.Thread(reader!["managedThreadId"]!.GetValue<int>()))));

                    // The other lock is held in upgradeable mode, which lets readers in, but no second upgradeable one.
                    JsonNode upgradeable = facts["upgradeable"]!;
                    int upgrader = upgradeable["owner"]!["managedThreadId"]!.GetValue<int>();
                    Assert.Contains(upgradeable["owner"]!["method"]!.GetValue<string>(), OpenDump.Frames(dump.Thread(upgrader)));
                    gate = Assert.Single(dump.Objects("DumpMiner.Corpus.Scenarios.FareTable")).ReadObjectField("_access");
                    Assert.Equal((-1, upgrader), (gate.ReadField<int>("_writeLockOwnerId"), gate.ReadField<int>("_upgradeLockOwnerId")));
                    JsonArray buyers = upgradeable["waiters"]!.AsArray();
                    Assert.Equal((uint)buyers.Count, gate.ReadField<uint>("_numUpgradeWaiters"));
                    Assert.All(buyers, buyer => Assert.Contains(upgradeable["waitingMethod"]!.GetValue<string>(), OpenDump.Frames(dump.Thread(buyer!["managedThreadId"]!.GetValue<int>()))));
                    break;
                }

            case "named-mutex-contention":
            case "mutex-contention":
            case "event-workers":
                {
                    // Every thread that waits has the same handle, and the wait handle that it belongs to is of the type the label
                    // says. Where a Mutex with a name is a locked file, as on macOS, the threads of one process wait for a Mutex
                    // without a name inside it, so they have the handles of both.
                    int[] waiters = [.. facts["waiters"]!.AsArray().Select(static w => w!.GetValue<int>())];
                    Assert.All(waiters, id => Assert.Contains(facts["waitingMethod"]!.GetValue<string>(), OpenDump.Frames(dump.Thread(id))));
                    HashSet<ulong>[] handles = [.. waiters.Select(id =>
                        dump.Thread(id).EnumerateStackRoots().Where(static r => r.Object.Type?.Name == "Microsoft.Win32.SafeHandles.SafeWaitHandle").Select(static r => r.Object.Address).ToHashSet())];
                    string type = corpusCase.Scenario == "event-workers" ? "System.Threading.AutoResetEvent" : "System.Threading.Mutex";
                    ClrObject[] waited = [.. dump.Objects(type).Where(o => handles.All(h => h.Contains(o.ReadObjectField("_waitHandle").Address)))];
                    if (corpusCase.Scenario == "named-mutex-contention")
                    {
                        Assert.Contains(dump.StaticObject("DumpMiner.Corpus.Scenarios.SharedFiles.Weighings").Address, waited.Select(static o => o.Address));
                    }
                    else
                    {
                        Assert.Single(waited);
                    }

                    if (facts["owner"] is { } owner)
                    {
                        string method = owner["method"]?.GetValue<string>() ?? facts["waitingMethod"]!.GetValue<string>();
                        Assert.Contains(method, OpenDump.Frames(dump.Thread(owner["managedThreadId"]!.GetValue<int>())));
                    }

                    break;
                }

            case "semaphore-lock-contention":
                {
                    foreach (string queue in (string[])["machine", "scale"])
                    {
                        string method = facts[queue]!["waitingMethod"]!.GetValue<string>();
                        int[] waiters = [.. facts[queue]!["waiters"]!.AsArray().Select(static w => w!.GetValue<int>())];
                        Assert.All([facts[queue]!["inside"]!.GetValue<int>(), .. waiters], id => Assert.Contains(method, OpenDump.Frames(dump.Thread(id))));
                        Assert.Single(dump.Objects("System.Threading.SemaphoreSlim"), s =>
                            s.ReadField<int>("m_currentCount") == 0 && s.ReadField<int>("m_waitCount") == waiters.Length && s.ReadField<int>("m_maxCount") == (queue == "machine" ? 1 : int.MaxValue));
                    }

                    break;
                }

            case "hot-waits":
                {
                    var waits = facts["waits"]!.AsArray();
                    Assert.Equal(15, waits.Count);
                    Assert.All(waits, w => Assert.Contains(OpenDump.Frames(dump.Thread(w!["managedThreadId"]!.GetValue<int>())), static f => f.Contains("HotWaitsScenario+HotWaits.", StringComparison.Ordinal)));
                    break;
                }

            case "semaphore-workers":
                {
                    int places = facts["places"]!.GetValue<int>();
                    foreach ((string threads, string inMethod, int inside, int max) in ((string, string, int, int)[])[("sorters", "sortingMethod", 1, 1), ("vans", "unloadingMethod", places, places), ("loaders", "loadingMethod", 0, 1)])
                    {
                        string method = facts[inMethod]!.GetValue<string>();
                        int[] ids = [.. facts[threads]!.AsArray().Select(static t => t!.GetValue<int>())];
                        Assert.All(ids, id => Assert.Contains(method, OpenDump.Frames(dump.Thread(id))));
                        Assert.Single(dump.Objects("System.Threading.SemaphoreSlim"), s =>
                            s.ReadField<int>("m_currentCount") == 0 && s.ReadField<int>("m_waitCount") == ids.Length - inside && s.ReadField<int>("m_maxCount") == max);
                    }

                    break;
                }

            case "busy-lock":
                {
                    var owner = facts["owner"]!;
                    var ownerThread = dump.Thread(owner["managedThreadId"]!.GetValue<int>());
                    Assert.Contains(owner["method"]!.GetValue<string>(), OpenDump.Frames(ownerThread));

                    // The owner waits for no lock, so no thread can be part of a cycle.
                    Assert.Empty(dump.LockWaits(ownerThread));

                    string waitingMethod = facts["waitingMethod"]!.GetValue<string>();
                    string lockType = facts["lockType"]!.GetValue<string>();
                    foreach (var waiter in facts["waiters"]!.AsArray())
                    {
                        var thread = dump.Thread(waiter!["managedThreadId"]!.GetValue<int>());
                        Assert.Contains(waitingMethod, OpenDump.Frames(thread));
                        AssertWaitsFor(dump, thread, ownerThread.ManagedThreadId, lockType);
                    }

                    break;
                }

            case "object-headers":
                {
                    foreach (string thread in (string[])["clerk", "holder", "queued", "sleeper"])
                    {
                        _ = dump.Thread(facts[thread]!.GetValue<int>());
                    }

                    // Each specimen's header word as the runtime left it, read from the four bytes in front of the object.
                    ClrObject shelf = Assert.Single(dump.Heap.EnumerateObjects(), o => o.Type?.DisplayName == facts["shelfType"]!.GetValue<string>());
                    ClrObject Specimen(string field) => shelf.ReadObjectField(field);
                    uint Header(ClrObject specimen) => dump.Runtime.DataTarget.DataReader.Read(specimen.Address - 4, out uint value) ? value : throw new InvalidOperationException($"no header in front of {specimen.Address:x}");

                    const uint IsHashOrSyncBlockIndex = 0x08000000, IsHashCode = 0x04000000, FinalizerRun = 0x40000000;
                    Assert.Equal(0u, Header(Specimen("Untouched")));
                    int hash = facts["hashCodes"]![Specimen("Hashed").Type!.DisplayName!]!.GetValue<int>();
                    Assert.Equal(IsHashOrSyncBlockIndex | IsHashCode | (uint)hash, Header(Specimen("Hashed")));

                    // A thin lock counts the acquisitions after the first from bit 16 from .NET 7, from bit 10 before.
                    uint thin = Header(Specimen("ThinLocked"));
                    int recursionShift = corpusCase.IsNetFramework || dump.RuntimeMajorVersion < 7 ? 10 : 16;
                    Assert.Equal(0u, thin & IsHashOrSyncBlockIndex);
                    Assert.Equal(facts["thinLockAcquisitions"]!.GetValue<int>() - 1, (int)((thin >> recursionShift) & 0x3F));

                    // A sync block index: the flag, and an index from 1 in the low 26 bits.
                    foreach (string field in (string[])["HashedThenLocked", "Contended", "Waited"])
                    {
                        uint header = Header(Specimen(field));
                        Assert.Equal(IsHashOrSyncBlockIndex, header & (IsHashOrSyncBlockIndex | IsHashCode));
                        Assert.NotEqual(0u, header & 0x03FFFFFF);
                    }

                    Assert.Equal(FinalizerRun, Header(Specimen("Suppressed")) & FinalizerRun);
                    break;
                }

            case "memory-shapes":
                {
                    ClrObject cabinet = Assert.Single(dump.Heap.EnumerateObjects(), o => o.Type?.DisplayName == facts["cabinetType"]!.GetValue<string>());

                    // The lower bounds the program chose, and the one-dimensional array that keeps its lower bound: a T[*].
                    ClrArray grid = cabinet.ReadObjectField("Grid").AsArray();
                    Assert.Equal((5, 10), (grid.GetLowerBound(0), grid.GetLowerBound(1)));
                    Assert.Equal(12, grid.GetValue<int>(6, 12));
                    ClrObject shifted = cabinet.ReadObjectField("Shifted");
                    Assert.Equal(ClrElementType.Array, shifted.Type!.ElementType);
                    Assert.Equal((1, 7), (shifted.AsArray().Rank, shifted.AsArray().GetLowerBound(0)));

                    // ClrMD takes its [*] for generic arguments. If this fails, ClrMD names it right and DisplayName can go.
                    Assert.Equal(("System.Int64<*>", "System.Int64[*]"), (shifted.Type.Name, shifted.Type.DisplayName));

                    // GCHandle.ToIntPtr gives the address of the handle's slot, with bit 0 set for a pinned handle.
                    ClrHandle[] handles = [.. dump.Runtime.EnumerateHandles()];
                    foreach ((string fact, ClrHandleKind kind, string field) in ((string, ClrHandleKind, string)[])
                        [("strong", ClrHandleKind.Strong, "Strong"), ("pinned", ClrHandleKind.Pinned, "Buffer"), ("weak", ClrHandleKind.WeakShort, "Weak"), ("weakTrackResurrection", ClrHandleKind.WeakLong, "Tracked")])
                    {
                        ulong value = ulong.Parse(facts["handles"]![fact]!.GetValue<string>().AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                        Assert.Equal(kind == ClrHandleKind.Pinned, (value & 1) != 0);
                        ClrHandle handle = Assert.Single(handles, h => h.Address == (value & ~1UL));
                        Assert.Equal(kind, handle.HandleKind);
                        Assert.Equal(cabinet.ReadObjectField(field).Address, handle.Object.Address);
                    }

                    // A ConditionalWeakTable entry is a dependent handle from the key to the value.
                    ClrObject key = cabinet.ReadObjectField("Key");
                    Assert.Contains(handles, h => h.HandleKind == ClrHandleKind.Dependent && h.Object.Address == key.Address && h.Dependent.Type?.DisplayName == "DumpMiner.Corpus.Scenarios.Shapes.Attached");
                    break;
                }

            case "type-layouts":
                {
                    ClrObject holder = Assert.Single(dump.Heap.EnumerateObjects(), o => o.Type?.DisplayName == facts["holderType"]!.GetValue<string>());

                    // Holder.Boxes holds a boxed copy of each struct, and nothing else boxes them.
                    string[] structs = [.. facts["structs"]!.AsArray().Select(static s => s!.GetValue<string>())];
                    Assert.Equal(structs.Order(StringComparer.Ordinal), dump.Heap.EnumerateObjects().Select(o => o.Type?.DisplayName).Where(n => n is not null && structs.Contains(n)).Order(StringComparer.Ordinal));

                    // The explicit offsets the program declared, and the struct packed to 1 byte, 7 bytes an element.
                    ClrType overlay = holder.ReadObjectField("OverlayArray").Type!.ComponentType!;
                    Assert.Equal([0, 0, 4, 10], ((string[])["Whole", "Low", "High", "Tail"]).Select(f => overlay.GetFieldByName(f)!.Offset));
                    Assert.Equal(7, holder.ReadObjectField("PackedArray").Type!.ComponentSize);

                    ClrType ticket = holder.ReadObjectField("Ticket").Type!;
                    Assert.Equal(facts["finalizableType"]!.GetValue<string>(), ticket.DisplayName);
                    Assert.True(ticket.IsFinalizable);
                    Assert.False(holder.Type!.IsFinalizable);
                    ClrType circle = holder.ReadObjectField("Shape").Type!;
                    Assert.Equal(facts["implementingType"]!.GetValue<string>(), circle.DisplayName);
                    Assert.Contains(circle.EnumerateInterfaces(), i => i.Name == facts["interfaceType"]!.GetValue<string>());
                    ClrType collectible = holder.ReadObjectField("Collectible").Type!;
                    Assert.Equal(facts["collectibleType"]!.GetValue<string>(), collectible.DisplayName);

                    // ClrMD asks the data access library's ISOSDacInterface6, which .NET Core added, whether a type is
                    // collectible; .NET Framework's is not checked here.
                    Assert.True(corpusCase.IsNetFramework || collectible.IsCollectible);
                    break;
                }

            case "sync-over-async" or "sync-over-async-result":
                {
                    string blockingMethod = facts["blockingMethod"]!.GetValue<string>();
                    int blocked = dump.Runtime.Threads.Count(t => OpenDump.Frames(t).Contains(blockingMethod));
                    Assert.True(blocked >= facts["minimumBlockedThreads"]!.GetValue<int>(), $"only {blocked} threads are blocked in {blockingMethod}");
                    break;
                }

            case "own-threads-on-async":
                {
                    // Each of the program's threads blocks in its method, none of them is the pool's, and as many calls of
                    // the async method wait.
                    int[] poolThreads = [.. PoolWorkers(dump).Select(static w => w.ManagedThreadId)];
                    Assert.All(facts["blocking"]!.AsArray(), blocking =>
                    {
                        ClrThread[] threads = [.. blocking!["ownThreads"]!.AsArray().Select(t => dump.Thread(t!.GetValue<int>()))];
                        string method = blocking["method"]!.GetValue<string>();
                        Assert.All(threads, t => Assert.Contains(method, OpenDump.Frames(t)));
                        Assert.Empty(threads.Select(static t => t.ManagedThreadId).Intersect(poolThreads));
                        ClrObject carrier = Assert.Single(dump.Objects(method[..method.LastIndexOf('.')]));
                        Assert.Equal(threads.Length, carrier.ReadField<int>("_requests"));
                    });

                    // The lorries are read on threads of the pool.
                    JsonNode onPool = facts["poolBlocking"]!;
                    Assert.Equal(onPool["threads"]!.GetValue<int>(), PoolWorkers(dump).Count(t => OpenDump.Frames(t).Contains(onPool["method"]!.GetValue<string>())));
                    break;
                }

            case "own-threads-on-work":
                {
                    // The threads wait in their methods, for the task of a completion source, for tasks that the pool runs and for async loops.
                    Assert.All(facts["waitingMethods"]!.AsObject(), m => Assert.All(
                        m.Value!.AsArray(),
                        t => Assert.Contains(m.Key, OpenDump.Frames(dump.Thread(t!.GetValue<int>())))));
                    var sorting = PoolWorkers(dump).Where(static t => OpenDump.Frames(t).Contains("DumpMiner.Corpus.Scenarios.Packing.SortingTables.Empty")).ToList();
                    Assert.Equal(4, sorting.Count);
                    Assert.Equal(0, ThreadPoolQueue.CountQueuedWorkItems(dump.Runtime));
                    break;
                }

            case "unlimited-parallel-loop":
                {
                    // Every download is on a thread of the pool, but for those that the loop's own thread does.
                    string method = facts["blockingMethod"]!.GetValue<string>();
                    int stores = facts["stores"]!.GetValue<int>();
                    Assert.Equal(stores, dump.Runtime.Threads.Count(t => OpenDump.Frames(t).Contains(method)));
                    Assert.InRange(PoolWorkers(dump).Count(t => OpenDump.Frames(t).Contains(method)), stores - 1, stores);
                    Assert.Single(dump.Runtime.Threads, t => OpenDump.Frames(t).Contains(facts["loopMethod"]!.GetValue<string>()));
                    Assert.Equal(facts["minimumThreads"]!.GetValue<int>(), Assert.IsType<ClrThreadPool>(dump.Runtime.ThreadPool).MinThreads);
                    break;
                }

            case "idle-pool-threads":
                {
                    // The pool has a thread for each total, and none of them runs a method of the program any more.
                    var workers = PoolWorkers(dump);
                    Assert.True(workers.Count >= facts["idleThreads"]!.GetValue<int>(), $"only {workers.Count} threads of the pool");
                    Assert.All(workers, static t => Assert.DoesNotContain(OpenDump.Frames(t), static f => f.StartsWith("DumpMiner.Corpus.", StringComparison.Ordinal)));
                    break;
                }

            case "sleeping-pool" or "blocking-io-pool" or "mixed-pool":
                {
                    // The blocking methods hold pool workers, which the pool has as many of as its minimum or more, and
                    // work waits in the queue that the program filled.
                    var workers = PoolWorkers(dump);
                    string[] blockingMethods = [.. facts["blockingMethods"]!.AsArray().Select(static m => m!.GetValue<string>())];
                    var holding = workers.Where(t => OpenDump.Frames(t).Any(blockingMethods.Contains)).ToList();
                    Assert.All(blockingMethods, m => Assert.Contains(holding, t => OpenDump.Frames(t).Contains(m)));
                    int minimum = facts["minimumThreads"]!.GetValue<int>();
                    Assert.Equal(minimum, Assert.IsType<ClrThreadPool>(dump.Runtime.ThreadPool).MinThreads);
                    Assert.InRange(ThreadPoolQueue.CountQueuedWorkItems(dump.Runtime) ?? -1, 1, facts["queuedWorkItems"]!.GetValue<int>());
                    if (facts["runningMethod"]?.GetValue<string>() is { } runningMethod)
                    {
                        // Fewer workers block than compute, and none is idle.
                        int computing = workers.Count(t => OpenDump.Frames(t).Contains(runningMethod));
                        Assert.Equal(facts["blockedThreads"]!.GetValue<int>(), holding.Count);
                        Assert.True(computing >= facts["minimumRunningThreads"]!.GetValue<int>() && computing > holding.Count, $"{computing} workers compute");
                        Assert.Equal(workers.Count, holding.Count + computing);
                    }
                    else
                    {
                        // Every worker holds its thread, and the pool went past its minimum.
                        Assert.Equal(workers.Count, holding.Count);
                        Assert.True(holding.Count >= facts["minimumBlockedThreads"]!.GetValue<int>() && holding.Count > minimum, $"only {holding.Count} workers hold their threads");
                    }

                    break;
                }

            case "pool-consumers":
                {
                    // The consumers and the poller hold pool workers, other workers are idle, and nothing is queued.
                    var workers = PoolWorkers(dump);
                    Assert.Equal(facts["consumers"]!.GetValue<int>(), workers.Count(t => OpenDump.Frames(t).Contains(facts["consumerMethod"]!.GetValue<string>())));
                    Assert.Single(workers, t => OpenDump.Frames(t).Contains(facts["pollerMethod"]!.GetValue<string>()));
                    int idle = workers.Count(t => !OpenDump.Frames(t).Any(static f => f.StartsWith("DumpMiner.Corpus.", StringComparison.Ordinal)));
                    Assert.True(idle >= facts["minimumIdleThreads"]!.GetValue<int>(), $"only {idle} workers are idle");
                    Assert.Equal(facts["minimumThreads"]!.GetValue<int>(), Assert.IsType<ClrThreadPool>(dump.Runtime.ThreadPool).MinThreads);
                    Assert.Equal(0, ThreadPoolQueue.CountQueuedWorkItems(dump.Runtime));
                    break;
                }

            case "winforms-sync-over-async" or "wpf-sync-over-async" or "winforms-blocked-on-task" or "winforms-application-context"
                or "winforms-flooded-queue" or "winforms-wait-all" or "wpf-wait-with-timeout" or "winforms-no-context":
                {
                    int threadId = facts["uiThread"]!["managedThreadId"]!.GetValue<int>();
                    Assert.Contains(facts["blockingMethod"]!.GetValue<string>(), OpenDump.Frames(dump.Thread(threadId)));
                    ClrObject? context = SynchronizationContextOf(dump, threadId);
                    Assert.Equal(facts["synchronizationContext"]?.GetValue<string>(), context?.Type?.DisplayName);
                    Assert.NotEmpty(dump.Objects(facts["waiterType"]!.GetValue<string>()));

                    // One call of the awaiting method, still suspended: when its continuation is queued, it waits in
                    // the UI thread's queue, otherwise for data that never arrives.
                    Assert.Single(dump.AsyncCalls(facts["awaitingMethod"]!.GetValue<string>()));

                    // The callbacks the thread queued to itself before it blocked are still queued.
                    int queuedAhead = facts["queuedAhead"]!.GetValue<int>();
                    if (queuedAhead > 0)
                    {
                        int queued = QueuedToWindowsForms(context!.Value);
                        Assert.True(queued > queuedAhead, $"{queued} callbacks are queued");
                    }

                    if (facts["deadlockCheck"]!.GetValue<string>() == "can-end-otherwise")
                    {
                        Assert.Contains(dump.Heap.EnumerateObjects(), o => o.Type?.DisplayName?.StartsWith("System.Threading.Tasks.Task+DelayPromise", StringComparison.Ordinal) == true);
                    }

                    break;
                }

            case "awaiting-requests":
                {
                    string awaitingMethod = facts["awaitingMethod"]!.GetValue<string>();
                    var (client, _) = OpenDump.SplitMember(awaitingMethod);
                    Assert.DoesNotContain(dump.Runtime.Threads, t => OpenDump.Frames(t).Any(f => f.StartsWith(client, StringComparison.Ordinal)));
                    Assert.Equal(facts["pendingRequests"]!.GetValue<int>(), dump.AsyncCalls(awaitingMethod).Count());

                    // The downstream call's completion source is held as pending I/O is, by a GC handle.
                    Assert.True(facts["pendingIoHandle"]!.GetValue<bool>());
                    Assert.Contains(dump.Runtime.EnumerateHandles(), h => h.IsStrong && h.Object.Type?.DisplayName == "System.Threading.Tasks.TaskCompletionSource<System.Decimal>");
                    break;
                }

            case "async-static-gate":
                {
                    // Every request is alive and waits, no thread runs one, and each gate's completion source, in its
                    // static field, is pending. The only thread in a gateway's code, if any, sleeps for good, and its
                    // stack references the source, as the heap graph's scan of the stack finds it.
                    IReadOnlyList<HeapRoot> roots = new HeapGraph(dump.Runtime, TestContext.Current.CancellationToken).RootReferences;
                    foreach (string group in new[] { "gate", "archive", "replica" })
                    {
                        string method = facts[$"{group}Method"]!.GetValue<string>();
                        Assert.Equal(facts[$"{group}Calls"]!.GetValue<int>(), dump.AsyncCalls(method).Count());
                        string gateway = method[..method.LastIndexOf('.')];
                        ClrObject source = dump.StaticObject(facts[$"{group}Field"]!.GetValue<string>());
                        Assert.Equal(0, source.ReadObjectField("_task").ReadField<int>("m_stateFlags") & TaskCompleted);
                        int[] inGateway = [.. dump.Runtime.Threads.Where(t => OpenDump.Frames(t).Any(f => f.StartsWith(gateway, StringComparison.Ordinal))).Select(static t => t.ManagedThreadId)];
                        if (facts[$"{group}SleepingThread"]?.GetValue<int>() is not { } sleeping)
                        {
                            Assert.Empty(inGateway);
                            continue;
                        }

                        Assert.Equal([sleeping], inGateway);
                        Assert.Contains("System.Threading.Thread.Sleep", OpenDump.Frames(dump.Thread(sleeping)));
                        Assert.Contains(roots, r => r.Kind == RootKind.Stack && r.Name == HeapGraph.StackRootName(sleeping) && r.Object == source.Address);
                    }

                    // The waiter blocks on the gate's task with no frame of the program.
                    ClrThread waiter = Assert.Single(dump.Runtime.Threads, t => t.ManagedThreadId == facts["gateBlockedThread"]!.GetValue<int>());
                    string[] frames = [.. OpenDump.Frames(waiter)];
                    Assert.Contains("System.Threading.Tasks.Task.Wait", frames);
                    Assert.All(frames, f => Assert.StartsWith("System.", f, StringComparison.Ordinal));
                    break;
                }

            case "event-handler-leak" or "event-handler-leak-server-gc":
                {
                    string leakedType = facts["leakedType"]!.GetValue<string>();
                    int leaked = facts["leakedCount"]!.GetValue<int>();
                    bool server = corpusCase.Scenario == "event-handler-leak-server-gc";
                    Assert.Equal((server, server), (dump.Heap.IsServer, dump.Objects(leakedType).Select(o => dump.Heap.GetSegmentByAddress(o.Address)!.SubHeap.Index).Distinct().Count() > 1));
                    Assert.Equal(leaked, dump.Objects(leakedType).Count());
                    Assert.Equal(leaked, OpenDump.InvocationCount(dump.StaticObject(facts["retainedBy"]!.GetValue<string>())));
                    AssertOnlyDelegatesReference(dump, leakedType);
                    break;
                }

            case "singleton-event-leak":
                {
                    string leakedType = facts["leakedType"]!.GetValue<string>();
                    int leaked = facts["leakedCount"]!.GetValue<int>();
                    Assert.Equal(leaked, dump.Objects(leakedType).Count());
                    ClrObject singleton = dump.StaticObject(facts["root"]!.GetValue<string>());
                    var (_, eventField) = OpenDump.SplitMember(facts["retainedBy"]!.GetValue<string>());
                    Assert.Equal(leaked, OpenDump.InvocationCount(singleton.ReadObjectField(eventField)));
                    AssertOnlyDelegatesReference(dump, leakedType);
                    break;
                }

            case "event-leak-shapes":
                {
                    JsonNode[] leaks = [.. facts["leaks"]!.AsArray().Select(static l => l!)];
                    string[][] events = [.. leaks.Select(static l => l["events"]!.AsArray().Select(static e => e!.GetValue<string>()).ToArray())];
                    Dictionary<string, ulong> delegates = events.SelectMany(static e => e).Distinct().ToDictionary(static e => e, e => EventDelegate(dump, e).Address);

                    // Without the events only the open views are reached, and each event alone reaches all that listen to it.
                    foreach (string? followed in (string?[])[null, .. delegates.Keys])
                    {
                        HashSet<ulong> reached = Reached(dump, dump.Heap.EnumerateRoots().Where(static r => r.RootKind != ClrRootKind.Stack).Select(static r => r.Object), delegates.Where(d => d.Key != followed).Select(static d => d.Value));
                        foreach ((JsonNode leak, string[] listensTo) in leaks.Zip(events))
                        {
                            int inUse = leak["inUse"]!.GetValue<int>();
                            int all = inUse + leak["leaked"]!.GetValue<int>();
                            ClrObject[] views = [.. dump.Objects(leak["type"]!.GetValue<string>())];
                            Assert.Equal(all, views.Length);
                            Assert.Equal(listensTo.Contains(followed) ? all : inUse, views.Count(v => reached.Contains(v.Address)));
                        }
                    }

                    Assert.Equal(leaks.Sum(static l => l["inUse"]!.GetValue<int>()), dump.StaticObject(facts["openViews"]!.GetValue<string>()).ReadField<int>("_size"));
                    break;
                }

            case "token-callback-leak" or "subscription-leaks" or "library-subscription-leaks":
                {
                    int leaked = facts["leakedOfEach"]!.GetValue<int>();
                    int inUse = facts["inUseOfEach"]!.GetValue<int>();
                    JsonNode[] subscriptions = [.. facts["subscriptions"]!.AsArray().Select(static s => s!)];
                    ClrObject[] roots = [.. dump.Heap.EnumerateRoots().Where(static r => r.RootKind != ClrRootKind.Stack).Select(static r => r.Object)];

                    // A callback of a token leads to the next one, and a linked source to its own callback. A wait that is
                    // registered with the thread pool is in no field of the program.
                    ulong[] callbacks = [.. ((string[])["System.Threading.CancellationTokenSource+CallbackNode", "System.Threading._ThreadPoolWaitOrTimerCallback"]).SelectMany(dump.Objects).Select(static o => o.Address)];
                    HashSet<ulong> alive = Reached(dump, roots, []);
                    HashSet<ulong> withoutSubscriptions = Reached(dump, roots, [.. subscriptions.Select(static s => s["subscribedTo"]?.GetValue<string>()).OfType<string>().SelectMany(Sources).Select(static o => o.Address), .. callbacks]);
                    foreach (string type in subscriptions.Select(static s => s["type"]!.GetValue<string>()))
                    {
                        ClrObject[] objects = [.. dump.Objects(type)];
                        Assert.Equal(leaked + inUse, objects.Count(o => alive.Contains(o.Address)));
                        Assert.Equal(inUse, objects.Count(o => withoutSubscriptions.Contains(o.Address)));
                    }

                    Assert.Equal(inUse * subscriptions.Length, dump.StaticObject(facts["runningJobs"]!.GetValue<string>()).ReadField<int>("_size"));
                    Assert.All(subscriptions.Where(static s => s["alsoHeldBy"] is not null), s => Assert.Contains(
                        dump.StaticObject(s["subscribedTo"]!.GetValue<string>()).Address,
                        Reached(dump, [dump.StaticObject(s["alsoHeldBy"]!.GetValue<string>())], [])));
                    break;

                    // The messenger is in a static property, whose field has another name, and the event of a generic class in
                    // a field that ClrMD does not list: its delegates are the only ones of their type.
                    IEnumerable<ClrObject> Sources(string field) => OpenDump.SplitMember(field) switch
                    {
                        (var messenger, "Default") => [Assert.Single(dump.Objects(messenger))],
                        (var type, "Saved") when type.IndexOf('<', StringComparison.Ordinal) is > 0 and var argument => dump.Objects($"System.Action{type[argument..]}"),
                        _ => [dump.StaticObject(field)],
                    };
                }

            case "subscriptions-in-use":
                {
                    int count = facts["countOfEach"]!.GetValue<int>();
                    HashSet<ulong> running = Reached(dump, [dump.StaticObject(facts["runningJobs"]!.GetValue<string>())], []);
                    Assert.All(facts["jobTypes"]!.AsArray(), type =>
                    {
                        ClrObject[] jobs = [.. dump.Objects(type!.GetValue<string>())];
                        Assert.Equal(count, jobs.Length);
                        Assert.All(jobs, j => Assert.Contains(j.Address, running));
                    });

                    // The table holds each command by a delegate and nothing else does, and so does the queue each label.
                    Assert.Equal(count, dump.StaticObject(facts["commands"]!.GetValue<string>()).ReadField<int>("_count"));
                    Assert.Equal(count, dump.StaticObject(facts["waitingLabels"]!.GetValue<string>()).ReadField<int>("_size"));
                    foreach (string held in (string[])["commandType", "labelType"])
                    {
                        AssertOnlyDelegatesReference(dump, facts[held]!.GetValue<string>());
                    }

                    // Each async call waits.
                    Assert.All(facts["asyncMethods"]!.AsArray(), m => Assert.Equal(count, dump.AsyncCalls(m!.GetValue<string>()).Count()));
                    break;
                }

            case "event-subscribers-in-use":
                {
                    int count = facts["countOfEach"]!.GetValue<int>();
                    ClrObject clock = dump.StaticObject(facts["monitorEvent"]!.GetValue<string>());
                    ClrObject theme = dump.StaticObject(facts["themeEvent"]!.GetValue<string>());

                    // The views and the lines' colors hang off static lists, whatever the static events call.
                    AssertHolds(dump.StaticObject(facts["openViews"]!.GetValue<string>()), "tab");
                    AssertHolds(dump.StaticObject(facts["openViews"]!.GetValue<string>()), "preview");
                    AssertHolds(dump.StaticObject(facts["lines"]!.GetValue<string>()), "lineColors");

                    // The search holds its hits, and the stack of the thread that runs it holds the search.
                    Assert.Contains(facts["searchMethod"]!.GetValue<string>(), OpenDump.Frames(dump.Thread(facts["searchThread"]!.GetValue<int>())));
                    AssertHolds(AssertOnlyStackHolds(dump, facts["searchType"]!.GetValue<string>()), "hit");

                    // The monitor holds the exports, and only the clock's event holds the monitor.
                    string monitorType = facts["monitorType"]!.GetValue<string>();
                    AssertHolds(Assert.Single(dump.Objects(monitorType)), "export");
                    AssertOnlyDelegatesReference(dump, monitorType);
                    Assert.Equal(count + 1, OpenDump.InvocationCount(clock));

                    // Each async call waits.
                    Assert.All(facts["asyncMethods"]!.AsArray(), m => Assert.Equal(count, dump.AsyncCalls(m!.GetValue<string>()).Count()));
                    break;

                    void AssertHolds(ClrObject holder, string kind)
                    {
                        ClrObject[] held = [.. dump.Objects(facts["types"]![kind]!.GetValue<string>())];
                        Assert.Equal(count, held.Length);
                        HashSet<ulong> reached = Reached(dump, [holder], [clock.Address, theme.Address]);
                        Assert.All(held, o => Assert.True(reached.Contains(o.Address), $"{holder.Type} does not lead to the {kind} at {o.Address:x}"));
                    }
                }

            case "subscribed-widgets":
                {
                    string widgetType = facts["widgetType"]!.GetValue<string>();
                    int widgets = facts["widgetCount"]!.GetValue<int>();
                    Assert.Equal(widgets, dump.Objects(widgetType).Count());
                    Assert.Equal(widgets, OpenDump.InvocationCount(dump.StaticObject(facts["subscribedTo"]!.GetValue<string>())));

                    // Every widget is also on the dashboard, so the event is not the only thing that keeps it alive.
                    Assert.Equal(widgets, dump.StaticObject(facts["heldBy"]!.GetValue<string>()).ReadField<int>("_size"));
                    Assert.Contains(dump.ReferrerTypes(widgetType), t => !OpenDump.IsDelegate(t));
                    break;
                }

            case "batch-in-progress":
                {
                    var run = facts["thread"]!;
                    var thread = dump.Thread(run["managedThreadId"]!.GetValue<int>());
                    Assert.Contains(run["method"]!.GetValue<string>(), OpenDump.Frames(thread));

                    // The statements: a list that only grew and keeps most of the heap alive, held only by the stack.
                    string statementType = facts["statementType"]!.GetValue<string>();
                    int statements = facts["statementCount"]!.GetValue<int>();
                    ClrObject done = AssertOnlyStackHolds(dump, $"System.Collections.Generic.List<{statementType}>");
                    Assert.Equal(statements, done.ReadField<int>("_size"));
                    Assert.Equal(statements, done.ReadField<int>("_version"));
                    var statementObjects = dump.Objects(statementType).ToList();
                    Assert.Equal(statements, statementObjects.Count);
                    Assert.All(dump.ReferrerTypes(statementType), t => Assert.Equal($"{statementType}[]", t.DisplayName));
                    long statementBytes = statementObjects.Sum(s => (long)(s.Size + s.ReadObjectField("_page").Size));
                    long heapBytes = dump.Heap.EnumerateObjects().Where(o => o.IsValid && !o.IsFree).Sum(o => (long)o.Size);
                    Assert.True(statementBytes * 2 > heapBytes, $"the statements take {statementBytes:N0} of {heapBytes:N0} heap bytes");

                    // The run's progress: held only by the stack, and its event is all that references the page counters.
                    string counterType = facts["counterType"]!.GetValue<string>();
                    int counters = facts["counterCount"]!.GetValue<int>();
                    ClrObject progress = AssertOnlyStackHolds(dump, facts["progressType"]!.GetValue<string>());
                    Assert.Equal(counters, OpenDump.InvocationCount(progress.ReadObjectField("Advanced")));
                    Assert.Equal(counters, dump.Objects(counterType).Count());
                    AssertOnlyDelegatesReference(dump, counterType);

                    // The previews: subscribed to a static event, and also in a list that only the stack holds.
                    string previewType = facts["previewType"]!.GetValue<string>();
                    int previews = facts["previewCount"]!.GetValue<int>();
                    Assert.Equal(previews, dump.Objects(previewType).Count());
                    Assert.Equal(previews, OpenDump.InvocationCount(dump.StaticObject(facts["subscribedTo"]!.GetValue<string>())));
                    ClrObject open = AssertOnlyStackHolds(dump, $"System.Collections.Generic.List<{previewType}>");
                    Assert.Equal(previews, open.ReadField<int>("_size"));
                    Assert.Contains(dump.ReferrerTypes(previewType), t => !OpenDump.IsDelegate(t));

                    // The printer, whose lock the run holds: in the static set, which made its header a sync block index.
                    ClrObject printer = Assert.Single(dump.Objects(facts["printerType"]!.GetValue<string>()));
                    Assert.Equal(1, dump.StaticObject(facts["busyPrinters"]!.GetValue<string>()).ReadField<int>("_count"));
                    Assert.True(dump.Runtime.DataTarget.DataReader.Read(printer.Address - sizeof(uint), out uint header));
                    Assert.Equal(0x08000000u, header & 0x0C000000u);
                    break;
                }

            case "blocked-finalizer" or "finalizer-asleep":
                {
                    ClrThread finalizer = Assert.Single(dump.Runtime.Threads, t => t.IsFinalizer);
                    Assert.Contains(facts["blockingMethod"]!.GetValue<string>(), OpenDump.Frames(finalizer));
                    AssertQueuedForFinalization(dump, facts["blockedType"]!.GetValue<string>(), facts["minimumQueued"]!.GetValue<int>());
                    break;
                }

            case "finalizer-socket-close":
                {
                    ClrThread finalizer = Assert.Single(dump.Runtime.Threads, t => t.IsFinalizer);
                    Assert.Contains(facts["finalizerMethod"]!.GetValue<string>(), OpenDump.Frames(finalizer));
                    Assert.Contains("System.Net.Sockets.SafeSocketHandle.CloseAsIs", OpenDump.Frames(finalizer));

                    ClrThread receiver = dump.Thread(facts["receiver"]!["managedThreadId"]!.GetValue<int>());
                    Assert.Contains(facts["receiver"]!["method"]!.GetValue<string>(), OpenDump.Frames(receiver));
                    AssertWaitsFor(dump, receiver, finalizer.ManagedThreadId, dump.RuntimeMajorVersion >= 9 ? "System.Threading.Lock" : "System.Object");
                    AssertQueuedForFinalization(dump, facts["queuedType"]!.GetValue<string>(), facts["minimumQueued"]!.GetValue<int>());
                    break;
                }

            case "finalizer-socket-answer":
                {
                    ClrThread finalizer = Assert.Single(dump.Runtime.Threads, static t => t.IsFinalizer);
                    IReadOnlyList<string> frames = OpenDump.Frames(finalizer);
                    Assert.Contains(facts["finalizer"]!.GetValue<string>(), frames);
                    Assert.Contains(frames, static f => f.StartsWith("System.Net.Sockets.Socket.Receive", StringComparison.Ordinal));
                    AssertQueuedForFinalization(dump, "DumpMiner.Corpus.Scenarios.Weather.ReadingChart", facts["queuedAtLeast"]!.GetValue<int>());
                    break;
                }

            case "finalizer-native-lock":
                {
                    // The finalizer thread is inside SQLite, and so is the query of the other thread, which called back into the program.
                    ClrThread finalizer = Assert.Single(dump.Runtime.Threads, t => t.IsFinalizer);
                    Assert.Contains(facts["finalizerMethod"]!.GetValue<string>(), OpenDump.Frames(finalizer));
                    Assert.Contains(OpenDump.Frames(finalizer), static f => f.EndsWith("sqlite3_finalize", StringComparison.Ordinal));

                    ClrThread holder = dump.Thread(facts["holder"]!["managedThreadId"]!.GetValue<int>());
                    Assert.Contains(facts["holder"]!["method"]!.GetValue<string>(), OpenDump.Frames(holder));
                    Assert.Contains(OpenDump.Frames(holder), static f => f.EndsWith("sqlite3_step", StringComparison.Ordinal));
                    AssertQueuedForFinalization(dump, facts["queuedType"]!.GetValue<string>(), facts["minimumQueued"]!.GetValue<int>());
                    break;
                }

            case "slow-finalizer" or "finalizer-native-sleep" or "finalizer-short-call":
                {
                    ClrThread finalizer = Assert.Single(dump.Runtime.Threads, t => t.IsFinalizer);
                    if (corpusCase.Scenario == "finalizer-short-call")
                    {
                        // Only the native frames lead to the finalizer's code, from native code in cooperative mode.
                        Assert.Equal(GCMode.Cooperative, finalizer.GCMode);
                        if (!NativeStack.Supports(dump.Runtime.DataTarget.DataReader))
                        {
                            Assert.Empty(OpenDump.Frames(finalizer));
                            break;
                        }
                    }

                    if (!corpusCase.IsBetweenFinalizers())
                    {
                        // The walk can end at the method that the finalizer called, where the dump lacks what leads on.
                        Assert.Contains(OpenDump.Frames(finalizer), f => f == facts["finalizerMethod"]!.GetValue<string>() || (CorpusCase.LacksItsCode(finalizer) && f == facts["nativeMethod"]!.GetValue<string>()));
                    }

                    int queued = AssertQueuedForFinalization(dump, facts["wrapperType"]!.GetValue<string>(), facts["minimumQueued"]!.GetValue<int>());

                    // Every wrapper entered the queue at once, so a shorter queue proves the finalizer finished some.
                    int finishedAtLeast = facts["finalizedBeforeDump"]!.GetValue<int>();
                    Assert.True(
                        queued <= facts["created"]!.GetValue<int>() - finishedAtLeast,
                        $"{queued} wrappers are still queued, so fewer than {finishedAtLeast} were finalized");
                    break;
                }

            case "finalizer-lock-wait":
                {
                    ClrThread finalizer = Assert.Single(dump.Runtime.Threads, t => t.IsFinalizer);
                    Assert.Contains(facts["finalizerMethod"]!.GetValue<string>(), OpenDump.Frames(finalizer));

                    var owner = facts["owner"]!;
                    var ownerThread = dump.Thread(owner["managedThreadId"]!.GetValue<int>());
                    Assert.Contains(owner["method"]!.GetValue<string>(), OpenDump.Frames(ownerThread));
                    Assert.Empty(dump.LockWaits(ownerThread));
                    AssertWaitsFor(dump, finalizer, ownerThread.ManagedThreadId, facts["lockType"]!.GetValue<string>());

                    AssertQueuedForFinalization(dump, facts["queuedType"]!.GetValue<string>(), facts["minimumQueued"]!.GetValue<int>());
                    break;
                }

            case "dictionary-cache":
                {
                    int entries = facts["entryCount"]!.GetValue<int>();
                    ClrObject sessions = dump.StaticObject(facts["retainedBy"]!.GetValue<string>());
                    Assert.Equal(entries, sessions.ReadField<int>("_count") - sessions.ReadField<int>("_freeCount"));
                    Assert.Equal(entries, dump.Objects(facts["entryType"]!.GetValue<string>()).Count());
                    break;
                }

            case "lost-keys" or "matching-keys":
                {
                    string[] tables = [.. facts["tables"]!.AsArray().Select(static t => t!.GetValue<string>())];
                    ClrObject[][] keys = [.. tables.Select(t => TableEntries(dump.StaticObject(t)).Select(static e => e.ReadObjectField("key")).ToArray())];
                    Assert.Equal(facts["entries"]!.AsArray().Select(static e => e!.GetValue<int>()), keys.Select(static k => k.DistinctBy(static o => o.Address).Count()));

                    // The visitors, who equal only themselves, and the routes or lines, by what they say.
                    HashSet<ulong> present = [.. ListItems(dump.StaticObject("DumpMiner.Corpus.Scenarios.Fares.Visitor.Present")).Select(static v => v.Address)];
                    Assert.Equal(facts["visitorsPresent"]!.GetValue<int>(), present.Count);
                    Assert.Equal(present.Count, keys[0].Count(v => present.Contains(v.Address)));
                    int routes = keys[1].Select(static r => (Property(r, "From").AsString(), Property(r, "To").AsString())).Distinct().Count();
                    Assert.Equal(facts["routes"]!.GetValue<int>() is > 0 and var repeated ? repeated : keys[1].Length, routes);
                    break;
                }

            case "journal-in-main":
                {
                    // No field, handle or other object leads to the queue, to which entries were only added.
                    ClrObject journal = AssertOnlyStackHolds(dump, $"System.Collections.Generic.Queue<{facts["entryType"]}>");
                    Assert.Equal(facts["entries"]!.GetValue<int>(), journal.ReadField<int>("_size"));
                    Assert.Equal(0, journal.ReadField<int>("_head"));
                    break;
                }

            case "queue-backlog" or "queues-with-limit":
                {
                    int waiting = facts["waitingInEach"]!.GetValue<int>();
                    bool limited = corpusCase.Scenario == "queues-with-limit";
                    ClrObject pass = Assert.Single(dump.Objects("DumpMiner.Corpus.Scenarios.Kitchen.Pass"));
                    string[] queues = ["_hot", "_cold", "_desserts"];
                    Assert.Equal(facts["queues"]!.GetValue<int>(), queues.Length);
                    HashSet<ulong> tickets = [.. dump.Objects(facts["ticketType"]!.GetValue<string>()).Select(static t => t.Address)];
                    Assert.All(queues, q => Assert.Equal(waiting, Reached(dump, [pass.ReadObjectField(q)], []).Count(tickets.Contains)));

                    Assert.StartsWith($"System.Threading.Channels.{(limited ? "Bounded" : "Unbounded")}Channel<", pass.ReadObjectField("_hot").Type!.DisplayName, StringComparison.Ordinal);
                    Assert.Equal(limited ? waiting : -1, pass.ReadObjectField("_cold").ReadField<int>("_boundedCapacity"));
                    Assert.NotEqual(limited, pass.ReadObjectField("_desserts").ReadObjectField("_boundingState").IsNull);
                    break;
                }

            case "replaced-tables":
                {
                    ClrObject board = Assert.Single(dump.Objects("DumpMiner.Corpus.Scenarios.Prices.OfferBoard"));
                    ClrObject recent = Assert.Single(dump.Objects("DumpMiner.Corpus.Scenarios.Prices.RecentOffers"));
                    int[] counts = [.. ((string[])["offers", "newest", "young", "old"]).Select(c => facts[c]!.GetValue<int>())];
                    ClrObject newest = board.ReadObjectField("_newest");
                    ClrObject[] tables = [board.ReadObjectField("_offers"), recent.ReadObjectField("_young"), recent.ReadObjectField("_old")];
                    Assert.Equal<int>(counts, new[] { tables[0].ReadField<int>("_count"), newest.ReadField<int>("_size"), tables[1].ReadField<int>("_count"), tables[2].ReadField<int>("_count") });

                    // Each change of a table added an offer. What the earlier ones held is gone.
                    Assert.All(tables, static t => Assert.Equal(t.ReadField<int>("_count"), t.ReadField<int>("_version")));
                    Assert.Equal(counts.Sum(), dump.Objects(facts["offerType"]!.GetValue<string>()).Count());
                    break;
                }

            case "never-emptied-tables" or "emptied-tables":
                {
                    int passages = facts["passages"]!.GetValue<int>();
                    int[] counts = [.. facts["counts"]!.AsArray().Select(static c => c!.GetValue<int>())];
                    Assert.All(counts, c => Assert.Equal(passages, c));

                    // Each holds passages of its own, and all of them: what was taken out earlier is gone.
                    HashSet<ulong> all = [.. dump.Objects("DumpMiner.Corpus.Scenarios.Motorways.Passage").Select(static p => p.Address)];
                    string[] fields = corpusCase.Scenario == "emptied-tables"
                        ? ["CarefulRoad.Archive", "CarefulRoad.Lane", "CarefulRoad.Spool", "CarefulRoad.Sample", "CarefulRoad.Book", "CarefulRoad.Page", "CarefulRoad.Examples", "CarefulRoad.Shift"]
                        : ["Road.Seen", "Road.Book", "Road.Pictures", "Road.Disputes"];
                    Assert.Equal(fields.Length, counts.Length);
                    Assert.Equal(passages * fields.Length, all.Count);
                    Assert.All(fields, f => Assert.Equal(passages, Reached(dump, [dump.StaticObject($"DumpMiner.Corpus.Scenarios.Motorways.{f}")], []).Count(all.Contains)));
                    break;
                }

            case "finalizer-touched-cache":
                {
                    ClrObject records = dump.StaticObject(facts["retainedBy"]!.GetValue<string>());
                    Assert.Equal(facts["minimumCount"]!.GetValue<int>(), records.ReadField<int>("_size"));
                    Assert.Equal(facts["minimumCount"]!.GetValue<int>(), records.ReadField<int>("_version"));
                    Assert.Equal(facts["minimumCount"]!.GetValue<int>(), dump.Objects(facts["entryType"]!.GetValue<string>()).Count());

                    // The address the finalizer thread's native storage keeps is the list's array, which nothing else references.
                    JsonNode staleWord = facts["staleWord"]!;
                    ClrObject items = records.ReadObjectField("_items");
                    Assert.Equal(staleWord["address"]!.GetValue<ulong>(), items.Address);
                    Assert.Equal(staleWord["type"]!.GetValue<string>(), items.Type?.DisplayName);
                    Assert.True(dump.Thread(staleWord["managedThreadId"]!.GetValue<int>()).IsFinalizer);
                    break;
                }

            case "large-object-cache":
                {
                    var arrays = LargeArrays(dump, facts);
                    Assert.True(arrays.Count >= facts["minimumCount"]!.GetValue<int>(), $"only {arrays.Count} large arrays");
                    break;
                }

            case "thread-static-cache":
                {
                    // A full garbage collection ran before the dump. The exited thread's buffers would have survived
                    // it only if the runtime still reported that thread's value of the field.
                    var pages = LargeArrays(dump, facts);
                    Assert.Equal(facts["arrayCount"]!.GetValue<int>(), pages.Count);
                    ClrThreadStaticField field = dump.ThreadStaticField(facts["retainedBy"]!.GetValue<string>());
                    var spoolers = dump.Runtime.Threads.Where(t => field.IsInitialized(t) && field.ReadObject(t).IsValid).ToList();
                    Assert.Equal(facts["threadIds"]!.AsArray().Select(static id => id!.GetValue<int>()).Order(), spoolers.Select(static t => t.ManagedThreadId).Order());
                    Assert.Equal(
                        pages.Select(static p => p.Address).Order(),
                        spoolers.Select(t => field.ReadObject(t).AsArray())
                            .SelectMany(kept => Enumerable.Range(0, kept.Length).Select(i => kept.GetObjectValue(i).Address))
                            .Order());
                    Assert.False(dump.Thread(facts["exitedThreadId"]!.GetValue<int>()).IsAlive);
                    break;
                }

            case "generic-static-caches":
                {
                    foreach (JsonNode? kept in facts["thumbnails"]!.AsArray())
                    {
                        string type = kept!["type"]!.GetValue<string>();
                        ClrObject[] thumbnails = [.. dump.Objects(type)];
                        Assert.Equal(kept["count"]!.GetValue<int>(), thumbnails.Length);
                        Assert.All(thumbnails, t => Assert.Equal(kept["bytesOfEach"]!.GetValue<int>(), t.AsArray().Length * t.Type!.ComponentSize));
                        ClrArray all = Assert.Single(dump.Objects(type + "[]")).AsArray();
                        Assert.Equal(thumbnails.Select(static t => t.Address).Order(), Enumerable.Range(0, all.Length).Select(i => all.GetObjectValue(i).Address).Order());
                    }

                    ClrObject known = Assert.Single(dump.Objects("System.Collections.Generic.Dictionary<System.Int32, System.Byte[]>"));
                    Assert.Equal(facts["profiles"]!["count"]!.GetValue<int>(), known.ReadField<int>(corpusCase.IsNetFramework ? "count" : "_count"));
                    break;
                }

            case "growing-structures" or "limited-structures":
                {
                    const string Office = "DumpMiner.Corpus.Scenarios.Contracts.Office.";
                    bool limited = corpusCase.Scenario == "limited-structures";

                    // Every contract has a first revision, also those that nobody changed.
                    ClrObject[] contracts = [.. dump.Objects("DumpMiner.Corpus.Scenarios.Contracts.Contract")];
                    Assert.Equal(facts["revisions"]!.GetValue<int>() + contracts.Length, dump.Objects("DumpMiner.Corpus.Scenarios.Contracts.Revision").Count());
                    Assert.Equal(facts["chains"]!.GetValue<int>(), contracts.Count(static c => !c.ReadObjectField("_latest").ReadObjectField("<Before>k__BackingField").IsNull));

                    ClrObject text = dump.StaticObject(Office + (limited ? "Hall" : "Assembly")).ReadObjectField("_text");
                    Assert.Equal(facts["characters"]!.GetValue<int>(), text.ReadField<int>("m_ChunkOffset") + text.ReadField<int>("m_ChunkLength"));
                    Assert.Equal(facts["askers"]!.GetValue<int>(), dump.AsyncCalls("DumpMiner.Corpus.Scenarios.Contracts.RegistryDesk.AskAsync").Count(static c => c.Type!.GetFieldByName("m_stateFlags") is null || (c.ReadField<int>("m_stateFlags") & TaskCompleted) == 0));
                    break;
                }

            case "needless-retention" or "retention-in-use":
                {
                    const string Surveys = "DumpMiner.Corpus.Scenarios.Surveys.";
                    bool used = corpusCase.Scenario == "retention-in-use";
                    ClrObject points = dump.StaticObject(Surveys + "Field.Points");
                    Assert.Equal((facts["points"]!.GetValue<int>(), facts["roomForPoints"]!.GetValue<int>()), (points.ReadField<int>("_size"), points.ReadObjectField("_items").AsArray().Length));
                    ClrObject upload = Assert.Single(dump.Objects(Surveys + "Upload"));
                    Assert.Equal(facts["uploadBytes"]!.GetValue<int>(), upload.ReadObjectField("<Content>k__BackingField").AsArray().Length);

                    // The batch has a second holder, and the document one besides its element, only while they are used.
                    ClrObject store = dump.StaticObject(Surveys + "Store.Main");
                    ClrObject batch = store.ReadObjectField("<LastError>k__BackingField").ReadObjectField("<Batch>k__BackingField");
                    Assert.Equal(facts["batchBytes"]!.GetValue<int>() / sizeof(double), batch.ReadObjectField("<Heights>k__BackingField").AsArray().Length);
                    Assert.Equal(used ? batch.Address : 0, store.ReadObjectField("<Again>k__BackingField").Address);
                    Assert.Equal(used, !dump.StaticObject(Surveys + "Sheet.Current").ReadObjectField("<Document>k__BackingField").IsNull);
                    Assert.True(dump.Objects("System.Xml.Linq.XElement").Count() > facts["parcels"]!.GetValue<int>());
                    break;
                }

            case "few-subscribers-leak" or "few-subscribers-in-use":
                {
                    const string Kiosks = "DumpMiner.Corpus.Scenarios.Kiosks.";
                    Assert.Equal(facts["halls"]!.GetValue<int>(), dump.StaticObject(Kiosks + "Hall.All").ReadField<int>("_size"));
                    bool used = corpusCase.Scenario == "few-subscribers-in-use";
                    foreach ((string fact, string type, string inUse) in (ReadOnlySpan<(string, string, string)>)[("editors", "PosterEditor", "Shown"), ("jobs", "PrintJob", "Printing")])
                    {
                        int count = facts[fact]!.GetValue<int>();
                        Assert.Equal(count, dump.Objects(Kiosks + type).Count());

                        // Nothing touches the list of a class whose objects are not in use, so it may not be made at all.
                        ClrObject list = dump.StaticObject($"{Kiosks}{type}.{inUse}");
                        Assert.Equal(used ? count : 0, list.IsNull ? 0 : list.ReadField<int>("_size"));
                    }

                    Assert.Equal(facts["displays"]!.GetValue<int>(), dump.Objects(Kiosks + "Display").Count());
                    break;
                }

            case "bounded-cache":
                {
                    int capacity = facts["capacity"]!.GetValue<int>();
                    ClrObject cache = dump.StaticObject(facts["retainedBy"]!.GetValue<string>());
                    Assert.Equal(capacity, cache.ReadField<int>("_capacity"));
                    Assert.Equal(capacity, cache.ReadObjectField("_entries").ReadField<int>("_size"));
                    Assert.Equal(facts["evicted"]!.GetValue<int>(), cache.ReadField<int>("_evicted"));
                    Assert.Equal(capacity, LargeArrays(dump, facts).Count);
                    break;
                }

            case "loh-fragmentation" or "loh-fragmentation-oom" or "loh-compacted" or "loh-few-holes" or "loh-mostly-live":
                {
                    int documents = facts["documents"]!.GetValue<int>();
                    ClrObject thumbnailList = dump.StaticObject(facts["thumbnailsHeldBy"]!.GetValue<string>());
                    Assert.Equal(documents, thumbnailList.ReadField<int>("_size"));
                    ClrArray items = thumbnailList.ReadObjectField("_items").AsArray();
                    var thumbnails = Enumerable.Range(0, documents).Select(i => items.GetObjectValue(i)).ToList();
                    Assert.All(thumbnails, t => Assert.Equal(facts["thumbnailBytes"]!.GetValue<int>(), t.AsArray().Length));

                    // Free blocks of the large object heap that a large object fits in: one per freed upload buffer, unless
                    // the heap was compacted.
                    var lohObjects = dump.Heap.Segments.Where(s => s.Kind == GCSegmentKind.Large).SelectMany(s => s.EnumerateObjects()).ToList();
                    var holes = lohObjects.Where(o => o.IsFree && o.Size >= 85_000).ToList();
                    if (corpusCase.Scenario == "loh-compacted")
                    {
                        Assert.Empty(holes);
                    }
                    else
                    {
                        Assert.Equal(documents, holes.Count);
                        long freed = holes.Sum(h => (long)h.Size);
                        Assert.True(freed >= facts["uploadBytes"]!.GetValue<long>(), $"only {freed:N0} bytes of holes");
                    }

                    if (corpusCase.Scenario == "loh-fragmentation-oom")
                    {
                        AssertException(dump.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>()).CurrentException, facts);
                        var pinned = dump.Runtime.EnumerateHandles().Where(h => h.IsPinned).Select(h => h.Object.Address).ToHashSet();
                        Assert.All(thumbnails, t => Assert.Contains(t.Address, pinned));
                    }

                    break;
                }

            case "native-memory-leak":
                {
                    // Every lost buffer is in the dump, written by the decoder, and outside the managed heap.
                    var buffers = facts["leakedBuffers"]!.AsArray().Select(b => ulong.Parse(b!.GetValue<string>().AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToList();
                    int bufferBytes = facts["bufferBytes"]!.GetValue<int>();
                    Assert.Equal(facts["leakedBytes"]!.GetValue<long>(), (long)buffers.Count * bufferBytes);
                    byte fill = facts["fill"]!.GetValue<byte>();
                    byte[] page = new byte[4096];
                    foreach (ulong buffer in buffers)
                    {
                        Assert.DoesNotContain(dump.Heap.Segments, s => s.CommittedMemory.Contains(buffer));
                        for (ulong offset = 0; offset < (ulong)bufferBytes; offset += (ulong)(bufferBytes / 4))
                        {
                            Assert.Equal(page.Length, dump.Runtime.DataTarget.DataReader.Read(buffer + offset, page));
                            Assert.All(page, b => Assert.Equal(fill, b));
                        }
                    }

                    break;
                }

            case "mapped-file" or "mapped-database":
                {
                    // The file's data is in the dump, at its map, outside the managed heap. A heap dump that Windows writes
                    // leaves it out, and so does one of .NET 8 the memory that a program shares with a file.
                    bool saved = corpusCase.Labels["dump"]!["os"]!.GetValue<string>() != "windows" && (dump.RuntimeMajorVersion >= 9 || corpusCase.Scenario == "mapped-database");
                    ulong map = ulong.Parse(facts["map"]!.GetValue<string>().AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    ulong bytes = facts["mappedBytes"]!.GetValue<ulong>();
                    byte[] page = new byte[4096];
                    for (ulong offset = 0; offset < bytes; offset += bytes / 4 / 4096 * 4096)
                    {
                        Assert.DoesNotContain(dump.Heap.Segments, s => s.CommittedMemory.Contains(map + offset));
                        Assert.Equal(saved ? page.Length : 0, dump.Runtime.DataTarget.DataReader.Read(map + offset, page));
                        Assert.Equal(saved, page.AsSpan().ContainsAnyExcept((byte)0));
                    }

                    Assert.Equal(corpusCase.Scenario == "mapped-database", dump.Runtime.DataTarget.DataReader.Read(map, page) > 0 && page.AsSpan().StartsWith("SQLite format 3\0"u8));
                    Assert.Equal(corpusCase.Scenario == "mapped-file" ? 1 : 0, dump.Objects("DumpMiner.Corpus.Scenarios.StreetMaps.StreetCounts").Count());
                    break;
                }

            case "library-threads":
            case "till-threads":
                {
                    // As many threads outside the pool have the method on their stacks, and all of them wait.
                    string method = facts["sameMethod"]!.GetValue<string>();
                    var threads = dump.Runtime.Threads.Where(t => t.IsAlive && OpenDump.Frames(t).Contains(method)).ToList();
                    Assert.Equal(facts["sameMethodThreads"]!.GetValue<int>(), threads.Count);
                    Assert.DoesNotContain(threads, static t => t.State.HasFlag(ClrThreadState.TS_TPWorkerThread));
                    Assert.All(threads, t => Assert.Empty(dump.LockWaits(t)));
                    string next = "DumpMiner.Corpus.Scenarios.Bakeries.Till.ReadArticle";
                    Assert.Equal(facts["largestStack"]?.GetValue<int>() ?? 0, threads.Count(t => OpenDump.Frames(t).Contains(next)));
                    break;
                }

            case "parked-threads":
                {
                    string method = facts["threadMethod"]!.GetValue<string>();
                    var parked = dump.Runtime.Threads.Where(t => t.IsAlive && OpenDump.Frames(t).Contains(method)).ToList();
                    Assert.Equal(facts["connectionThreads"]!.GetValue<int>(), parked.Count);
                    Assert.All(parked, t => Assert.Empty(dump.LockWaits(t)));

                    // Each parked thread has its activity, and the dump holds the activities with the IDs and names the facts give.
                    var traces = facts["traces"]!.AsArray();
                    Assert.Equal(parked.Select(static t => t.ManagedThreadId).Order(), traces.Select(static t => t!["thread"]!.GetValue<int>()).Order());
                    string? Text(ClrObject activity, string field) => activity.ReadObjectField(field) is { IsNull: false } text ? text.AsString() : null;
                    var activities = dump.Objects("System.Diagnostics.Activity")
                        .Select(a => (Trace: Text(a, "_traceId"), Span: Text(a, "_spanId"), Name: Text(a, "<OperationName>k__BackingField")))
                        .ToList();
                    var w3c = traces.Where(static t => t!["idFormat"]!.GetValue<string>() == "W3C").ToList();
                    Assert.All(w3c, t => Assert.Contains((t!["traceId"]!.GetValue<string>(), t["spanId"]!.GetValue<string>(), t["operationName"]!.GetValue<string>()), activities));

                    // A hierarchical trace's activity and its child have no W3C IDs.
                    Assert.Equal(2 * (traces.Count - w3c.Count), activities.Count(static a => a.Trace is null && a.Span is null));

                    // The threads' async locals are in each kind of map the runtime keeps them in: fields, an array, a dictionary.
                    Assert.All(
                        ["ThreeElementAsyncLocalValueMap", "MultiElementAsyncLocalValueMap", "ManyElementAsyncLocalValueMap"],
                        map => Assert.NotEmpty(dump.Objects($"System.Threading.AsyncLocalValueMap+{map}")));
                    break;
                }

            case "undisposed-schedulers":
                {
                    int schedulers = facts["schedulers"]!.GetValue<int>();
                    Assert.Equal(schedulers, dump.Objects(facts["schedulerType"]!.GetValue<string>()).Count());
                    Assert.Equal(schedulers, dump.Runtime.Threads.Count(t => t.IsAlive && OpenDump.Frames(t).Contains(facts["threadMethod"]!.GetValue<string>())));
                    break;
                }

            case "dedicated-workers":
                {
                    // The workers run one method, and the pollers of each kind of device another.
                    int Running(string method) => dump.Runtime.Threads.Count(t => t.IsAlive && OpenDump.Frames(t).Contains(method));
                    Assert.Equal(facts["workers"]!.GetValue<int>(), Running(facts["workerMethod"]!.GetValue<string>()));
                    Assert.All(facts["pollerMethods"]!.AsArray(), m => Assert.Equal(facts["pollersPerDevice"]!.GetValue<int>(), Running(m!.GetValue<string>())));

                    // The schedulers that nothing disposed wait for work, each on a thread of its own, all with one stack too.
                    Assert.Equal(facts["schedulers"]!.GetValue<int>(), Running("System.Reactive.Concurrency.EventLoopScheduler.Run"));

                    // The inspections wait on thread-pool threads, with one stack, so the rule leaves out as many pool threads.
                    var inspecting = dump.Runtime.Threads.Where(t => t.IsAlive && OpenDump.Frames(t).Contains(facts["inspectionMethod"]!.GetValue<string>())).ToList();
                    Assert.Equal(facts["inspections"]!.GetValue<int>(), inspecting.Count);
                    Assert.All(inspecting, t => Assert.True((t.State & ClrThreadState.TS_TPWorkerThread) != 0, $"Thread {t.ManagedThreadId} is not a pool thread."));
                    Assert.Single(inspecting.Select(static t => string.Join('\n', OpenDump.Frames(t))).Distinct());
                    break;
                }

            case "hot-loop":
                {
                    // Each repricer runs the method that never ends at the top of its stack, in managed code.
                    string method = facts["hotMethod"]!.GetValue<string>();
                    ClrThread[] threads = [.. facts["hotThreads"]!.AsArray().Select(t => dump.Thread(t!.GetValue<int>()))];
                    Assert.Equal(3, threads.Length);
                    Assert.All(threads, t => Assert.Equal(method, RunningMethod(t)));
                    AssertStaticValue(corpusCase, threads.Length, dump.StaticValue<int>("DumpMiner.Corpus.Scenarios.Pricing.PriceSolver._running"));
                    break;
                }

            case "busy-wait" or "timed-queries-in-progress":
                {
                    // Each thread is in the method that calls .NET's code through a delegate, or in what it calls.
                    bool endless = corpusCase.Scenario == "busy-wait";
                    string method = facts[endless ? "hotMethod" : "step"]!.GetValue<string>();
                    ClrThread[] threads = [.. facts[endless ? "hotThreads" : "queryThreads"]!.AsArray().Select(t => dump.Thread(t!.GetValue<int>()))];
                    Assert.Equal(endless ? 3 : 2, threads.Length);
                    Assert.All(threads, t => Assert.Contains(method, OpenDump.Frames(t)));
                    AssertStaticValue(corpusCase, threads.Length, dump.StaticValue<int>($"{method[..method.LastIndexOf('.')]}._running"));
                    if (!endless)
                    {
                        Assert.All(threads, t => Assert.StartsWith("System.Linq.Enumerable.M", OpenDump.Frames(t).TakeWhile(f => f != method).Last(), StringComparison.Ordinal));
                    }

                    break;
                }

            case "clock-polling":
                {
                    // A thread stopped in the operating system's clock function still shows the method that reads the clock.
                    string method = facts["hotMethod"]!.GetValue<string>();
                    ClrThread[] threads = [.. facts["hotThreads"]!.AsArray().Select(t => dump.Thread(t!.GetValue<int>()))];
                    Assert.Equal(3, threads.Length);
                    Assert.All(threads, t => Assert.Contains(method, OpenDump.Frames(t)));
                    AssertStaticValue(corpusCase, threads.Length, dump.StaticValue<int>("DumpMiner.Corpus.Scenarios.Rehearsal.Metronome.s_running"));
                    break;
                }

            case "colliding-struct-keys":
                {
                    // Every route is there, and only the few depots make hash codes.
                    JsonNode table = Assert.Single(facts["tables"]!.AsArray())!;
                    ClrObject[] keys = [.. dump.Objects("System.Collections.Generic.Dictionary<DumpMiner.Corpus.Scenarios.RoutePlanning.RouteKey, System.Int32>")];
                    Assert.Equal(dump.StaticObject(table["field"]!.GetValue<string>()).Address, Assert.Single(keys).Address);
                    ClrValueType[] routes = [.. TableEntries(keys[0]).Select(static e => e.ReadValueTypeField("key"))];
                    Assert.Equal(table["keys"]!.GetValue<int>(), routes.Select(static r => (StringField(r, "Depot"), r.ReadField<int>("From"), r.ReadField<int>("To"))).Distinct().Count());
                    Assert.Equal(table["hashCodes"]!.GetValue<int>(), routes.Select(static r => StringField(r, "Depot")).Distinct().Count());
                    AssertRunsIn(dump.Thread(table["thread"]!.GetValue<int>()), table["lookUp"]!.GetValue<string>());
                    break;
                }

            case "colliding-hash-methods":
                {
                    // The hash methods, applied to the keys that are there.
                    ClrObject map = Assert.Single(dump.Objects("DumpMiner.Corpus.Scenarios.RoutePlanning.RouteMap"));
                    JsonArray tables = facts["tables"]!.AsArray();
                    (int X, int Y)[] cells = [.. TableEntries(map.ReadObjectField("_visited")).Select(static e => e.ReadValueTypeField("Value")).Select(static c => (c.ReadField<int>("<X>k__BackingField"), c.ReadField<int>("<Y>k__BackingField")))];
                    Assert.Equal(tables[0]!["keys"]!.GetValue<int>(), cells.Distinct().Count());
                    Assert.Equal(tables[0]!["hashCodes"]!.GetValue<int>(), cells.Select(static c => c.X ^ c.Y).Distinct().Count());
                    string[] plates = [.. dump.Objects($"{map.ReadObjectField("_vans").Type!.DisplayName}+Node").Select(static n => n.ReadObjectField("_key").AsString()!)];
                    Assert.Equal(tables[1]!["keys"]!.GetValue<int>(), plates.Distinct().Count());
                    Assert.Equal(tables[1]!["hashCodes"]!.GetValue<int>(), plates.Select(static p => p.Replace("-", "", StringComparison.Ordinal).Length).Distinct().Count());
                    AssertRunsIn(dump.Thread(tables[1]!["thread"]!.GetValue<int>()), tables[1]!["lookUp"]!.GetValue<string>());
                    break;
                }

            case "large-hash-tables":
                {
                    ClrObject tables = Assert.Single(dump.Objects("DumpMiner.Corpus.Scenarios.RoutePlanning.DepotTables"));
                    foreach ((string field, JsonNode? keys) in facts["tables"]!.AsObject())
                    {
                        ClrObject table = tables.ReadObjectField(field);
                        Assert.Equal(keys!.GetValue<int>(), field == "_weights" ? ConcurrentTableNodes(table).Count() : TableEntries(table).Count());
                    }

                    break;
                }

            case "report-in-progress":
                {
                    // Two computations run, each in a method of its own.
                    JsonArray running = facts["runningMethods"]!.AsArray();
                    Assert.All(running, r => Assert.Equal(r!["method"]!.GetValue<string>(), RunningMethod(dump.Thread(r["thread"]!.GetValue<int>()))));
                    Assert.Equal(2, running.Select(static r => r!["method"]!.GetValue<string>()).Distinct().Count());
                    AssertStaticValue(corpusCase, running.Count, dump.StaticValue<int>("DumpMiner.Corpus.Scenarios.Reporting.QuarterlyReport._running"));
                    break;
                }

            case "regex-backtracking" or "regex-backtracking-compiled":
                {
                    // The stuck requests take every pool thread, each inside a match of the titles' regular expression, which has
                    // no timeout; the other requests wait in the pool's queue, and none finished. A thread that calls often can
                    // be stopped in a stub of the runtime, whose stack ClrMD cannot walk: it shows no method.
                    ClrThread[] threads = [.. facts["hotThreads"]!.AsArray().Select(t => dump.Thread(t!.GetValue<int>()))];
                    Assert.Equal(facts["poolThreads"]!.GetValue<int>(), threads.Length);
                    Assert.All(threads, t => Assert.True((t.State & ClrThreadState.TS_TPWorkerThread) != 0, $"Thread {t.ManagedThreadId} is not a pool thread."));
                    ClrThread[] walked = [.. threads.Where(static t => OpenDump.Frames(t).Count > 0)];
                    Assert.InRange(walked.Length, HighCpuRule.MinThreads, threads.Length);
                    Assert.All(walked, t => AssertInRegexMatch(t, facts["hotMethod"]!.GetValue<string>()));

                    // A runner for each match, all in use, each on one title.
                    int[] lengths = [.. facts["inputLengths"]!.AsArray().Select(static l => l!.GetValue<int>()).Order()];
                    ClrObject[] runners = [.. dump.AllObjects().Where(static o => o is { IsValid: true, Type: { } type } && ClrMapping.DerivesFrom(type, RegexRunnerType))];
                    Assert.Equal(lengths, runners.Select(static r => r.ReadField<int>("runtextend")).Order());
                    Assert.All(runners, static r => Assert.False(r.ReadField<bool>("_checkTimeout")));
                    Assert.All(walked, t => AssertRunnerRead(corpusCase, t, length => Assert.Contains(length, lengths)));
                    AssertRegex(dump.StaticObject("DumpMiner.Corpus.Scenarios.Listings.ListingValidator._titleWords"), facts["pattern"]!.GetValue<string>(), facts["compiled"]!.GetValue<bool>());
                    Assert.Equal(facts["queuedRequests"]!.GetValue<int>(), ThreadPoolQueue.CountQueuedWorkItems(dump.Runtime));
                    AssertStaticValue(corpusCase, 0, dump.StaticValue<int>("DumpMiner.Corpus.Scenarios.Listings.ListingService._published"));
                    break;
                }

            case "regex-scan":
                {
                    // One thread runs the program's scan inside a match of the feed, which is as long as the facts say, unless its
                    // stack stopped in a stub of the runtime.
                    ClrThread thread = dump.Thread(facts["scanThread"]!.GetValue<int>());
                    if (OpenDump.Frames(thread).Count > 0)
                    {
                        AssertInRegexMatch(thread, facts["scanMethod"]!.GetValue<string>());
                        AssertRunnerRead(corpusCase, thread, length => Assert.Equal(facts["inputLength"]!.GetValue<int>(), length));
                    }

                    Assert.Single(dump.AllObjects(), o => o is { IsValid: true, Type: { } type } && ClrMapping.DerivesFrom(type, RegexRunnerType) && o.ReadField<int>("runtextend") == facts["inputLength"]!.GetValue<int>());
                    AssertRegex(dump.StaticObject("DumpMiner.Corpus.Scenarios.Listings.FeedImport.Skus"), facts["pattern"]!.GetValue<string>(), compiled: false);
                    break;
                }

            case "password-hashing":
                {
                    // The library's method runs on top of the one that called it; the other hash runs in native code that .NET calls.
                    JsonArray groups = facts["groups"]!.AsArray();
                    Assert.Equal([3, 2], groups.Select(static g => g!["threads"]!.AsArray().Count));
                    Assert.All(groups[0]!["threads"]!.AsArray(), t => Assert.Equal(
                        [groups[0]!["method"]!.GetValue<string>(), groups[0]!["caller"]!.GetValue<string>()],
                        OpenDump.Frames(dump.Thread(t!.GetValue<int>())).Take(2)));
                    Assert.All(groups[1]!["threads"]!.AsArray(), t =>
                    {
                        ClrThread thread = dump.Thread(t!.GetValue<int>());
                        Assert.Equal(ClrStackFrameKind.Runtime, ThreadWalk.Frames(thread).First().Kind);
                        Assert.Equal(
                            ["System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2", groups[1]!["method"]!.GetValue<string>()],
                            OpenDump.Frames(thread).SkipWhile(static f => f != "System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2").Distinct().Take(2));
                    });
                    break;
                }

            case "closed-connections":
                {
                    // Every loop has read far more often than the one time that something came.
                    ClrObject receiver = Assert.Single(dump.Objects("DumpMiner.Corpus.Scenarios.Weighbridges.WeightReceiver"));
                    int[] reads = receiver.ReadObjectField("_reads").AsArray().ReadValues<int>(0, facts["loops"]!.GetValue<int>())!;
                    Assert.Equal(4, reads.Length);
                    Assert.All(reads, static r => Assert.InRange(r, 1_001, int.MaxValue));
                    Assert.Equal(facts["bytes"]!.GetValue<long>(), receiver.ReadField<long>("_bytes"));
                    Assert.Equal(16, facts["bytes"]!.GetValue<long>());
                    break;
                }

            case "native-waits":
                {
                    // Each acceptor is in the operating system's accept: a runtime frame for the call into native code is innermost.
                    ClrThread[] threads = [.. facts["waitingThreads"]!.AsArray().Select(t => dump.Thread(t!.GetValue<int>()))];
                    Assert.Equal(3, threads.Length);
                    Assert.All(threads, t =>
                    {
                        Assert.Equal(ClrStackFrameKind.Runtime, ThreadWalk.Frames(t).First().Kind);
                        Assert.Equal(
                            ["System.Net.Sockets.Socket.Accept", facts["waitingMethod"]!.GetValue<string>()],
                            OpenDump.Frames(t).SkipWhile(static f => f != "System.Net.Sockets.Socket.Accept").Take(2));
                    });
                    break;
                }

            case "delegate-kinds":
                {
                    // Each delegate holds the labelled target, other than itself, in _target; one made for a function
                    // pointer holds the function in _methodPtrAux; one of a compiled expression records its
                    // DynamicMethod, which has the name the expression gave it.
                    foreach (JsonNode? held in facts["delegates"]!.AsArray())
                    {
                        ClrObject @delegate = dump.StaticObject(held!["field"]!.GetValue<string>());
                        JsonArray calls = held["calls"]!.AsArray();
                        Assert.Equal(calls.Count, OpenDump.InvocationCount(@delegate));
                        // From .NET 11 the invocation list is an array of structs that each wrap a delegate.
                        bool net11 = @delegate.Type!.GetFieldByName("_invocationList") is null;
                        ClrObject[] entries = calls.Count == 1
                            ? [@delegate]
                            : net11
                                ? [.. Enumerable.Range(0, calls.Count).Select(i => @delegate.ReadObjectField("_helperObject").AsArray().GetStructValue(i).ReadObjectField("Value"))]
                                : [.. Enumerable.Range(0, calls.Count).Select(i => @delegate.ReadObjectField("_invocationList").AsArray().GetObjectValue(i))];
                        foreach ((JsonNode? call, ClrObject entry) in calls.Zip(entries))
                        {
                            ClrObject target = entry.ReadObjectField("_target");
                            Assert.Equal(call!["targetType"]?.GetValue<string>(), target.IsNull || target.Address == entry.Address ? null : target.Type?.DisplayName);
                            if (call["nativeFunction"]?.GetValue<string>() is { } function)
                            {
                                Assert.Equal(function, string.Create(CultureInfo.InvariantCulture, $"0x{entry.ReadField<nuint>("_methodPtrAux"):x}"));
                            }
                            else if (call["dynamic"]!.GetValue<bool>())
                            {
                                ClrObject method = entry.ReadObjectField(net11 ? "_helperObject" : "_methodBase");
                                // ClrMD may not know that _name is a string (.NET 10 on Windows), so it is read as an object.
                                string? name = method.TryReadObjectField("_name", out ClrObject text) && text.Type?.IsString == true ? text.AsString() : null;
                                Assert.Equal(("System.Reflection.Emit.DynamicMethod", call["method"]!.GetValue<string>()), (method.Type?.DisplayName, name));
                            }
                        }
                    }

                    break;
                }

            case "in-flight-work-set":
                {
                    var run = facts["thread"]!;
                    var thread = dump.Thread(run["managedThreadId"]!.GetValue<int>());
                    Assert.Contains(run["method"]!.GetValue<string>(), OpenDump.Frames(thread));

                    // The pages are most of the heap, and only the reconciliation's stack holds them.
                    int pages = facts["pages"]!.GetValue<int>();
                    string pageType = facts["pageType"]!.GetValue<string>();
                    Assert.Equal(pages, dump.Objects(pageType).Count());
                    Assert.All(dump.ReferrerTypes(pageType), t => Assert.Equal($"{pageType}[]", t.DisplayName));
                    AssertOnlyStackHolds(dump, $"{pageType}[]");
                    long pageBytes = (long)pages * facts["pageBytes"]!.GetValue<int>();
                    long heapBytes = dump.Heap.EnumerateObjects().Where(o => o.IsValid && !o.IsFree).Sum(o => (long)o.Size);
                    Assert.True(pageBytes * 2 > heapBytes, $"the pages take {pageBytes:N0} of {heapBytes:N0} heap bytes");
                    break;
                }

            case "live-calls":
                {
                    // Both threads hold the switchboard, and nothing else does.
                    string holder = facts["holderType"]!.GetValue<string>();
                    ClrObject switchboard = Assert.Single(dump.Objects(holder));
                    ClrThread[] threads = [.. facts["threads"]!.AsArray().Select(t => dump.Thread(t!.GetValue<int>()))];
                    Assert.All(threads, t => Assert.Contains(t.EnumerateStackRoots(), r => r.Object.Address == switchboard.Address || r.Object.Type?.DisplayName?.Contains("DisplayClass", StringComparison.Ordinal) == true));
                    Assert.DoesNotContain(dump.Runtime.EnumerateHandles(), h => h.Object.Address == switchboard.Address);

                    // The transcripts are most of the heap.
                    var (callType, field) = OpenDump.SplitMember(facts["heldBy"]!.GetValue<string>());
                    ClrObject[] calls = [.. dump.Objects(callType)];
                    Assert.Equal(facts["calls"]!.GetValue<int>(), calls.Length);
                    Assert.All(calls, c => Assert.Equal("System.Text.StringBuilder", c.ReadObjectField(field).Type?.DisplayName));
                    Assert.Equal(calls.Length, switchboard.ReadObjectField(OpenDump.SplitMember(facts["heldIn"]!.GetValue<string>()).Member).AsArray().Length);
                    long text = 2L * calls.Length * facts["characters"]!.GetValue<int>();
                    long heapBytes = dump.Heap.EnumerateObjects().Where(o => o.IsValid && !o.IsFree).Sum(o => (long)o.Size);
                    Assert.True(text * 2 > heapBytes, $"the transcripts take {text:N0} of {heapBytes:N0} heap bytes");
                    break;
                }

            case "event-streams-left" or "event-streams-read":
                {
                    // Each table has a channel for those that still wait and for the others, and those have no read that waits.
                    int watching = facts["watching"]!.GetValue<int>();
                    int others = facts["others"]!.GetValue<int>();
                    var (listenerType, updates) = OpenDump.SplitMember(facts["channelIn"]!.GetValue<string>());
                    ClrObject[] boards = [.. dump.Objects(listenerType).Select(l => Property(l, updates))];
                    ClrObject[] tablets = [.. dump.Objects($"{dump.StaticObject(facts["outboxesIn"]!.GetValue<string>()).Type!.DisplayName}+Node").Select(static n => n.ReadObjectField("_value").ReadObjectField("_parent"))];
                    Assert.All((ClrObject[][])[boards, tablets], channels =>
                    {
                        Assert.Equal(watching + others, channels.Length);
                        Assert.Equal(watching, channels.Count(ClrChannels.HasWaitingReader));
                        Assert.All(channels, static c => Assert.False(ClrChannels.IsCompleted(c)));
                    });
                    break;
                }

            case "kept-parts":
                {
                    // The document is most of the heap, and one element of it is all that the leaflet keeps.
                    ClrObject[] elements = [.. dump.Objects("System.Xml.Linq.XElement")];
                    Assert.Equal((facts["parts"]!.GetValue<int>() * 3) + facts["sections"]!.GetValue<int>() + 2, elements.Length);
                    var (leafletType, address) = OpenDump.SplitMember(facts["documentIn"]!.GetValue<string>());
                    Assert.Contains(Property(Assert.Single(dump.Objects(leafletType)), address).Address, elements.Select(static e => e.Address));

                    string[] texts = [.. dump.Objects("System.String").Select(static s => s.AsString(100)!)];
                    Assert.All(facts["places"]!.AsObject(), place => Assert.Single(texts, $"kept by a part: {place.Key}"));
                    break;
                }

            case "unobserved-task-exception":
                {
                    // The kept sends: faulted, with the labelled exception, and not observed.
                    var kept = TaskFaults(dump.StaticObject(facts["keptIn"]!.GetValue<string>()));
                    Assert.Equal(facts["keptFaulted"]!.GetValue<int>(), kept.Count);
                    Assert.All(kept, f => Assert.Equal((true, false, facts["exceptionType"]!.GetValue<string>()), (f.Faulted, f.Handled, f.ExceptionType)));

                    // A call that runtime async ran keeps no method once it faulted, only its task.
                    IEnumerable<ClrObject> calls = corpusCase.RuntimeAsync
                        ? dump.AllObjects().Where(static o => o is { IsValid: true, Type: { } type } && ClrTasks.IsRuntimeAsyncTask(type) && TaskFault(o).Faulted)
                        : dump.AsyncCalls(facts["faultedMethod"]!.GetValue<string>());
                    Assert.Equal(facts["keptFaulted"]!.GetValue<int>() + facts["droppedFaulted"]!.GetValue<int>(), calls.Count());
                    break;
                }

            case "observed-task-failures":
                {
                    var attempts = TaskFaults(dump.StaticObject(facts["attemptsIn"]!.GetValue<string>()));
                    Assert.Equal(facts["observedFaulted"]!.GetValue<int>(), attempts.Count(f => f is { Faulted: true, Handled: true }));
                    Assert.Equal(facts["canceled"]!.GetValue<int>(), attempts.Count(f => f is { Faulted: false, ExceptionType: null }));
                    Assert.DoesNotContain(attempts, f => f is { Faulted: true, Handled: false });

                    // The near misses: pending WhenAll tasks keep faulted tasks whose exceptions nothing has observed yet. One
                    // keeps its single faulted task, one keeps its two faulted tasks in a list, and the one with results
                    // keeps every task it waits for in an array.
                    (bool, bool, string?) refused = (true, false, typeof(InvalidOperationException).FullName);
                    ClrObject batch = dump.StaticObject(facts["pendingBatch"]!.GetValue<string>());
                    ClrObject retries = dump.StaticObject(facts["pendingRetries"]!.GetValue<string>());
                    ClrObject counts = dump.StaticObject(facts["pendingCounts"]!.GetValue<string>());
                    Assert.All([batch, retries, counts], b => Assert.Equal(0, b.ReadField<int>("m_stateFlags") & TaskCompleted));
                    string keptIn = dump.RuntimeMajorVersion >= 9 ? "m_stateObject" : "_failedOrCanceled";
                    Assert.Equal(refused, TaskFault(batch.ReadObjectField(keptIn)));
                    Assert.Equal([refused, refused], TaskFaults(retries.ReadObjectField(keptIn)));
                    ClrArray waited = counts.ReadObjectField("m_tasks").AsArray();
                    Assert.Equal([refused, (false, false, null)], Enumerable.Range(0, waited.Length).Select(i => TaskFault(waited.GetObjectValue(i))));
                    Assert.Equal(4, facts["heldByPendingBatches"]!.GetValue<int>());
                    break;
                }

            case "timer-leak":
            case "timer-leak-callbacks":
            case "timer-leak-kinds":
            case "timer-leak-loops":
            case "ui-timer-leak":
                {
                    // A full garbage collection ran before the dump, so only the timers keep these objects alive, but for the
                    // parts of a screen that is still open.
                    int open = facts["openOfEach"]?.GetValue<int>() ?? 0;
                    foreach (string group in facts.Select(static fact => fact.Key).Where(static key => key.EndsWith("Callback", StringComparison.Ordinal)).Select(static key => key[..^"Callback".Length]))
                    {
                        Assert.Equal(facts[$"{group}s"]!.GetValue<int>() + open, dump.Objects(facts[$"{group}Type"]!.GetValue<string>()).Count());
                    }

                    break;
                }

            case "dropped-time-outs" or "dropped-workers" or "work-in-progress":
                {
                    // A full garbage collection ran before the dump, so what is there is alive.
                    int clips = facts["clips"]!.GetValue<int>();
                    int running = clips - facts["completedClips"]!.GetValue<int>();
                    Assert.Equal(clips, dump.Objects(facts["clipType"]!.GetValue<string>()).Count());
                    int threads = facts["threads"]!.GetValue<int>();
                    Assert.Equal(threads, dump.Objects(facts["sessionType"]!.GetValue<string>()).Count());
                    Assert.Equal(threads, dump.Runtime.Threads.Count(static t => OpenDump.Frames(t).Contains("DumpMiner.Corpus.Scenarios.Studio.CameraSession.Listen")));

                    // A program that uses neither class has not made its list.
                    Assert.Equal(running, clips == 0 ? 0 : dump.StaticObject(facts["runningClips"]!.GetValue<string>()).ReadField<int>("_size"));
                    Assert.Equal(threads - facts["replacedSessions"]!.GetValue<int>(), threads == 0 ? 0 : TableEntries(dump.StaticObject(facts["sessions"]!.GetValue<string>())).Count());
                    break;
                }

            case "repeating-work-in-use":
                {
                    foreach ((string type, string count) in new[]
                        {
                            ("probeType", "probes"), ("watchType", "watches"), ("pollType", "polls"), ("viewType", "views"), ("lineType", "lines"), ("receiptType", "receipts"),
                            ("leaseType", "leases"),
                        })
                    {
                        Assert.Equal(facts[count]!.GetValue<int>(), dump.Objects(facts[type]!.GetValue<string>()).Count());
                    }

                    // What ends them is in static fields, and the host's task, which awaits its probes, is one that has not finished.
                    const int Completed = 0x1600000;
                    Assert.Equal(0, dump.StaticObject(facts["probesAwaitedBy"]!.GetValue<string>()).ReadField<int>("m_stateFlags") & Completed);
                    Assert.Equal(facts["watches"]!.GetValue<int>(), dump.StaticObject(facts["watchesIn"]!.GetValue<string>()).ReadField<int>("_size"));
                    Assert.Equal(facts["views"]!.GetValue<int>(), dump.StaticObject(facts["viewsIn"]!.GetValue<string>()).ReadField<int>("_size"));
                    Assert.Equal(facts["lines"]!.GetValue<int>(), dump.StaticObject(facts["linesIn"]!.GetValue<string>()).ReadField<int>("_count"));
                    break;
                }

            case "outlived-timers" or "stopped-timers":
                {
                    // Only the timers still keep the holds that were paid for, and a stopped timer keeps none.
                    int open = facts["open"]!.GetValue<int>();
                    ClrObject[] holds = [.. dump.Objects(facts["type"]!.GetValue<string>())];
                    Assert.Equal(open + (corpusCase.Scenario == "outlived-timers" ? facts["paid"]!.GetValue<int>() : 0), holds.Length);
                    Assert.All(holds, static h => Assert.False(h.ReadObjectField("_expiry").ReadObjectField("_timer").ReadObjectField("_timer").ReadField<bool>("_canceled")));
                    ClrArray perLock = dump.StaticObject(facts["table"]!.GetValue<string>()).ReadObjectField("_tables").ReadObjectField("_countPerLock").AsArray();
                    Assert.Equal(open, perLock.ReadValues<int>(0, perLock.Length)!.Sum());
                    break;
                }

            case "timers-in-use":
                {
                    // The pinned watchers are all the watchers left: the ones closed after use were collected.
                    int pinned = facts["pinned"]!.GetValue<int>();
                    Assert.Equal(pinned, dump.StaticObject(facts["pinnedIn"]!.GetValue<string>()).ReadField<int>("_size"));
                    Assert.Equal(pinned, dump.Objects(facts["watcherType"]!.GetValue<string>()).Count());
                    Assert.Equal(facts["reminders"]!.GetValue<int>(), dump.Objects(facts["reminderType"]!.GetValue<string>()).Count());
                    Assert.Equal(facts["janitors"]!.GetValue<int>(), dump.StaticObject(facts["janitorsIn"]!.GetValue<string>()).ReadField<int>("_size"));
                    Assert.Equal(facts["connections"]!.GetValue<int>(), dump.StaticObject(facts["connectionsIn"]!.GetValue<string>()).ReadField<int>("_size"));

                    // The schedulers keep the timers; the jobs and folders are still alive through their callbacks.
                    int jobs = facts["jobs"]!.GetValue<int>();
                    Assert.Equal(jobs, dump.StaticObject(facts["jobTimersIn"]!.GetValue<string>()).ReadField<int>("_size"));
                    Assert.Equal(jobs, dump.Objects(facts["jobType"]!.GetValue<string>()).Count());
                    int syncs = facts["syncs"]!.GetValue<int>();
                    Assert.Equal(syncs, dump.StaticObject(facts["syncTimersIn"]!.GetValue<string>()).ReadField<int>("_size"));
                    Assert.Equal(syncs, dump.Objects(facts["syncType"]!.GetValue<string>()).Count());
                    Assert.Single(dump.Objects(facts["feedReaderType"]!.GetValue<string>()));

                    // Dropped, but the registry keeps the jobs' timers and the bus the relays' callbacks.
                    int cleanups = facts["cleanups"]!.GetValue<int>();
                    Assert.Equal(cleanups, dump.StaticObject(facts["cleanupTimersIn"]!.GetValue<string>()).ReadField<int>("_size"));
                    Assert.Equal(cleanups, dump.Objects(facts["cleanupType"]!.GetValue<string>()).Count());
                    int relays = facts["relays"]!.GetValue<int>();
                    Assert.Equal(relays, dump.StaticObject(facts["relayCallbacksIn"]!.GetValue<string>()).ReadField<int>("_size"));
                    Assert.Equal(relays, dump.Objects(facts["relayType"]!.GetValue<string>()).Count());
                    Assert.True(dump.StaticObject(facts["tailerIn"]!.GetValue<string>()).IsValid);
                    break;
                }

            case "http-client-per-request-plain":
                {
                    // The process never loaded the type of a handler's client certificates.
                    Assert.All(dump.Runtime.EnumerateModules(), m => Assert.Null(m.GetTypeByName("System.Security.Cryptography.X509Certificates.X509CertificateCollection")));
                    // A client for each request, never disposed.
                    var stock = HttpPools(dump)[facts["stockOrigin"]!.GetValue<string>()].DistinctBy(p => p.Manager.Address).ToList();
                    Assert.Equal(facts["stockDropped"]!.GetValue<int>() + facts["stockInUse"]!.GetValue<int>(), stock.Count);
                    Assert.All(stock, p => Assert.True(IsYoung(p.ManagerGeneration) && !p.Disposed));
                    var sales = HttpPools(dump)[facts["salesOrigin"]!.GetValue<string>()].DistinctBy(p => p.Manager.Address).ToList();
                    Assert.Equal(facts["salesDropped"]!.GetValue<int>() + facts["salesInUse"]!.GetValue<int>(), sales.Count);
                    Assert.All(sales, p => Assert.True(IsYoung(p.ManagerGeneration) && !p.Disposed));
                    break;
                }

            case "http-client-per-request":
                {
                    // Each request's handler has a pool of its own. The two collections ran before the handlers that were
                    // disposed were made, so those are young.
                    var pools = HttpPools(dump);
                    string[] undisposed = [facts["ledgerOrigin"]!.GetValue<string>(), facts["auditOrigin"]!.GetValue<string>()];
                    Assert.All(pools.Where(p => !undisposed.Contains(p.Key)).SelectMany(p => p.Value), p => Assert.True(IsYoung(p.ManagerGeneration), $"{p.ManagerGeneration}"));

                    // The service set its cookie in every handler that got an answer. The price history's shared handler
                    // is in use too.
                    var quotes = Handlers(pools[facts["quotesOrigin"]!.GetValue<string>()], facts["quotesDropped"]!.GetValue<int>(), facts["quotesInUse"]!.GetValue<int>());
                    Assert.Equal(facts["quotesDropped"]!.GetValue<int>(), quotes.Count(p => p.Disposed && p.Settings.ReadObjectField("_cookieContainer") is { IsNull: false } cookies && cookies.ReadField<int>("m_count") == 1));

                    // The rates go through the proxy (HttpConnectionKind.Proxy), whose address in the dump carries its user.
                    var rates = Handlers(pools[$"proxy {facts["ratesProxyOrigin"]}"], facts["ratesDropped"]!.GetValue<int>(), facts["ratesInUse"]!.GetValue<int>());
                    Assert.All(rates, p => Assert.Equal(2, p.Kind));
                    Assert.All(rates, p => Assert.Contains($"//{facts["ratesProxyUser"]}:", StringField(p.Pool.ReadObjectField("_proxyUri"), "_string"), StringComparison.Ordinal));

                    // New credentials of one account and a new certificate collection for each handler, with the same
                    // certificate; the certificate callback is HttpClientHandler's own, on the program's class that derives from it.
                    ClrObject[] credentials = [.. rates.Select(p => p.Settings.ReadObjectField("_credentials"))];
                    Assert.All(credentials, c => Assert.Equal(facts["ratesAccount"]!.GetValue<string>(), StringField(c, "_userName")));
                    Assert.Equal(rates.Count, credentials.DistinctBy(c => c.Address).Count());
                    ClrObject[] collections = [.. rates.Select(p => p.Settings.ReadObjectField("_sslOptions").ReadObjectField("<ClientCertificates>k__BackingField"))];
                    Assert.Equal(rates.Count, collections.DistinctBy(c => c.Address).Count());
                    Assert.Single(collections.Select(c => c.ReadObjectField("_list").ReadObjectField("_items").AsArray().GetObjectValue(0).Address).Distinct());
                    ClrType callback = Assert.Single(rates.Select(p => p.Settings.ReadObjectField("_sslOptions").ReadObjectField("<LocalCertificateSelectionCallback>k__BackingField").ReadObjectField("_target").Type!).Distinct());
                    Assert.EndsWith("+ServiceAccountHandler", callback.DisplayName, StringComparison.Ordinal);
                    Assert.Equal("System.Net.Http.HttpClientHandler", callback.BaseType?.DisplayName);

                    // The entries' clients were never disposed. Each pool reads ahead on its idle connection to notice when the
                    // server closes it (status Started), and HttpClientHandler's own certificate callback, in the pool's
                    // settings, leads back to the dropped client's handler, which the collections promoted to generation 2.
                    var ledger = pools[facts["ledgerOrigin"]!.GetValue<string>()].DistinctBy(p => p.Manager.Address).ToList();
                    int entries = facts["ledgerDropped"]!.GetValue<int>();
                    Assert.Equal(entries + facts["ledgerInUse"]!.GetValue<int>(), ledger.Count);
                    Assert.DoesNotContain(ledger, p => p.Disposed);
                    HashSet<ulong> ledgerManagers = [.. ledger.Select(p => p.Manager.Address)];
                    Assert.Equal(entries, dump.Objects("System.Net.Http.HttpConnection").Count(c =>
                        ledgerManagers.Contains(c.ReadObjectField("_pool").ReadObjectField("_poolManager").Address) && c.ReadField<int>("_readAheadTaskStatus") == 1));
                    Assert.All(ledger, p =>
                    {
                        ClrObject handler = p.Settings.ReadObjectField("_sslOptions").ReadObjectField("<LocalCertificateSelectionCallback>k__BackingField").ReadObjectField("_target");
                        Assert.Equal("System.Net.Http.HttpClientHandler", handler.Type?.DisplayName);
                        Assert.Equal(p.Manager.Address, Manager(handler.ReadObjectField("_underlyingHandler")));
                        Assert.Equal(Generation.Generation2, GenerationOf(dump, handler));
                    });

                    // The events' handlers were never disposed either, and their pools read ahead the same way, but nothing
                    // leads back to the handlers: they have no TLS options, so no certificate callback. The collections freed
                    // the ones dropped before them: only the handlers in use, and the ones that the collections promoted to
                    // generation 2 while their requests waited, still have a stage that holds a pool manager.
                    var audit = pools[facts["auditOrigin"]!.GetValue<string>()].DistinctBy(p => p.Manager.Address).ToList();
                    int events = facts["auditDropped"]!.GetValue<int>();
                    int longLived = facts["auditLongLived"]!.GetValue<int>();
                    Assert.Equal(events + facts["auditInUse"]!.GetValue<int>(), audit.Count);
                    Assert.DoesNotContain(audit, p => p.Disposed);
                    HashSet<ulong> auditManagers = [.. audit.Select(p => p.Manager.Address)];
                    HashSet<ulong> readingAhead = [.. dump.Objects("System.Net.Http.HttpConnection")
                        .Where(c => c.ReadField<int>("_readAheadTaskStatus") == 1)
                        .Select(c => c.ReadObjectField("_pool").ReadObjectField("_poolManager").Address)
                        .Where(auditManagers.Contains)];
                    Assert.Equal(events, readingAhead.Count);
                    Assert.All(audit, p => Assert.True(p.Settings.ReadObjectField("_sslOptions").IsNull));
                    ClrObject[] stages = [.. dump.Objects("System.Net.Http.HttpConnectionHandler").Where(h => auditManagers.Contains(h.ReadObjectField("_poolManager").Address))];
                    Assert.Equal(facts["auditInUse"]!.GetValue<int>() + longLived, stages.Length);
                    Assert.Equal(longLived, stages.Count(h => readingAhead.Contains(h.ReadObjectField("_poolManager").Address) && GenerationOf(dump, h) == Generation.Generation2));

                    // The charges are HTTPS (HttpConnectionKind.Https): the refused ones failed, the others wait for a TLS handshake.
                    var payments = Handlers(pools[facts["paymentsOrigin"]!.GetValue<string>()], facts["paymentsDropped"]!.GetValue<int>(), facts["paymentsInUse"]!.GetValue<int>());
                    Assert.All(payments, p => Assert.Equal(1, p.Kind));
                    break;
                }

            case "grpc-channel-per-call":
                {
                    // One pool with one idle HTTP/2 connection for each channel and client, apart from the calls that wait
                    // and the connections of the disposed ones. The undisposed channels live, though the collections ran.
                    var pools = HttpPools(dump);
                    var origins = facts["droppedClients"]!.AsArray().Select(d => (Pools: pools[d!["origin"]!.GetValue<string>()].DistinctBy(p => p.Manager.Address).ToList(), Facts: d)).ToList();
                    Assert.All(origins, o => Assert.Equal(o.Facts["count"]!.GetValue<int>() + o.Facts["inUse"]!.GetValue<int>(), o.Pools.Count));
                    int[] disposed = [.. origins.Select(static o => o.Pools.Count(static p => p.Disposed))];
                    Assert.Equal([0, origins[1].Facts["count"]!.GetValue<int>(), 0], disposed);
                    Assert.All(origins[0].Pools.Concat(origins[2].Pools), p => Assert.Equal(1, p.Pool.ReadField<int>("_associatedHttp2ConnectionCount")));
                    HashSet<ulong> tracking = [.. origins[0].Pools.Select(static p => p.Manager.Address)];
                    ClrObject[] requests = [.. dump.Objects("System.Net.Http.Http2Connection").Where(c => tracking.Contains(c.ReadObjectField("_pool").ReadObjectField("_poolManager").Address))];
                    Assert.Equal(tracking.Count, requests.Length);
                    Assert.All(requests, static c => Assert.Equal(0u, c.ReadField<uint>("_streamsInUse")));
                    Assert.Equal(tracking.Count + origins[1].Pools.Count, dump.Objects("Grpc.Net.Client.GrpcChannel").Count());
                    break;
                }

            case "grpc-channels-in-use":
                {
                    var pools = HttpPools(dump);
                    int Handlers(string origin) => pools[facts[origin]!.GetValue<string>()].DistinctBy(p => p.Manager.Address).Count();
                    Assert.Equal(
                        (1, facts["depots"]!.GetValue<int>(), facts["printers"]!.GetValue<int>(), facts["watched"]!.GetValue<int>()),
                        (Handlers("sharedOrigin"), Handlers("depotsOrigin"), Handlers("labelsOrigin"), Handlers("eventsOrigin")));

                    // Each event stream is a request that its connection still serves, though nothing else keeps its printer.
                    HashSet<ulong> watched = [.. pools[facts["eventsOrigin"]!.GetValue<string>()].Select(static p => p.Pool.Address)];
                    Assert.All(dump.Objects("System.Net.Http.Http2Connection").Where(c => watched.Contains(c.ReadObjectField("_pool").Address)), static c => Assert.Equal(1u, c.ReadField<uint>("_streamsInUse")));
                    break;
                }

            case "http-clients-lost-keys" or "http-clients-by-name":
                {
                    // Each entry of the table has a client with a pool of its own, and as many keys differ as there are partners.
                    int clients = facts["clients"]!.GetValue<int>();
                    ClrObject table = dump.StaticObject(facts["table"]!.GetValue<string>());
                    ClrObject[] keys = [.. dump.Objects($"{table.Type!.DisplayName}+Node").Select(static n => n.ReadObjectField("_key"))];
                    Assert.Equal(clients, keys.Length);
                    Assert.Equal(facts["partners"]!.GetValue<int>(), keys.Select(static k => k.Type!.IsString ? k.AsString() : Property(k, "Name").AsString()).Distinct().Count());
                    List<HttpPoolFacts> pools = HttpPools(dump)[facts["origin"]!.GetValue<string>()];
                    Assert.Equal(clients, pools.DistinctBy(static p => p.Manager.Address).Count());
                    Assert.All(pools, static p => Assert.False(p.Disposed));
                    break;
                }

            case "http-connections-held" or "http-connections-busy":
                {
                    // All connections that the one pool may have are taken, and the other calls wait.
                    int connections = facts["connections"]!.GetValue<int>();
                    ClrObject pool = Assert.Single(HttpPools(dump)[facts["origin"]!.GetValue<string>()]).Pool;
                    Assert.Equal(connections, pool.ReadField<int>("_maxHttp11Connections"));
                    Assert.Equal(connections, pool.ReadField<int>("_associatedHttp11ConnectionCount"));

                    bool held = corpusCase.Scenario == "http-connections-held";
                    ClrObject[] calls = [.. ListItems(dump.StaticObject("DumpMiner.Corpus.Scenarios.OutsideWaitsScenario.Running"))];
                    Assert.Equal(facts["waiting"]!.GetValue<int>() + (held ? 0 : connections), calls.Count(static c => (c.ReadField<int>("m_stateFlags") & TaskCompleted) == 0));
                    Assert.Equal(held ? connections : 0, dump.Objects("DumpMiner.Corpus.Scenarios.DeedArchive.Deed").Count());
                    break;
                }

            case "unread-process-output" or "process-output-read":
                {
                    ClrObject[] processes = [.. dump.Objects("System.Diagnostics.Process").Where(static p => !p.ReadObjectField("_standardOutput").IsNull)];
                    Assert.Equal(facts["processes"]!.GetValue<int>(), processes.Length);
                    bool read = corpusCase.Scenario == "process-output-read";
                    Assert.All(processes, p =>
                    {
                        // StreamReadMode: 0 is Undefined, for a stream that nothing has asked for.
                        Assert.False(p.ReadField<bool>("_exited"));
                        Assert.Equal(read, p.ReadField<int>("_outputStreamReadMode") != 0);
                    });

                    string[] methods = [.. facts["waitingIn"]!.AsArray().Select(static m => m!.GetValue<string>())];
                    Assert.Single(dump.AsyncCalls(methods[0]));
                    Assert.All(methods[1..], m => Assert.Single(dump.Runtime.Threads, t => OpenDump.Frames(t).Contains(m)));
                    break;
                }

            case "http-clients-used-once" or "http-clients-used-again":
                {
                    // Each client has a pool of its own, whose one connection is open and idle.
                    int clients = facts["clients"]!.GetValue<int>();
                    Assert.Equal(clients, facts["connections"]!.GetValue<int>());
                    ClrObject[] pools = [.. HttpPools(dump)[facts["origin"]!.GetValue<string>()].Select(static p => p.Pool)];
                    Assert.Equal(clients, pools.Length);
                    Assert.All(pools, static p => Assert.Equal((1, false), (p.ReadField<int>("_associatedHttp11ConnectionCount"), p.ReadField<bool>("_disposed"))));
                    Assert.Equal(clients, dump.StaticObject(facts["keptIn"]!.GetValue<string>()).ReadField<int>("_size"));

                    // A client that was used again has not been idle for longer than it was in use.
                    (long Created, long IdleSince)[] connections = [.. dump.Objects("System.Net.Http.HttpConnection")
                        .Select(static c => (c.ReadField<long>("_creationTickCount"), IdleSince(c)))];
                    long last = connections.Max(static c => c.IdleSince);
                    int once = connections.Count(c => last - c.IdleSince >= 1_000 && last - c.IdleSince >= 2 * (c.IdleSince - c.Created));
                    Assert.True(
                        once == (corpusCase.Scenario == "http-clients-used-once" ? clients - 1 : 0),
                        $"{once} of {connections.Length} were used once: {string.Join(", ", connections.Select(c => $"{c.IdleSince - c.Created} ms used and {last - c.IdleSince} ms idle").Distinct())}");
                    break;

                    // A long before .NET 9, and then a long?, which has its value eight bytes after its start, also where the
                    // dump lacks what the runtime says of its fields.
                    static long IdleSince(ClrObject connection)
                    {
                        ClrInstanceField field = connection.Type!.GetFieldByName("_idleSinceTickCount")!;
                        return connection.Type.Heap.Runtime.DataTarget.DataReader.Read<long>(field.GetAddress(connection.Address) + (field.ElementType == ClrElementType.Int64 ? 0 : 8UL));
                    }
                }

            case "http-clients-shared":
                {
                    // One handler each. Concurrent first requests can each make a pool before one is kept, so a handler
                    // may have more than one pool object to an origin.
                    var pools = HttpPools(dump);
                    Assert.Single(pools[facts["catalogOrigin"]!.GetValue<string>()].DistinctBy(p => p.Manager.Address));
                    HttpPoolFacts inventory = Assert.Single(pools[facts["inventoryOrigin"]!.GetValue<string>()].DistinctBy(p => p.Manager.Address));

                    // One handler under a light HttpClient for each request, in use or dropped.
                    ulong handler = dump.Objects("System.Net.Http.SocketsHttpHandler").Single(h => Manager(h) == inventory.Manager.Address).Address;
                    Assert.Equal(facts["sharedRequests"]!.GetValue<int>(), dump.Objects("System.Net.Http.HttpClient").Count(c => c.ReadObjectField("_handler").Address == handler));

                    // The replaced handlers lived through two collections, then were disposed and dropped.
                    var shipping = pools[facts["shippingOrigin"]!.GetValue<string>()].DistinctBy(p => p.Manager.Address).ToList();
                    int rotations = facts["rotations"]!.GetValue<int>();
                    Assert.Equal(rotations + 1, shipping.Count);
                    Assert.Equal(rotations, shipping.Count(p => p.Disposed));
                    Assert.All(shipping, p => Assert.Equal(Generation.Generation2, p.ManagerGeneration));

                    // Every name of IHttpClientFactory got a second handler. The factory disposed the first ones, which no
                    // collection freed since; an expired entry, in use or dropped, still names each rotated handler. They
                    // are young, unless the heap is made of segments, as in the .NET 10 dumps on macOS: there the collection
                    // that freed their clients needed a new segment for the large first generation the scenario asks for,
                    // and moved everything that survived it to generation 2.
                    var gateway = pools[facts["gatewayOrigin"]!.GetValue<string>()].DistinctBy(p => p.Manager.Address).ToList();
                    int names = facts["gatewayNames"]!.GetValue<int>();
                    bool segments = dump.Heap.Segments.Any(static s => s.Kind == GCSegmentKind.Ephemeral);
                    Assert.Equal(2 * names, gateway.Count);
                    Assert.InRange(gateway.Count(p => p.Disposed && (IsYoung(p.ManagerGeneration) || segments)), names, 2 * names);
                    Assert.InRange(dump.Objects("Microsoft.Extensions.Http.ExpiredHandlerTrackingEntry").Count(), names, 2 * names);

                    // Each price stream's handler has a connection that serves the stream's response: not in the pool's stack
                    // of idle ones, a list before .NET 9. The handler is HttpClientHandler, whose certificate callback the pool's settings keep.
                    var prices = pools[facts["pricesOrigin"]!.GetValue<string>()].DistinctBy(p => p.Manager.Address).ToList();
                    Assert.Equal(facts["streams"]!.GetValue<int>(), prices.Count);
                    Assert.All(prices, p =>
                    {
                        Assert.Equal(1, p.Pool.ReadField<int>("_associatedHttp11ConnectionCount"));
                        if (dump.RuntimeMajorVersion >= 9)
                        {
                            Assert.True(p.Pool.ReadObjectField("_http11Connections").ReadObjectField("_head").IsNull);
                        }
                        else
                        {
                            Assert.Equal(0, p.Pool.ReadObjectField("_availableHttp11Connections").ReadField<int>("_size"));
                        }

                        Assert.Equal("System.Net.Http.HttpClientHandler", p.Settings.ReadObjectField("_sslOptions").ReadObjectField("<LocalCertificateSelectionCallback>k__BackingField").ReadObjectField("_target").Type?.DisplayName);
                    });

                    // The routes' handlers are young, and in use.
                    var balancer = pools[facts["balancerOrigin"]!.GetValue<string>()].DistinctBy(p => p.Manager.Address).ToList();
                    Assert.Equal(facts["clusters"]!.GetValue<int>(), balancer.Count);
                    Assert.All(balancer, p => Assert.True(IsYoung(p.ManagerGeneration) && !p.Disposed));

                    // Each subscriber is an origin of its own (HttpConnectionKind.SslProxyTunnel); each handler sends the
                    // proxy CONNECT through a pool of its own (HttpConnectionKind.ProxyConnect), named by the proxy.
                    int webhooks = facts["webhooks"]!.GetValue<int>();
                    Assert.Equal(0, facts["webhooksDelivered"]!.GetValue<int>());
                    var tunnels = pools.Where(p => p.Key.EndsWith(".partner.example:443", StringComparison.Ordinal)).ToList();
                    Assert.Equal(webhooks, tunnels.Count);
                    Assert.All(tunnels, t => Assert.Equal(4, Assert.Single(t.Value.DistinctBy(p => p.Manager.Address)).Kind));
                    var connects = pools[facts["webhookProxyOrigin"]!.GetValue<string>()].DistinctBy(p => p.Manager.Address).ToList();
                    Assert.Equal(webhooks, connects.Count);
                    Assert.All(connects, p => Assert.True(p.Kind == 5 && p.Disposed && IsYoung(p.ManagerGeneration)));

                    // Each WebSocket made a handler that never reuses a connection, and failed to connect.
                    Assert.Equal(0, facts["socketsConnected"]!.GetValue<int>());
                    var sockets = pools[facts["feedOrigin"]!.GetValue<string>()].DistinctBy(p => p.Manager.Address).ToList();
                    Assert.Equal(facts["sockets"]!.GetValue<int>(), sockets.Count);
                    Assert.All(sockets, p => Assert.True(IsYoung(p.ManagerGeneration)));
                    Assert.All(sockets, p => Assert.Equal(0, p.Settings.ReadValueTypeField(p.Settings.Type!.GetFieldByName("_pooledConnectionLifetime")!).ReadField<long>("_ticks")));

                    // The tenants connect as themselves: no two share credentials, a certificate, a context or a callback's object.
                    // The billing service is HTTPS (HttpConnectionKind.Https), so a client certificate is part of how a
                    // connection authenticates; it is down, and every request failed.
                    var billing = pools[facts["billingOrigin"]!.GetValue<string>()].DistinctBy(p => p.Manager.Address).ToList();
                    Assert.Equal(facts["tenants"]!.GetValue<int>() + facts["uploads"]!.GetValue<int>(), billing.Count);
                    Assert.Equal((0, 0), (facts["tenantsBilled"]!.GetValue<int>(), facts["uploadsDone"]!.GetValue<int>()));
                    Assert.All(billing, p => Assert.True(p.Kind == 1 && p.Disposed && IsYoung(p.ManagerGeneration)));
                    ClrObject[] ssl = [.. billing.Select(p => p.Settings.ReadObjectField("_sslOptions")).Where(o => !o.IsNull)];
                    string[] users = [.. billing.Select(p => p.Settings.ReadObjectField("_credentials")).Where(c => !c.IsNull).Select(c => StringField(c, "_userName")!)];
                    ulong[] certificates = [.. ssl.Select(o => o.ReadObjectField("<ClientCertificates>k__BackingField")).Where(c => !c.IsNull).Select(c => c.ReadObjectField("_list").ReadObjectField("_items").AsArray().GetObjectValue(0).Address)];
                    ulong[] contexts = [.. ssl.Select(o => o.ReadObjectField("<ClientCertificateContext>k__BackingField").Address).Where(a => a != 0)];
                    ulong[] selectors = [.. ssl.Select(o => o.ReadObjectField("<LocalCertificateSelectionCallback>k__BackingField")).Where(d => !d.IsNull && d.ReadObjectField("_target").Type?.DisplayName?.StartsWith("System.Net.Http.", StringComparison.Ordinal) == false).Select(d => d.ReadObjectField("_target").Address)];
                    Assert.Equal(facts["tenants"]!.GetValue<int>(), users.Length + certificates.Length + contexts.Length + selectors.Length);
                    Assert.All(new[] { users.Length, certificates.Length, contexts.Length, selectors.Length }, n => Assert.True(n > 0));
                    Assert.Equal(users.Length, users.Distinct().Count());
                    Assert.Equal(certificates.Length, certificates.Distinct().Count());
                    Assert.Equal(contexts.Length, contexts.Distinct().Count());
                    Assert.Equal(selectors.Length, selectors.Distinct().Count());
                    break;
                }

            case "async-hang":
                {
                    // Every waiting call is alive after a full collection, and no thread runs one: they all wait.
                    foreach (string group in facts.Select(static fact => fact.Key).Where(static key => key.EndsWith("Method", StringComparison.Ordinal)).Select(static key => key[..^"Method".Length]))
                    {
                        Assert.Equal(facts[$"{group}Calls"]!.GetValue<int>(), dump.AsyncCalls(facts[$"{group}Method"]!.GetValue<string>()).Count());
                    }

                    Assert.DoesNotContain(dump.Runtime.Threads, t => OpenDump.Frames(t).Any(f => f.StartsWith(Fulfillment, StringComparison.Ordinal)));

                    // Only the waiting calls reference what could end their waits. The records of the forgotten replies
                    // were disposed after the last collection: garbage that is still registered for finalization, with its
                    // finalizer suppressed. Only the records hold the replies' completion sources, and only the completion
                    // sources and the calls their tasks. The completion sources of the pickups, and of the
                    // delivery a notice follows, are held by the closures that the watchers' events call, and the
                    // watchers, which were never started, by the calls.
                    // The render task of the label sheet was never started, and only the sheet and the calls that print
                    // its labels hold it. A state machine keeps its sheet; runtime async does not, as the method no longer
                    // uses it when it waits, so the sheet is gone.
                    Assert.True(facts["noGcRegion"]!.GetValue<bool>());
                    int rpcCalls = facts["rpcCalls"]!.GetValue<int>();
                    string rpcCall = $"{Fulfillment}InventoryRpc+<CallAsync>d__";
                    HashSet<ulong> reachable = Reachable(dump);
                    var records = dump.Objects(facts["disposedType"]!.GetValue<string>()).ToList();
                    Assert.Equal(rpcCalls, records.Count);
                    Assert.DoesNotContain(records, record => reachable.Contains(record.Address));
                    var registered = dump.Heap.EnumerateFinalizableObjects().Select(static o => o.Address).ToHashSet();
                    Assert.All(records, record => Assert.True(registered.Contains(record.Address) && record.Type!.IsFinalizeSuppressed(record.Address)));
                    Assert.Equal(rpcCalls, Holders(dump, "System.Threading.Tasks.TaskCompletionSource<System.String>").Count(h => HeldOnlyBy(h, facts["disposedType"]!.GetValue<string>())));
                    var replies = Holders(dump, "System.Threading.Tasks.Task<System.String>");
                    Assert.Equal(rpcCalls, replies.Count(h => HeldBy(h, rpcCall, "System.Threading.Tasks.TaskCompletionSource<System.String>")));
                    Assert.Equal(facts["pickupCalls"]!.GetValue<int>() + facts["noticeCalls"]!.GetValue<int>(), Holders(dump, "System.Threading.Tasks.TaskCompletionSource<System.String>").Count(h => HeldOnlyBy(h, $"{Fulfillment}CarrierDesk+<>c__DisplayClass")));
                    var watchers = dump.Objects($"{Fulfillment}PickupWatcher").ToList();
                    Assert.Equal(facts["pickupCalls"]!.GetValue<int>(), watchers.Count);
                    Assert.All(watchers, w => Assert.False(w.ReadField<bool>("<Started>k__BackingField")));
                    Assert.All(Holders(dump, $"{Fulfillment}PickupWatcher"), h => Assert.True(HeldOnlyBy(h, $"{Fulfillment}CarrierDesk+<WaitForPickupAsync>d__")));
                    int labelsPerSheet = facts["printCallsPerHolder"]!.GetValue<int>();
                    var renders = dump.Objects("System.Threading.Tasks.Task<System.Byte[]>").ToList();
                    Assert.Equal(facts["printCalls"]!.GetValue<int>() / labelsPerSheet, renders.Count);
                    Assert.All(renders, t => Assert.Equal(0, t.ReadField<int>("m_stateFlags") & TaskStarted));
                    var renderHolders = Holders(dump, "System.Threading.Tasks.Task<System.Byte[]>");
                    Assert.All(renders, t => Assert.Equal(
                        [.. Enumerable.Repeat($"{Fulfillment}LabelPrinter+<PrintAsync>d__", labelsPerSheet), .. corpusCase.RuntimeAsync ? [] : new[] { $"{Fulfillment}LabelSheet" }],
                        renderHolders[t.Address].Select(static h => h!.Contains("+<PrintAsync>d__", StringComparison.Ordinal) ? $"{Fulfillment}LabelPrinter+<PrintAsync>d__" : h).Order(StringComparer.Ordinal)));
                    Assert.All(Holders(dump, $"{Fulfillment}LabelSheet"), sheet => Assert.All(sheet, h => Assert.Matches(@"\+<(ShipAsync|PrintAsync)>d__(\d+>)?$", h)));

                    // The notice's iterator and the first parcel's call await one task, which only they, the notice's
                    // Task.WhenAll and the task's completion source reference.
                    var notice = Assert.Single(dump.AsyncCalls(facts["noticeMethod"]!.GetValue<string>()));
                    Assert.Equal(
                        [$"{Fulfillment}CarrierDesk+<WaitForPickupAsync>d__", $"{Fulfillment}PickupNotice+<FollowAsync>d__", "System.Threading.Tasks.Task<System.String>[]", "System.Threading.Tasks.TaskCompletionSource<System.String>"],
                        replies[notice.ReadObjectField("StateMachine").ReadObjectField("pickup").Address]
                            .Select(static h => Regex.Match(h!, @"[\w.]+\+<\w+>d__").Value is { Length: > 0 } stateMachine ? stateMachine : h)
                            .Distinct()
                            .Order(StringComparer.Ordinal));

                    // Each export's first part kept its gate, and the other parts wait for it.
                    var gates = dump.Objects($"{Fulfillment}ReportExport").Select(static e => e.ReadObjectField("_gate")).ToList();
                    Assert.Equal(facts["exports"]!.GetValue<int>(), gates.Count);
                    Assert.All(gates, g => Assert.Equal(0, g.ReadField<int>("m_currentCount")));
                    Assert.Equal(facts["exportCalls"]!.GetValue<int>(), gates.Sum(static g => AsyncWaiters(g.ReadObjectField("m_asyncHead"))));
                    break;
                }

            case "async-dropped-feeds":
            case "async-live-feeds":
                {
                    // Every call waits, and no thread runs one.
                    Dictionary<string, int> calls = facts["canEnd"] is JsonObject canEnd
                        ? canEnd.ToDictionary(static m => m.Key, static m => m.Value!.GetValue<int>())
                        : facts.Where(static f => f.Key.EndsWith("Method", StringComparison.Ordinal)).ToDictionary(static f => f.Value!.GetValue<string>(), f => facts[f.Key[..^"Method".Length] + "Calls"]!.GetValue<int>());
                    Assert.All(calls, m => Assert.Equal(m.Value, dump.AsyncCalls(m.Key).Count()));
                    Assert.DoesNotContain(dump.Runtime.Threads, t => OpenDump.Frames(t).Any(f => f.StartsWith(Feeds, StringComparison.Ordinal)));

                    // What could end the waits: the writers of the sessions' channels in the publisher's list, those of the
                    // tickers' in the list of feeds, and the acknowledgements that the link expects. The trap keeps them
                    // all, and the defect none.
                    bool live = corpusCase.Scenario == "async-live-feeds";
                    HashSet<ulong> reachable = Reachable(dump);
                    int Expected(string method) => live ? calls[$"{Feeds}{method}"] : 0;
                    ClrObject[] Values(string key, string value) =>
                        [.. dump.Objects($"System.Collections.Concurrent.ConcurrentDictionary<{key}, {value}>+Node").Where(n => reachable.Contains(n.Address)).Select(static n => n.ReadObjectField("_value"))];
                    Assert.Equal(Expected("SessionFeed.WaitForUpdateAsync"), Values("System.String", "System.Collections.Generic.List<System.Threading.Channels.ChannelWriter<System.String>>").Sum(static l => l.ReadField<int>("_size")));
                    Assert.Equal(Expected("PriceTicker.FollowAsync"), dump.StaticObject($"{Feeds}PriceTicker.Feeds").ReadField<int>("_size"));
                    Assert.Equal(Expected("AlarmRelay.RelayAsync"), dump.StaticObject($"{Feeds}AlarmRelay.Devices").ReadField<int>("_size"));
                    Assert.Equal(Expected("DeviceLink.SendAsync"), Values("System.Int32", $"{Feeds}Acknowledgement").Length);
                    if (live)
                    {
                        Assert.Equal(Expected("SocketFeed.ReceiveAsync"), dump.StaticObject($"{Feeds}SocketFeed.s_senders").ReadField<int>("_size"));
                        Assert.Equal(Expected("PipeFeed.ReadFrameAsync"), dump.StaticObject($"{Feeds}PipeFeed.s_writers").ReadField<int>("_size"));
                    }

                    break;
                }

            case "async-method-shapes":
            case "async-composed-waits":
            case "async-forwarded-calls":
                {
                    // Every labelled call is alive after a full collection and waits, and so is every task in flight.
                    Dictionary<string, int> calls = facts["canEnd"]!.AsObject().ToDictionary(static m => m.Key, static m => m.Value!.GetValue<int>());
                    foreach (string group in facts.Select(static f => f.Key).Where(static key => key.EndsWith("Method", StringComparison.Ordinal)).Select(static key => key[..^"Method".Length]))
                    {
                        string method = facts[$"{group}Method"]!.GetValue<string>();
                        calls[method] = calls.GetValueOrDefault(method) + facts[$"{group}Calls"]!.GetValue<int>();
                    }

                    Assert.All(calls, m => Assert.Equal((m.Key, m.Value), (m.Key, dump.AsyncCalls(m.Key).Count())));
                    Assert.All(facts["inFlight"]!.AsObject(), list => Assert.Equal((list.Key, list.Value!.GetValue<int>()), (list.Key, PendingTasks(dump.StaticObject(list.Key)))));

                    // A gate that calls wait for was taken whole, and its list holds a wait for each of them.
                    foreach ((string field, JsonNode? waits) in facts["gates"]!.AsObject())
                    {
                        ClrObject gate = Gate(dump, field);
                        Assert.Equal((0, waits!.GetValue<int>()), (gate.ReadField<int>("m_currentCount"), AsyncWaiters(gate.ReadObjectField("m_asyncHead"))));
                    }

                    break;
                }

            case "async-circles":
                {
                    // Every labelled call is alive after a full collection and waits, and so is every task in flight. The
                    // cache also keeps the loads that completed.
                    int Waiting(string method) => dump.AsyncCalls(method).Count(static c => c.Type!.GetFieldByName("m_stateFlags") is null || (c.ReadField<int>("m_stateFlags") & TaskCompleted) == 0);
                    foreach (JsonNode? circle in facts["circles"]!.AsArray())
                    {
                        string[] methods = [.. circle!["methods"]!.AsArray().Select(static m => m!.GetValue<string>())];
                        Assert.Equal((circle["calls"]!.GetValue<int>(), methods.Length), (methods.Sum(Waiting), methods.Count(m => Waiting(m) > 0)));
                    }

                    Assert.All(facts["canEnd"]!.AsObject(), m => Assert.Equal((m.Key, m.Value!.GetValue<int>()), (m.Key, Waiting(m.Key))));
                    Assert.All(facts["inFlight"]!.AsObject(), list => Assert.Equal((list.Key, list.Value!.GetValue<int>()), (list.Key, PendingTasks(dump.StaticObject(list.Key)))));

                    // The loads that never end are those of the categories that derive from each other, and each awaits the
                    // task that awaits it.
                    ClrObject[] loads =
                    [
                        .. dump.Objects("System.Lazy<System.Threading.Tasks.Task<System.Int32>>")
                            .Select(static l => l.ReadObjectField("_value")).Where(static t => (t.ReadField<int>("m_stateFlags") & TaskCompleted) == 0),
                    ];
                    Assert.Equal(4, loads.Length);
                    Assert.All(loads, load => Assert.Equal(load.Address, AwaitedTask(AwaitedTask(load)).Address));
                    Assert.All(loads, load => Assert.NotEqual(load.Address, AwaitedTask(load).Address));
                    break;
                }

            case "host-start-wait":
                {
                    // No host has started: each start waits, and ApplicationStarted still has its callbacks.
                    int Waiting(string method) => dump.AsyncCalls(method).Count(static c => c.Type!.GetFieldByName("m_stateFlags") is null || (c.ReadField<int>("m_stateFlags") & TaskCompleted) == 0);
                    ClrObject[] lifetimes = [.. dump.Objects("Microsoft.Extensions.Hosting.Internal.ApplicationLifetime")];
                    Assert.Equal((5, 5), (lifetimes.Length, Waiting("Microsoft.Extensions.Hosting.Internal.Host.StartAsync")));
                    Assert.All(lifetimes, static l => Assert.False(l.ReadObjectField("_startedSource").ReadObjectField("_registrations").ReadObjectField("Callbacks").IsNull));
                    Assert.All(facts["startWaits"]!.AsArray(), w => Assert.Equal(1, Waiting(w!["start"]!.GetValue<string>())));
                    Assert.All(facts["canEnd"]!.AsObject(), m => Assert.Equal((m.Key, m.Value!.GetValue<int>()), (m.Key, Waiting(m.Key))));
                    break;
                }

            case "async-stuck-pipeline" or "async-slow-pipeline":
                {
                    const string Belt = "DumpMiner.Corpus.Scenarios.Belts.Belt";
                    bool stuck = corpusCase.Scenario == "async-stuck-pipeline";
                    int Waiting(string method) => dump.AsyncCalls(facts[method]!.GetValue<string>()).Count(static c => c.Type!.GetFieldByName("m_stateFlags") is null || (c.ReadField<int>("m_stateFlags") & TaskCompleted) == 0);
                    Assert.Equal(facts["deliveriesWaiting"]!.GetValue<int>(), Waiting("putMethod"));
                    Assert.Equal(facts["weighingsWaiting"]!.GetValue<int>(), Waiting("weighMethod"));
                    Assert.Single(dump.Objects(Belt));

                    // The questions are still in the writers of the links, or were sent and the readers wait for the answers.
                    ClrObject[] links = [.. ListItems(dump.StaticObject("DumpMiner.Corpus.Scenarios.Belts.ScaleLink.All"))];
                    Assert.Equal(facts["weighingsWaiting"]!.GetValue<int>(), links.Length);
                    Assert.All(links, l => Assert.Equal(stuck, l.ReadObjectField("_writer").ReadField<int>("_charPos") > 0));
                    Assert.All(links, static l => Assert.Equal(0, l.ReadObjectField("_reader").ReadField<int>("_charLen")));
                    break;
                }

            case "async-full-channels":
            case "aspnetcore-dead-worker":
                {
                    // Every labelled call waits, and each named channel is full and lists the write of each call.
                    int Waiting(string method) => dump.AsyncCalls(method).Count(static c => c.Type!.GetFieldByName("m_stateFlags") is null || (c.ReadField<int>("m_stateFlags") & TaskCompleted) == 0);
                    Assert.All(facts["canEnd"]!.AsObject(), m => Assert.Equal((m.Key, m.Value!.GetValue<int>()), (m.Key, Waiting(m.Key) - (m.Key.EndsWith(".VisitAsync", StringComparison.Ordinal) ? 3 : 0))));
                    foreach (JsonNode? channel in facts["channels"]!.AsArray())
                    {
                        string method = channel!["method"]!.GetValue<string>();
                        int calls = channel["calls"]!.GetValue<int>();
                        Assert.Equal((method, calls), (method, Waiting(method)));
                        if (channel["field"]?.GetValue<string>() is not { } field)
                        {
                            continue;
                        }

                        int dot = field.LastIndexOf('.');
                        ClrObject full = Assert.Single(dump.Objects(field[..dot])).ReadObjectField(field[(dot + 1)..]);
                        int writes;
                        ClrObject reads;

                        // The operations that wait are a circle of their own since .NET 10, and in a queue before.
                        if (dump.RuntimeMajorVersion >= 10)
                        {
                            reads = full.ReadObjectField("_blockedReadersHead");
                            ClrObject first = full.ReadObjectField("_blockedWritersHead");
                            writes = 1;
                            for (ClrObject next = Next(first); next.Address != first.Address; next = Next(next))
                            {
                                writes++;
                            }
                        }
                        else
                        {
                            reads = full.ReadObjectField("_blockedReaders").ReadField<int>("_size") == 0 ? default : full.ReadObjectField("_blockedReaders");
                            writes = full.ReadObjectField("_blockedWriters").ReadField<int>("_size");
                        }

                        Assert.Equal((field, calls, full.ReadField<int>("_bufferedCapacity")), (field, writes, full.ReadObjectField("_items").ReadField<int>("_size")));
                        Assert.True(reads.IsNull, $"{field} has no read that waits.");

                        // What read it failed: the exception is on the heap, and nothing threw it again.
                        if (channel["failed"]?.GetValue<string>() is { } failed)
                        {
                            Assert.NotEmpty(dump.Objects(failed));
                        }
                    }

                    Assert.All(facts["inFlight"]?.AsObject() ?? [], list => Assert.Equal((list.Key, list.Value!.GetValue<int>()), (list.Key, PendingTasks(dump.StaticObject(list.Key)))));
                    break;

                    static ClrObject Next(ClrObject write) => write.ReadObjectField("<Next>k__BackingField");
                }

            case "async-waits":
                {
                    // Every wait is still pending.
                    int waits = facts["waits"]!.GetValue<int>();
                    Assert.Equal(facts["reservations"]!.GetValue<int>(), PendingTasks(dump.StaticObject(facts["reservationsIn"]!.GetValue<string>())));
                    Assert.Equal(facts["heartbeats"]!.GetValue<int>(), PendingTasks(dump.StaticObject(facts["heartbeatsIn"]!.GetValue<string>())));
                    Assert.Equal(2 * waits, PendingTasks(dump.StaticObject(facts["quotesIn"]!.GetValue<string>())));
                    Assert.All(facts["waitsIn"]!.AsArray(), list => Assert.Equal(waits, PendingTasks(dump.StaticObject(list!.GetValue<string>()))));
                    Assert.All(facts["gatesIn"]!.AsArray(), list => Assert.Equal(waits, PendingTasks(dump.StaticObject(list!.GetValue<string>()))));

                    // The inspector sleeps, for a second at a time, with the inspection gate's source on its stack, as
                    // the heap graph's scan of the stack finds it.
                    int inspector = facts["inspectorThread"]!.GetValue<int>();
                    Assert.Contains("System.Threading.Thread.Sleep", OpenDump.Frames(dump.Thread(inspector)));
                    ulong inspectorGate = dump.StaticObject(facts["inspectorGate"]!.GetValue<string>()).Address;
                    Assert.Contains(
                        new HeapGraph(dump.Runtime, TestContext.Current.CancellationToken).RootReferences,
                        r => r.Kind == RootKind.Stack && r.Name == HeapGraph.StackRootName(inspector) && r.Object == inspectorGate);
                    Assert.Equal(facts["manifests"]!.GetValue<int>(), PendingTasks(dump.StaticObject(facts["manifestsIn"]!.GetValue<string>())));

                    // The dock's and the ledger's waiting completion sources come after the first 4,096 references of
                    // the array and of the dictionary entries that hold them.
                    ClrArray slots = dump.StaticObject($"{Fulfillment}DockCalendar.Bookings").AsArray();
                    Assert.Equal(waits, Enumerable.Range(0, slots.Length).Count(i => !slots.GetObjectValue(i).IsNull));
                    Assert.All(Enumerable.Range(0, 4096), i => Assert.True(slots.GetObjectValue(i).IsNull));
                    ClrObject claims = dump.StaticObject($"{Fulfillment}ParcelLedger.Claims");
                    ClrArray entries = claims.ReadObjectField("_entries").AsArray();
                    var pending = Enumerable.Range(0, claims.ReadField<int>("_count"))
                        .Where(i => (entries.GetStructValue(i).ReadObjectField("value").ReadObjectField("_task").ReadField<int>("m_stateFlags") & TaskCompleted) == 0)
                        .ToList();
                    Assert.Equal(waits, pending.Count);
                    Assert.All(pending, i => Assert.True(i >= 4096));

                    // Each quote that lost its races keeps the list that Task.WhenAny took its continuation back from:
                    // empty after one race, with only empty slots after more.
                    ClrObject[] lists = [.. ListItems(dump.StaticObject(facts["unansweredIn"]!.GetValue<string>())).Select(static q => q.ReadObjectField("_task").ReadObjectField("m_continuationObject"))];
                    Assert.Equal(facts["unansweredRaces"]!.AsArray().Select(static r => r!.GetValue<int>() - 1), lists.Select(static l => l.ReadField<int>("_size")));
                    Assert.All(lists, static list => Assert.Equal("System.Collections.Generic.List<System.Object>", list.Type?.DisplayName));
                    Assert.All(lists.SelectMany(ListItems), static slot => Assert.True(slot.IsNull));

                    // The dropped pickups are garbage that no collection has freed, and the abandoned courier calls wait
                    // for their finalizers.
                    Assert.True(facts["noGcRegion"]!.GetValue<bool>());
                    HashSet<ulong> reachable = Reachable(dump);
                    var forgotten = dump.AsyncCalls(facts["forgottenCall"]!.GetValue<string>()).ToList();
                    Assert.Equal(facts["forgotten"]!.GetValue<int>(), forgotten.Count);
                    Assert.DoesNotContain(forgotten, box => reachable.Contains(box.Address));
                    var abandoned = dump.Objects(facts["abandonedType"]!.GetValue<string>()).ToList();
                    Assert.Equal(waits, abandoned.Count);
                    Assert.DoesNotContain(abandoned, call => reachable.Contains(call.Address));
                    var finalizable = dump.Heap.EnumerateFinalizableObjects().Select(static o => o.Address).ToHashSet();
                    Assert.All(abandoned, call => Assert.Contains(call.Address, finalizable));
                    break;
                }

            case "aspnetcore-abandoned-requests" or "aspnetcore-followed-requests":
                {
                    // Every request is still served, and Kestrel knows which connections are closed.
                    int requests = facts["requests"]!.GetValue<int>();
                    Assert.Equal(requests, dump.AsyncCalls(facts["method"]!.GetValue<string>()).Count());
                    ClrObject[] served = [.. dump.AllObjects().Where(static o => o.Type?.DisplayName?.StartsWith("Microsoft.AspNetCore.Server.Kestrel.Core.Internal.Http.Http1Connection<", StringComparison.Ordinal) == true && o.ReadField<int>("_requestProcessingStatus") != 0)];
                    Assert.Equal(facts["clientsLeft"]!.GetValue<int>(), served.Count(static c => c.ReadField<bool>("_connectionAborted")));
                    break;
                }

            case "aspnetcore-sync-over-async":
                {
                    // Kestrel runs each request on a pool thread, and the controller blocks that thread on the inventory call.
                    string blockingMethod = facts["blockingMethod"]!.GetValue<string>();
                    Assert.StartsWith(facts["controllerType"]!.GetValue<string>() + ".", blockingMethod, StringComparison.Ordinal);
                    int blocked = dump.Runtime.Threads.Count(t => OpenDump.Frames(t).Contains(blockingMethod));
                    Assert.True(blocked >= facts["minimumBlockedThreads"]!.GetValue<int>(), $"only {blocked} threads are blocked in {blockingMethod}");
                    break;
                }

            case "aspnetcore-slow-dependency":
                {
                    // The async route frees its thread: every request waits as a suspended call, on no thread, for an answer
                    // that the inventory service got the call for and never sends.
                    string controller = facts["controllerType"]!.GetValue<string>();
                    int requests = facts["requests"]!.GetValue<int>();
                    Assert.Equal(requests, facts["callsTheServiceGot"]!.GetValue<int>());
                    Assert.Equal(requests, dump.AsyncCalls($"{controller}.GetAvailabilityAsync").Count());
                    Assert.DoesNotContain(dump.Runtime.Threads, t => OpenDump.Frames(t).Any(f => f.StartsWith(controller + ".", StringComparison.Ordinal)));
                    break;
                }

            case "efcore-captive-context":
                {
                    // The hosted service, a singleton, holds the context that the root scope made for its constructor, and
                    // the context tracks every order the worker exported, with its lines.
                    var (workerType, field) = OpenDump.SplitMember(facts["heldBy"]!.GetValue<string>());
                    ClrObject context = Assert.Single(dump.Objects(workerType)).ReadObjectField(field);
                    Assert.Equal(facts["contextType"]!.GetValue<string>(), context.Type?.DisplayName);
                    Assert.Equal(facts["orders"]!.GetValue<int>(), facts["exported"]!.GetValue<int>());
                    Assert.Equal(RootScope, facts["alsoHeldBy"]!.GetValue<string>());
                    Assert.Contains(RootScopes(dump), scope => ListItems(scope.ReadObjectField("_disposables")).Any(s => s.Address == context.Address));
                    AssertTracks(dump, context, facts);
                    break;
                }

            case "efcore-import-in-progress":
                {
                    // The import's thread waits for the write lock to begin its transaction, before SaveChanges, with every
                    // order added to the context of a scope of its own, which no root scope keeps.
                    JsonObject import = facts["thread"]!.AsObject();
                    IReadOnlyList<string> frames = OpenDump.Frames(dump.Thread(import["managedThreadId"]!.GetValue<int>()));
                    Assert.Contains(import["method"]!.GetValue<string>(), frames);
                    Assert.Contains("Microsoft.Data.Sqlite.SqliteConnection.BeginTransaction", frames);
                    Assert.DoesNotContain(frames, static f => f.Contains("SaveChanges", StringComparison.Ordinal));
                    // Before version 9, the model that Entity Framework Core caches refers to the context it was built with: here
                    // the one that created the database, which was disposed of long ago.
                    ClrObject context = Assert.Single(dump.Objects(facts["contextType"]!.GetValue<string>()), static c => !c.ReadField<bool>("_disposed"));
                    Assert.DoesNotContain(RootScopes(dump), scope => ListItems(scope.ReadObjectField("_disposables")).Any(s => s.Address == context.Address));
                    AssertTracks(dump, context, facts);
                    break;
                }

            case "efcore-reused-contexts" or "efcore-units-of-work":
                {
                    // How many entities each context tracks, by the entries that lead to it.
                    ILookup<string, int> tracked = dump.Objects("Microsoft.EntityFrameworkCore.ChangeTracking.Internal.InternalEntityEntry")
                        .CountBy(static e => Property(Property(e, "StateManager"), "Context").Address)
                        .ToLookup(c => dump.Runtime.Heap.GetObjectType(c.Key)?.DisplayName ?? "", static c => c.Value);
                    JsonArray types = facts["contextTypes"]!.AsArray();
                    Assert.Equal(types.Count, tracked.Count);
                    for (int i = 0; i < types.Count; i++)
                    {
                        int[] entities = [.. tracked[types[i]!.GetValue<string>()].Order()];
                        Assert.Equal(facts["contexts"]![i]!.GetValue<int>(), entities.Length);
                        if (facts["entitiesOfEach"] is { } each)
                        {
                            Assert.All(entities, t => Assert.Equal(each[i]!.GetValue<int>(), t));
                        }
                        else
                        {
                            Assert.All(entities[..^1], t => Assert.Equal(facts["entitiesOfRequest"]!.GetValue<int>(), t));
                            Assert.Equal(facts["entitiesOfChange"]!.GetValue<int>(), entities[^1]);
                        }
                    }

                    break;
                }

            case "runtime-caching-no-expiration" or "runtime-caching-expiring":
                {
                    // Each processor has a store, which a strong handle holds. An entry that does not expire has the last DateTime.
                    ILookup<ulong, ClrObject> stores = dump.Objects(facts["heldByHandles"]!.GetValue<string>()).ToLookup(static s => s.ReadObjectField("_cache").Address);
                    HashSet<ulong> held = [.. dump.Runtime.EnumerateHandles().Where(static h => h.HandleKind == ClrHandleKind.Strong).Select(static h => h.Object.Address)];
                    foreach (JsonNode? label in facts["caches"]!.AsArray())
                    {
                        var (holderType, field) = OpenDump.SplitMember(label!["heldBy"]!.GetValue<string>());
                        ClrObject cache = field == "s_defaultCache"
                            ? dump.StaticObject(label["heldBy"]!.GetValue<string>())
                            : Assert.Single(dump.Objects(holderType)).ReadObjectField(field);
                        Assert.All(stores[cache.Address], s => Assert.Contains(s.Address, held));
                        List<ClrObject> entries =
                        [
                            .. stores[cache.Address].SelectMany(static s =>
                            {
                                ClrArray buckets = s.ReadObjectField("_entries").ReadObjectField("_buckets").AsArray();
                                return Enumerable.Range(0, buckets.Length).Select(i => buckets.GetStructValue(i).ReadObjectField("val")).Where(static e => e.IsValid);
                            }),
                        ];
                        Assert.Equal(label["entries"]!.GetValue<int>(), entries.Count);
                        Assert.Equal(label["editionsTimesTiles"]!.GetValue<int>(), entries.Count);
                        Assert.All(entries, e => Assert.Equal(label["valueType"]!.GetValue<string>(), e.ReadObjectField("_value").Type?.DisplayName));
                        Assert.All(entries, e => Assert.Equal(
                            facts["expire"]!.GetValue<bool>(),
                            (e.ReadValueTypeField("_utcAbsExp").ReadField<ulong>("_dateData") & 0x3FFF_FFFF_FFFF_FFFF) < (ulong)DateTime.MaxValue.Ticks));

                        // The limit is there, and every entry stayed all the same.
                        Assert.Equal(label["limitMegabytes"]!.GetValue<int>(), cache.ReadObjectField("_stats").ReadField<int>("_configCacheMemoryLimitMegabytes"));
                    }

                    break;
                }

            case "assemblies-loaded-again":
                {
                    // As many modules as the process counted, and as many as each of the methods was called.
                    ILookup<string, ClrModule> modules = AssembliesByOrigin(dump.Runtime);
                    JsonNode loaded = facts["loaded"]!;
                    Assert.Equal(loaded["fromBytes"]!.GetValue<int>(), modules["bytes"].Count());
                    Assert.Equal(loaded["fromFile"]!.GetValue<int>(), modules["file"].Count());
                    Assert.Equal(loaded["generated"]!.GetValue<int>(), modules["generated"].Count());
                    JsonArray repeated = facts["repeated"]!.AsArray();
                    Assert.Equal(repeated[0]!["copies"]!.GetValue<int>(), loaded["generated"]!.GetValue<int>());
                    Assert.Equal(repeated[1]!["copies"]!.GetValue<int>(), loaded["fromBytes"]!.GetValue<int>());
                    Assert.Equal(repeated[2]!["copies"]!.GetValue<int>(), loaded["fromFile"]!.GetValue<int>());

                    // What holds the load contexts: the list has a type of each.
                    IEnumerable<ClrObject> held = ListItems(dump.StaticObject(repeated[2]!["heldBy"]!.GetValue<string>()));
                    Assert.Equal(modules["file"].Select(static m => m.Address).Order(), held.Select(static t => t.AsRuntimeType()!.Module.Address).Order());
                    break;
                }

            case "assemblies-in-use":
                {
                    ILookup<string, ClrModule> modules = AssembliesByOrigin(dump.Runtime);
                    Assert.Equal(facts["serializers"]!.GetValue<int>(), modules["generated"].Count());
                    Assert.Equal(facts["formulas"]!.GetValue<int>(), modules["bytes"].Count());
                    Assert.Equal(facts["checkedAndUnloaded"]!.GetValue<int>(), modules["file"].Count());
                    Assert.Equal(0, facts["leftAfterCollection"]!.GetValue<int>());
                    break;
                }

            case "memory-cache-unbounded" or "memory-cache-size-limit":
                {
                    // Each request had a key of its own, so each rendered a page. Without a size limit the cache keeps an entry
                    // for every page; with one, the compaction keeps it at the limit or under.
                    var (holderType, field) = OpenDump.SplitMember(facts["heldBy"]!.GetValue<string>());
                    ClrObject cache = Assert.Single(dump.Objects(holderType)).ReadObjectField(field);
                    Assert.Equal(facts["cacheType"]!.GetValue<string>(), cache.Type?.DisplayName);
                    Assert.Equal(RootScope, facts["alsoHeldBy"]!.GetValue<string>());
                    Assert.Contains(RootScopes(dump), scope => ListItems(scope.ReadObjectField("_disposables")).Any(s => s.Address == cache.Address));
                    int requests = facts["requests"]!.GetValue<int>();
                    Assert.Equal(requests, facts["pagesRendered"]!.GetValue<int>());
                    var entries = dump.Objects("Microsoft.Extensions.Caching.Memory.CacheEntry").Where(e => e.ReadObjectField("_cache").Address == cache.Address).ToList();
                    Assert.Equal(facts["entries"]!.GetValue<int>(), entries.Count);
                    Assert.All(entries, e => Assert.Equal(facts["valueType"]!.GetValue<string>(), e.ReadObjectField("_value").Type?.DisplayName));

                    // MemoryCacheOptions keeps a negative size limit when none is set.
                    long sizeLimit = cache.ReadObjectField("_options").ReadField<long>("_sizeLimit");
                    if (facts["sizeLimit"] is { } limit)
                    {
                        Assert.Equal(limit.GetValue<int>(), sizeLimit);
                        Assert.InRange(entries.Count, 1, (int)sizeLimit);
                    }
                    else
                    {
                        Assert.True(sizeLimit < 0, $"size limit {sizeLimit}");
                        Assert.Equal(requests, entries.Count);
                    }
                    break;
                }

            case "async-lock-leak":
                {
                    // Every waiting call is alive after a full collection and waits. Each gate was taken whole, and its
                    // list holds a wait for each call that waits for it and for each thread that waits on a wait in the
                    // list rather than on the gate's own lock.
                    string[] groups = [.. facts.Select(static fact => fact.Key).Where(static key => key.EndsWith("Method", StringComparison.Ordinal)).Select(static key => key[..^"Method".Length])];
                    foreach (string group in groups)
                    {
                        Assert.Equal(facts[$"{group}Calls"]!.GetValue<int>(), dump.AsyncCalls(facts[$"{group}Method"]!.GetValue<string>()).Count());
                    }

                    int onItsLock = facts["threadOnItsLock"]!.GetValue<int>();
                    List<int> waitingThreads = [];
                    foreach (IGrouping<string, string> field in groups.Where(g => facts[$"{g}Field"] is not null).GroupBy(g => facts[$"{g}Field"]!.GetValue<string>()))
                    {
                        ClrObject gate = Gate(dump, field.Key);
                        int[] threads = [.. (facts["waitingThreads"]![field.Key]?.AsArray() ?? []).Select(static t => t!.GetValue<int>())];
                        int threadsOnItsLock = threads.Count(t => t == onItsLock);
                        Assert.Equal(0, gate.ReadField<int>("m_currentCount"));
                        Assert.Equal(threadsOnItsLock, gate.ReadField<int>("m_waitCount"));
                        Assert.Equal(field.Sum(g => facts[$"{g}Calls"]!.GetValue<int>()) + threads.Length - threadsOnItsLock, AsyncWaiters(gate.ReadObjectField("m_asyncHead")));
                        Assert.All(threads, t => Assert.Contains(OpenDump.Frames(dump.Thread(t)), static f => f.StartsWith("System.Threading.SemaphoreSlim.Wait", StringComparison.Ordinal)));
                        waitingThreads.AddRange(threads);
                    }

                    // The store's host sleeps with the price book on its stack, as the heap graph's scan of the stack
                    // finds it, and no other thread runs code of the store or of the catalog.
                    int host = facts["quoteSleepingThread"]!.GetValue<int>();
                    Assert.Contains("System.Threading.Thread.Sleep", OpenDump.Frames(dump.Thread(host)));
                    ulong prices = Assert.Single(dump.Objects("DumpMiner.Corpus.Scenarios.Storefront.PriceBook")).Address;
                    Assert.Contains(
                        new HeapGraph(dump.Runtime, TestContext.Current.CancellationToken).RootReferences,
                        r => r.Kind == RootKind.Stack && r.Name == HeapGraph.StackRootName(host) && r.Object == prices);
                    Assert.Equal(
                        waitingThreads.Append(host).Order(),
                        dump.Runtime.Threads
                            .Where(static t => OpenDump.Frames(t).Any(static f => f.StartsWith("DumpMiner.Corpus.Scenarios.Storefront.", StringComparison.Ordinal) || f.StartsWith("DumpMiner.UnoptimizedCorpus.CatalogSync.", StringComparison.Ordinal)))
                            .Select(static t => t.ManagedThreadId)
                            .Order());

                    // The rate table's refresh, which holds its gate, awaits a reply that only it references; the
                    // catalog's sync, which holds its gate, is the continuation of a page load that waits for the gate.
                    ClrObject reply = Assert.Single(dump.Objects("System.Threading.Tasks.Task<System.Decimal>"));
                    Assert.True(HeldOnlyBy(Holders(dump, "System.Threading.Tasks.Task<System.Decimal>")[reply.Address], "RateTable+<RefreshAsync>d__"));
                    ClrObject sync = Assert.Single(dump.AsyncCalls("DumpMiner.UnoptimizedCorpus.CatalogSync.SyncAllAsync"));
                    string continuation = corpusCase.RuntimeAsync ? "Next" : "m_continuationObject";
                    Assert.Single(dump.AsyncCalls(facts["loadMethod"]!.GetValue<string>()), load => load.ReadObjectField(continuation).Address == sync.Address);
                    break;
                }

            case "async-busy-locks":
                {
                    // Each gate that calls wait for was taken whole, and its list holds a wait for each of them; no thread
                    // waits on its own lock. These waits are all the tasks the rule checks.
                    (string Gate, int Waits)[] gates =
                    [
                        ($"{Backoffice}QuoteCache._gate", facts["quoteCacheWaits"]!.GetValue<int>()),
                        ($"{Backoffice}ExportThrottle._slots", facts["exportWaits"]!.GetValue<int>()),
                        ($"{Backoffice}JournalWriter._gate", facts["journalWaits"]!.GetValue<int>()),
                        ($"{Backoffice}WorkQueue._ready", facts["workQueueWaits"]!.GetValue<int>()),
                        ($"{Backoffice}Replicator._gate", facts["replicatorWaits"]!.GetValue<int>()),
                        ("DumpMiner.UnoptimizedCorpus.InvoiceArchive._gate", facts["archiveWaits"]!.GetValue<int>()),
                        ($"{Backoffice}Till._gate", facts["tillWaits"]!.GetValue<int>()),
                        ($"{Backoffice}GeneralLedger._gate", facts["ledgerWaits"]!.GetValue<int>()),
                    ];
                    foreach ((string field, int waits) in gates)
                    {
                        ClrObject gate = Gate(dump, field);
                        Assert.Equal((0, 0, waits), (gate.ReadField<int>("m_currentCount"), gate.ReadField<int>("m_waitCount"), AsyncWaiters(gate.ReadObjectField("m_asyncHead"))));
                    }

                    Assert.Equal(facts["checkedTasks"]!.GetValue<int>(), gates.Sum(static g => g.Waits));

                    // The work queue's semaphore counts items, not callers inside a gate: it has no maximum.
                    Assert.Equal(int.MaxValue, Gate(dump, $"{Backoffice}WorkQueue._ready").ReadField<int>("m_maxCount"));

                    // What holds each gate is still pending: the quote cache's refresh, the 4 exports in their slots, the
                    // archive's compaction and the vault's cash count, which wait an hour. The search index's gate was
                    // kept, but nothing waits for it.
                    foreach ((string method, int calls) in new[]
                    {
                        ($"{Backoffice}QuoteCache.RefreshAsync", 1),
                        ($"{Backoffice}ExportThrottle.ExportAsync", facts["exportSlots"]!.GetValue<int>() + facts["exportWaits"]!.GetValue<int>()),
                        ("DumpMiner.UnoptimizedCorpus.InvoiceArchive.CompactAsync", 1),
                        ($"{Backoffice}Vault.CountAsync", 1),
                    })
                    {
                        // Only a call that waits has a continuation, so one that runtime async runs is pending.
                        var waiting = dump.AsyncCalls(method).ToList();
                        Assert.Equal(calls, waiting.Count);
                        Assert.All(waiting.Where(_ => !corpusCase.RuntimeAsync), static box => Assert.Equal(0, box.ReadField<int>("m_stateFlags") & TaskCompleted));
                    }

                    if (corpusCase.RuntimeAsync)
                    {
                        // Runtime async does not use the method's builder.
                        Assert.Single(dump.AsyncCalls($"{Backoffice}GeneralLedger.RecalculateAsync"));
                    }
                    else
                    {
                        // The ledger's recalculation, which holds its gate, is a box of a pooled ValueTask builder, not a
                        // task, and only the delay it awaits references it, but for the box itself.
                        ClrObject recalculation = Assert.Single(
                            dump.AllObjects(),
                            static o => o.Type?.DisplayName is { } name && name.StartsWith("System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder", StringComparison.Ordinal)
                                && name.Contains("GeneralLedger+<RecalculateAsync>d__", StringComparison.Ordinal));
                        Assert.Equal(
                            ["System.Threading.Tasks.Task+DelayPromise"],
                            Holders(dump, recalculation.Type!.DisplayName!)[recalculation.Address].Where(holder => holder != recalculation.Type!.DisplayName));
                    }

                    ClrObject searchGate = Gate(dump, $"{Backoffice}SearchIndex._gate");
                    Assert.Equal((0, 0, true), (searchGate.ReadField<int>("m_currentCount"), searchGate.ReadField<int>("m_waitCount"), searchGate.ReadObjectField("m_asyncHead").IsNull));

                    // The journal's flusher sleeps while it holds the gate; the till's closer holds the till's gate while
                    // it waits for the vault's, as the one thread that waits on the vault's own lock.
                    IReadOnlyList<string> flusher = OpenDump.Frames(dump.Thread(facts["journalFlusher"]!.GetValue<int>()));
                    Assert.Contains("System.Threading.Thread.Sleep", flusher);
                    Assert.Contains($"{Backoffice}JournalWriter.Flush", flusher);
                    IReadOnlyList<string> closer = OpenDump.Frames(dump.Thread(facts["tillCloser"]!.GetValue<int>()));
                    Assert.Contains(closer, static f => f.StartsWith("System.Threading.SemaphoreSlim.Wait", StringComparison.Ordinal));
                    Assert.Equal(
                        [$"{Backoffice}Vault.Deposit", $"{Backoffice}Till.Close"],
                        closer.Where(static f => f.StartsWith(Backoffice, StringComparison.Ordinal)));
                    Assert.Equal(1, Gate(dump, $"{Backoffice}Vault._gate").ReadField<int>("m_waitCount"));
                    break;
                }

            case "profiler-rewritten-il":
            case "profiler-rewritten-il-crash":
                {
                    AssertProfilerRewrittenMethods(dump, facts);
                    if (corpusCase.Scenario == "profiler-rewritten-il-crash")
                    {
                        // The JIT rejected the ReJIT body of RejitBroken on the thread that called it, and nothing caught it.
                        AssertException(dump.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>()).CurrentException, facts);
                        break;
                    }

                    // The program keeps every exception it caught, at the labelled index.
                    ClrArray failures = dump.StaticObject(facts["failuresField"]!.GetValue<string>()).AsArray();
                    var thrown = facts["methods"]!.AsArray().Select(static m => m!["exception"]).OfType<JsonObject>().ToList();
                    Assert.NotEmpty(thrown);
                    foreach (JsonObject exception in thrown)
                    {
                        ClrException caught = failures.GetObjectValue(exception["failureIndex"]!.GetValue<int>()).AsException()!;
                        Assert.Equal(exception["type"]!.GetValue<string>(), caught.Type.DisplayName);
                        Assert.Equal(exception["message"]!.GetValue<string>(), caught.Message);
                    }

                    Assert.Equal(thrown.Count, Enumerable.Range(0, failures.Length).Count(i => !failures.GetObjectValue(i).IsNull));

                    // The waiter waits inside the body that passes an int32 as a string once the wait ends.
                    JsonNode waiter = facts["waiter"]!;
                    IReadOnlyList<string> frames = OpenDump.Frames(dump.Thread(waiter["managedThreadId"]!.GetValue<int>()));
                    int parked = frames.ToList().IndexOf(waiter["method"]!.GetValue<string>());
                    Assert.True(parked > 0, $"The waiter does not run {waiter["method"]}: {string.Join(", ", frames)}.");
                    Assert.Contains("System.Threading.ManualResetEventSlim.Wait", frames.Take(parked));
                    break;
                }

            // HeapQueryTests asks every query of these four and compares the answers. Here a few of the answers are worked out
            // from the objects without DumpMiner's reader, so that a fault of both the labels and the reader shows.
            case "stored-orders":
                {
                    ClrObject orders = dump.StaticObject("DumpMiner.Corpus.Scenarios.Marketplace.Archive.<Current>k__BackingField").ReadObjectField("<Orders>k__BackingField");
                    ClrArray items = orders.ReadObjectField("_items").AsArray();
                    ClrObject[] kept = [.. Enumerable.Range(0, orders.ReadField<int>("_size")).Select(i => items.GetObjectValue(i))];
                    Assert.Equal(QueryAnswer(facts, "status"), kept.Count(static o => o.ReadField<int>("<Status>k__BackingField") == 5));
                    Assert.Equal(QueryAnswer(facts, "tenant"), kept.Count(static o => o.ReadObjectField("<TenantId>k__BackingField") is { IsNull: false } tenant && tenant.AsString() == "south"));
                    Assert.Equal(QueryAnswer(facts, "tenant-null"), kept.Count(static o => o.ReadObjectField("<TenantId>k__BackingField").IsNull));
                    break;
                }

            case "collection-shapes":
                {
                    ClrObject room = dump.StaticObject("DumpMiner.Corpus.Scenarios.Shelves.Stockroom.<Current>k__BackingField");
                    foreach (string field in (string[])["PresizedList", "PresizedStructList", "FullList"])
                    {
                        ClrObject list = room.ReadObjectField(field);
                        int size = list.ReadField<int>("_size");
                        int capacity = list.ReadObjectField("_items").AsArray().Length;
                        Assert.Equal(size * 10 <= capacity, HasQueryRow(facts, "nearly-empty", capacity, size));
                        Assert.Equal(size >= 1_000, HasQueryRow(facts, "many-items", size));
                    }

                    break;
                }

            case "held-objects":
                {
                    ClrObject[] objects = [.. dump.Runtime.Heap.EnumerateObjects().Where(static o => o.IsValid)];
                    Assert.Equal(QueryAnswer(facts, "disposed-by-field"), objects.Count(static o => o.Type!.GetFieldByName("disposedValue") is not null && o.ReadField<bool>("disposedValue")));

                    // The answer is about the texts the desk holds; the program has the text in others too, such as its literal.
                    int texts = objects.Count(static o => o.Type!.IsString && o.AsString(int.MaxValue)!.Contains("Floodgate-7", StringComparison.Ordinal));
                    Assert.InRange(QueryAnswer(facts, "text-inside"), 5, texts - 1);
                    break;
                }

            case "clinic-records":
                {
                    ClrObject[] visits = [.. dump.Runtime.Heap.EnumerateObjects().Where(static o => o is { IsValid: true, Type: { } type } && type.GetFieldByName("<Urgency>k__BackingField") is not null && type.GetFieldByName("_key") is not null)];
                    Assert.Equal(QueryAnswer(facts, "key-in-generic-base"), visits.Length);
                    Assert.Equal(QueryAnswer(facts, "no-notes"), visits.Count(static v => v.ReadObjectField("<Notes>k__BackingField").IsNull));
                    break;
                }

            case "requests-in-flight":
                {
                    ClrObject[] contexts = [.. dump.Runtime.Heap.EnumerateObjects().Where(static o => o is { IsValid: true, Type.Name: "Microsoft.AspNetCore.Http.DefaultHttpContext" })];
                    Assert.Equal(QueryAnswer(facts, "ready-web-requests"), contexts.Count(static c => c.ReadField<bool>("_active")));
                    Assert.True(contexts.Length > QueryAnswer(facts, "ready-web-requests"), "No context of an answered request is left, so nothing tells a query that counts them all from the right one.");
                    break;
                }

            case "imported-order-crash" or "tea-shop":
                {
                    AssertCrashes(dump, facts);
                    JsonNode comparison = facts["crashes"]![0]!["comparison"]!;
                    ClrObject[] orders = [.. dump.Runtime.Heap.EnumerateObjects().Where(o => o is { IsValid: true, Type: { } type } && type.Name == comparison["type"]!.GetValue<string>())];
                    ILookup<bool, int> sources = orders.ToLookup(static o => o.ReadObjectField("<Customer>k__BackingField").IsNull, static o => o.ReadField<int>("<Source>k__BackingField"));
                    int source = Assert.Single(sources[true].Distinct());
                    JsonNode trait = Assert.Single(comparison["traits"]!.AsArray())!;
                    Assert.Equal((comparison["objects"]!.GetValue<int>(), comparison["missing"]!.GetValue<int>()), (orders.Length, sources[true].Count()));
                    Assert.Equal((trait["shared"]!.GetValue<int>(), trait["others"]!.GetValue<int>()), (sources[true].Count(), sources[false].Count(s => s == source)));
                    break;
                }

            case var programs when programs.StartsWith("crash-", StringComparison.Ordinal) || programs.StartsWith("crashed-", StringComparison.Ordinal):
                AssertCrashes(dump, facts);
                break;

            default:
                Assert.Fail($"No label check for scenario '{corpusCase.Scenario}'. Every scenario needs one.");
                break;
        }
    }

    private static void AssertCrashes(OpenDump dump, JsonObject facts) => Assert.All(facts["crashes"]!.AsArray(), crash =>
    {
        ClrException? exception = dump.Thread(crash!["thread"]!["managedThreadId"]!.GetValue<int>()).CurrentException;
        Assert.NotNull(exception);
        Assert.Equal(crash["exceptionType"]!.GetValue<string>(), exception.Type.Name);
    });

    private static JsonNode QueryLabel(JsonObject facts, string name) => facts["queries"]!.AsArray().Single(q => q!["name"]!.GetValue<string>() == name)!["answer"]!;

    private static int QueryAnswer(JsonObject facts, string name) => QueryLabel(facts, name)["count"]!.GetValue<int>();

    private static bool HasQueryRow(JsonObject facts, string name, params int[] values) =>
        QueryLabel(facts, name)["shown"]!.AsArray().Any(row => row!.AsArray().Select(static v => v!["text"]!.GetValue<string>()).SequenceEqual(values.Select(static v => v.ToString(CultureInfo.InvariantCulture))));

    /// <summary>
    /// Asserts what the corpus profiler did to the methods of the profiler-rewritten-il scenarios: each labelled method that
    /// ClrMD lists, which leaves out the ones the runtime never prepared, has its token; each body the profiler set when
    /// the module loaded is in the dump where the profiler put it, and is not the method's IL in the module's file; and
    /// every reference the profiler added lies past the module's own tables.
    /// </summary>
    private static void AssertProfilerRewrittenMethods(OpenDump dump, JsonObject facts)
    {
        ClrType type = dump.Type(facts["type"]!.GetValue<string>())!;
        Assert.NotNull(type);
        using PEReader? image = type.Module.Name is { } file && File.Exists(file) ? new PEReader(File.OpenRead(file)) : null;
        foreach (JsonObject method in facts["methods"]!.AsArray().Select(static m => m!.AsObject()))
        {
            (_, string name) = OpenDump.SplitMember(method["name"]!.GetValue<string>());
            int token = method["token"]!.GetValue<int>();
            if (type.Methods.SingleOrDefault(m => m.Name == name) is { } listed)
            {
                Assert.Equal(token, listed.MetadataToken);
            }

            if (method["ilAddress"]?.GetValue<ulong>() is not { } address)
            {
                continue;
            }

            byte[] body = Convert.FromHexString(method["il"]!.GetValue<string>());
            byte[] read = new byte[body.Length];
            Assert.Equal(body.Length, dump.Runtime.DataTarget.DataReader.Read(address, read));
            Assert.Equal(body, read);
            if (image is null)
            {
                continue;
            }

            // The whole body, header included: a body can break the module's own code only by its header, as one whose
            // maximum stack is too small does.
            MetadataReader metadata = image.GetMetadataReader();
            MethodDefinition definition = metadata.GetMethodDefinition(MetadataTokens.MethodDefinitionHandle(token & 0xFFFFFF));
            Assert.Equal(name, metadata.GetString(definition.Name));
            int rva = definition.RelativeVirtualAddress;
            Assert.NotEqual(body, image.GetSectionData(rva).GetContent(0, image.GetMethodBody(rva).Size));
        }

        JsonObject tables = facts["imageTables"]!.AsObject();
        foreach (JsonObject reference in facts["references"]!.AsArray().Select(static r => r!.AsObject()))
        {
            string table = reference["table"]!.GetValue<string>();
            int index = reference["token"]!.GetValue<int>() & 0xFFFFFF;
            Assert.True(
                table == "UserString" ? index >= tables["UserStringHeapBytes"]!.GetValue<int>() : index > tables[table]!.GetValue<int>(),
                $"{table} {reference["name"] ?? reference["value"]} is not past the module's own.");
        }
    }

    /// <summary>The method at the top of a thread's stack, which must be managed code with a method the dump names.</summary>
    private static string RunningMethod(ClrThread thread)
    {
        ClrStackFrame top = ThreadWalk.Frames(thread).First();
        Assert.Equal(ClrStackFrameKind.ManagedMethod, top.Kind);
        return OpenDump.SourceName(Assert.IsType<ClrMethod>(top.Method, exactMatch: false));
    }

    /// <summary>
    /// Asserts that a thread runs managed code inside a regular expression match that <paramref name="method"/> called: every
    /// frame above it is managed, and one is the regular expression engine's. The runtime counts the calls of new code, and a
    /// thread can be stopped where it does so.
    /// </summary>
    private static void AssertInRegexMatch(ClrThread thread, string method)
    {
        ClrStackFrame[] frames = [.. ThreadWalk.Frames(thread)];
        int caller = Array.FindIndex(frames, f => f.Method is { } m && OpenDump.SourceName(m) == method);
        Assert.True(caller > 0, $"Thread {thread.ManagedThreadId} does not run {method}.");
        Assert.All(frames[(frames[0].FrameName == "CallCountingHelperFrame" ? 1 : 0)..caller], static f => Assert.Equal(ClrStackFrameKind.ManagedMethod, f.Kind));
        Assert.Contains(frames[..caller], static f => f.Method?.Type.DisplayName?.StartsWith("System.Text.RegularExpressions.", StringComparison.Ordinal) == true);
    }

    /// <summary>
    /// Checks how far the regular expression runner a thread's frames reference, the one that runs its match, has read.
    /// The runtime reports no runner only where it reports a frame of the engine, or of a compiled expression, inexactly or
    /// not at all, as a frame it stopped outside a safe point, or one whose GC information a Windows heap dump lacks; the
    /// stack report says so.
    /// </summary>
    private static void AssertRunnerRead(CorpusCase corpusCase, ClrThread thread, Action<int> assertEnd)
    {
        if (thread.EnumerateStackRoots().Select(static r => r.Object).FirstOrDefault(static o => o is { IsValid: true, Type: { } type } && ClrMapping.DerivesFrom(type, RegexRunnerType)) is { IsNull: false } runner)
        {
            assertEnd(runner.ReadField<int>("runtextend"));
            return;
        }

        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions with { Symbols = new SymbolStoreOptions { Offline = true } }, TestContext.Current.CancellationToken);
        StackReport report = StackReport.Read(session, thread.ManagedThreadId, new StackOptions { Top = 0 }, TestContext.Current.CancellationToken);
        Assert.True(
            report.Frames?.Items.Any(static f => f.RootsNote is not null && (f.Name.StartsWith("System.Text.RegularExpressions.", StringComparison.Ordinal) || f.Name.StartsWith("DynamicClass.Regex", StringComparison.Ordinal))) == true,
            $"The runtime reports no regular expression runner for thread {thread.ManagedThreadId}, yet reports each frame of its match exactly.");
    }

    /// <summary>Asserts a regular expression's pattern, whether it is compiled, and that its matches have no timeout.</summary>
    private static void AssertRegex(ClrObject regex, string pattern, bool compiled)
    {
        const int Compiled = 0x8;
        Assert.Equal(pattern, StringField(regex, "pattern"));
        Assert.Equal(compiled, (regex.ReadField<int>("roptions") & Compiled) != 0);
        Assert.Equal(Timeout.InfiniteTimeSpan.Ticks, regex.ReadValueTypeField("internalMatchTimeout").ReadField<long>("_ticks"));
    }

    /// <summary>The names (<see cref="OpenDump.HolderName"/>) of the objects that reference each object of <paramref name="typeName"/>, one per reference.</summary>
    private static ILookup<ulong, string?> Holders(OpenDump dump, string typeName)
    {
        var targets = dump.Objects(typeName).Select(static o => o.Address).ToHashSet();
        return dump.AllObjects()
            .Where(static o => o.IsValid)
            .SelectMany(o => o.EnumerateReferenceAddresses().Where(targets.Contains).Select(target => (Target: target, Holder: dump.HolderName(o))))
            .ToLookup(static r => r.Target, static r => r.Holder);
    }

    /// <summary>Whether one object holds the reference, and its type name contains <paramref name="type"/>, as a state machine box's names its state machine.</summary>
    private static bool HeldOnlyBy(IEnumerable<string?> holders, string type) =>
        holders.Count() == 1 && holders.Single()?.Contains(type, StringComparison.Ordinal) == true;

    /// <summary>Whether two objects hold the reference: one whose type name contains <paramref name="type"/>, and one of type <paramref name="other"/>.</summary>
    private static bool HeldBy(IEnumerable<string?> holders, string type, string other) =>
        holders.Count() == 2 && holders.Count(h => h?.Contains(type, StringComparison.Ordinal) == true) == 1 && holders.Contains(other);

    /// <summary>
    /// The objects that a root of ClrMD's own (a static field, a stack, a GC handle, the finalization queue) reaches,
    /// following dependent handles as the garbage collector does: independent of DumpMiner's heap walk.
    /// </summary>
    private static HashSet<ulong> Reachable(OpenDump dump)
    {
        HashSet<ulong> reached = [];
        Stack<ulong> pending = new(dump.Heap.EnumerateRoots().Select(static r => r.Object.Address).Where(reached.Add));
        while (pending.TryPop(out ulong address))
        {
            foreach (ulong child in dump.Heap.GetObject(address).EnumerateReferenceAddresses(carefully: true, considerDependantHandles: true))
            {
                if (reached.Add(child))
                {
                    pending.Push(child);
                }
            }
        }

        return reached;
    }

    /// <summary>The root scopes of the dump's service providers, which keep what they made for as long as the provider lives.</summary>
    private static IEnumerable<ClrObject> RootScopes(OpenDump dump) =>
        dump.Objects(RootScope)
            .Where(static s => s.TryReadField("<IsRootScope>k__BackingField", out bool root) ? root : s.ReadField<bool>("IsRootScope"));

    /// <summary>
    /// Checks that an Entity Framework Core context tracks the scenario's orders and their lines and nothing else, counted from the
    /// change tracker's entries, each of which names its state manager and its entity.
    /// </summary>
    private static void AssertTracks(OpenDump dump, ClrObject context, JsonObject facts)
    {
        var tracked = dump.Objects("Microsoft.EntityFrameworkCore.ChangeTracking.Internal.InternalEntityEntry")
            .Where(e => Property(Property(e, "StateManager"), "Context").Address == context.Address)
            .CountBy(e => Property(e, "Entity").Type?.DisplayName ?? "")
            .ToDictionary();
        string[] types = [.. facts["entityTypes"]!.AsArray().Select(static t => t!.GetValue<string>())];
        int orders = facts["orders"]!.GetValue<int>();
        int entities = facts["trackedEntities"]!.GetValue<int>();
        Assert.Equal(types.Order(StringComparer.Ordinal), tracked.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(orders, tracked[types[0]]);
        Assert.Equal(entities - orders, tracked[types[1]]);
    }

    /// <summary>A property's backing field, or a field of that name.</summary>
    private static ClrObject Property(ClrObject obj, string name) =>
        obj.TryReadObjectField($"<{name}>k__BackingField", out ClrObject value) ? value : obj.ReadObjectField(name);

    /// <summary>The length of a <c>SemaphoreSlim</c>'s list of asynchronous waiters, from its head.</summary>
    private static int AsyncWaiters(ClrObject node)
    {
        int count = 0;
        for (; !node.IsNull; node = node.ReadObjectField("Next"))
        {
            count++;
        }

        return count;
    }

    /// <summary>The <c>SemaphoreSlim</c> in a field, <c>Namespace.Type.field</c>, of the one object of that type.</summary>
    private static ClrObject Gate(OpenDump dump, string field) =>
        Assert.Single(dump.Objects(field[..field.LastIndexOf('.')])).ReadObjectField(field[(field.LastIndexOf('.') + 1)..]);

    /// <summary>
    /// The task that a call which awaits a task awaits: the one its state machine's only awaiter in use holds, or for a call
    /// that runtime async runs, the one its first continuation does.
    /// </summary>
    private static ClrObject AwaitedTask(ClrObject call)
    {
        if (call.Type!.GetFieldByName("StateMachine") is not { } field)
        {
            return call.ReadObjectField("m_stateObject").ReadObjectField("Task");
        }

        (ClrType machine, ulong at) = field.IsObjectReference && call.ReadObjectField("StateMachine") is { Type: { } type } obj ? (type, obj.Address) : (field.Type!, field.GetAddress(call.Address));
        return Assert.Single(
            machine.Fields.Where(static f => f.Name?.StartsWith("<>u__", StringComparison.Ordinal) == true)
                .Select(f => f.Type!.GetFieldByName("m_task")!.ReadObject(f.GetAddress(at, interior: !field.IsObjectReference), interior: true)),
            static task => !task.IsNull);
    }

    /// <summary>How many of the tasks in a <c>List&lt;Task&gt;</c> have not completed. Fails if the list holds a completed task.</summary>
    private static int PendingTasks(ClrObject tasks)
    {
        ClrArray items = tasks.ReadObjectField("_items").AsArray();
        int count = tasks.ReadField<int>("_size");
        Assert.All(Enumerable.Range(0, count), i => Assert.Equal(0, items.GetObjectValue(i).ReadField<int>("m_stateFlags") & TaskCompleted));
        return count;
    }

    // The generated modules, and the copies of the tariffs by whether they have a file.
    private static ILookup<string, ClrModule> AssembliesByOrigin(ClrRuntime runtime) =>
        runtime.EnumerateModules()
            .Where(static m => m.IsDynamic || m.EnumerateTypeDefToMethodTableMap().Any(t => m.AppDomain.Runtime.GetTypeByMethodTable(t.MethodTable)?.Name == "Supplier.Tariff"))
            .ToLookup(static m => m.IsDynamic ? "generated" : Path.IsPathRooted(m.Name) ? "file" : "bytes");

    /// <summary>The elements of a <c>List&lt;T&gt;</c> of references, empty slots included.</summary>
    /// <summary>The entries in use of a dictionary or a set of .NET.</summary>
    private static IEnumerable<ClrValueType> TableEntries(ClrObject table)
    {
        ClrArray entries = table.ReadObjectField("_entries").AsArray();
        string next = table.Type!.Name!.StartsWith("System.Collections.Generic.HashSet", StringComparison.Ordinal) ? "Next" : "next";
        return Enumerable.Range(0, table.ReadField<int>("_count")).Select(entries.GetStructValue).Where(e => e.ReadField<int>(next) >= -1);
    }

    /// <summary>The nodes that a <c>ConcurrentDictionary</c>'s buckets lead to. The heap can still have those of the tables it outgrew.</summary>
    private static IEnumerable<ClrObject> ConcurrentTableNodes(ClrObject table)
    {
        ClrArray buckets = table.ReadObjectField("_tables").ReadObjectField("_buckets").AsArray();
        for (int i = 0; i < buckets.Length; i++)
        {
            for (ClrObject node = buckets.GetStructValue(i).ReadObjectField("_node"); !node.IsNull; node = node.ReadObjectField("_next"))
            {
                yield return node;
            }
        }
    }

    private static void AssertRunsIn(ClrThread thread, string method)
    {
        if (!CorpusCase.StoppedWhereNoFrameShows(thread))
        {
            Assert.Contains(method, OpenDump.Frames(thread));
        }
    }

    private static IEnumerable<ClrObject> ListItems(ClrObject list)
    {
        ClrArray items = list.ReadObjectField("_items").AsArray();
        return Enumerable.Range(0, list.ReadField<int>("_size")).Select(items.GetObjectValue);
    }

    /// <summary>The state of each task in a <c>List&lt;Task&gt;</c>, as <see cref="TaskFault"/> reads it.</summary>
    private static List<(bool Faulted, bool Handled, string? ExceptionType)> TaskFaults(ClrObject tasks)
    {
        ClrArray items = tasks.ReadObjectField("_items").AsArray();
        return [.. Enumerable.Range(0, tasks.ReadField<int>("_size")).Select(i => TaskFault(items.GetObjectValue(i)))];
    }

    /// <summary>
    /// Whether a task faulted, whether its exception holder is marked handled, and the type of the first exception it holds
    /// (null when it holds none, as for a canceled task).
    /// </summary>
    private static (bool Faulted, bool Handled, string? ExceptionType) TaskFault(ClrObject task)
    {
        bool faulted = (task.ReadField<int>("m_stateFlags") & 0x200000) != 0;
        ClrObject properties = task.ReadObjectField("m_contingentProperties");
        ClrObject holder = properties.IsNull ? default : properties.ReadObjectField("m_exceptionsHolder");
        if (holder.IsNull)
        {
            return (faulted, false, null);
        }

        ClrObject exceptions = holder.ReadObjectField("m_faultExceptions");
        string? type = exceptions.IsNull ? null : exceptions.ReadObjectField("_items").AsArray().GetObjectValue(0).ReadObjectField("_exception").Type?.DisplayName;
        return (faulted, holder.ReadField<bool>("m_isHandled"), type);
    }

    /// <summary>
    /// The connection pools of every HTTP handler in the heap, in use or not, by the origin they connect to:
    /// <c>scheme://host:port</c>, for a proxy's CONNECT pool the proxy, and for plain HTTP through a proxy, which one pool
    /// sends to every origin, <c>proxy scheme://host:port</c>.
    /// </summary>
    private static Dictionary<string, List<HttpPoolFacts>> HttpPools(OpenDump dump) =>
        dump.Objects("System.Net.Http.HttpConnectionPool")
            .Select(pool =>
            {
                ClrObject manager = pool.ReadObjectField("_poolManager");

                // HttpConnectionKind, a byte: Https, SslProxyTunnel and SslSocksTunnel use TLS, and Proxy has no origin of its own.
                byte kind = pool.ReadField<byte>("_kind");
                string origin;
                if (kind == 2)
                {
                    origin = $"proxy {new Uri(StringField(pool.ReadObjectField("_proxyUri"), "_string")!).GetComponents(UriComponents.Scheme | UriComponents.Host | UriComponents.StrongPort, UriFormat.UriEscaped)}";
                }
                else
                {
                    ClrObject authority = pool.ReadObjectField("_originAuthority");
                    origin = $"{(kind is 1 or 4 or 7 ? "https" : "http")}://{StringField(authority, "<IdnHost>k__BackingField")}:{authority.ReadField<int>("<Port>k__BackingField")}";
                }

                return (origin, new HttpPoolFacts(pool, manager, manager.ReadObjectField("_settings"), kind, pool.ReadField<bool>("_disposed"), GenerationOf(dump, manager)));
            })
            .GroupBy(p => p.origin, p => p.Item2)
            .ToDictionary(g => g.Key, g => g.ToList());

    /// <summary>
    /// The handlers of an origin's pools, which the scenario made one per request: the dropped ones are disposed, and
    /// the ones in use are not.
    /// </summary>
    private static List<HttpPoolFacts> Handlers(List<HttpPoolFacts> pools, int dropped, int inUse)
    {
        List<HttpPoolFacts> handlers = [.. pools.DistinctBy(p => p.Manager.Address)];
        Assert.Equal(pools.Count, handlers.Count);
        Assert.Equal((dropped, inUse), (handlers.Count(p => p.Disposed), handlers.Count(p => !p.Disposed)));
        return handlers;
    }

    private static bool IsYoung(Generation generation) => generation is Generation.Generation0 or Generation.Generation1;

    // ReadStringField rejects a string field whose type ClrMD reads as another element type, as it does for some fields
    // in Windows .NET 10 dumps; the referenced object's own type says it is a string.
    private static string? StringField(ClrObject obj, string field) => obj.ReadObjectField(field).AsString();

    private static string? StringField(ClrValueType value, string field) => value.ReadObjectField(field).AsString();

    private static Generation GenerationOf(OpenDump dump, ClrObject obj) => dump.Heap.GetSegmentByAddress(obj.Address)!.GetGeneration(obj.Address);

    /// <summary>The pool manager under a <c>SocketsHttpHandler</c>, through its handler stages; 0 when it has none yet.</summary>
    private static ulong Manager(ClrObject handler)
    {
        for (ClrObject stage = handler.ReadObjectField("_handler"); !stage.IsNull; stage = stage.ReadObjectField(stage.Type?.GetFieldByName("_innerHandler") is null ? "_initialInnerHandler" : "_innerHandler"))
        {
            if (stage.Type?.DisplayName is "System.Net.Http.HttpConnectionHandler" or "System.Net.Http.HttpAuthenticatedConnectionHandler")
            {
                return stage.ReadObjectField("_poolManager").Address;
            }
        }

        return 0;
    }

    /// <summary>
    /// The synchronization context of a thread, from its <c>Thread</c> object, the one that points to the runtime's
    /// thread: <c>_synchronizationContext</c> on .NET, <c>m_ExecutionContext._syncContext</c> on .NET Framework; null
    /// when it has none.
    /// </summary>
    private static ClrObject? SynchronizationContextOf(OpenDump dump, int managedThreadId)
    {
        bool framework = dump.RuntimeMajorVersion < 5;
        var native = (nint)dump.Thread(managedThreadId).Address;
        ClrObject thread = Assert.Single(dump.Objects("System.Threading.Thread"), t => t.ReadField<nint>(framework ? "DONT_USE_InternalThread" : "_DONT_USE_InternalThread") == native);
        ClrObject context = framework
            ? thread.ReadObjectField("m_ExecutionContext") is { IsNull: false } executionContext ? executionContext.ReadObjectField("_syncContext") : default
            : thread.ReadObjectField("_synchronizationContext");
        return context.IsNull ? null : context;
    }

    /// <summary>The number of callbacks queued to a Windows Forms synchronization context, on its marshaling control.</summary>
    private static int QueuedToWindowsForms(ClrObject context)
    {
        ClrObject control = ReadObjectField(context, "_controlToSendTo", "controlToSendTo");
        return ReadObjectField(control, "_threadCallbackList", "threadCallbackList").ReadField<int>("_size");

        // The fields have no underscore on .NET Framework.
        static ClrObject ReadObjectField(ClrObject obj, string name, string frameworkName) =>
            obj.ReadObjectField(obj.Type!.GetFieldByName(name) is not null ? name : frameworkName);
    }

    /// <summary>Asserts that the labelled threads wait for each other's locks in the labelled order, each for the next.</summary>
    private static void AssertDeadlock(OpenDump dump, JsonObject facts)
    {
        string lockType = facts["lockType"]!.GetValue<string>();
        string blockingMethod = facts["blockingMethod"]!.GetValue<string>();
        var threads = facts["threads"]!.AsArray().Select(t => dump.Thread(t!["managedThreadId"]!.GetValue<int>())).ToList();
        Assert.All(threads, t => Assert.Contains(blockingMethod, OpenDump.Frames(t)));

        for (int i = 0; i < threads.Count; i++)
        {
            AssertWaitsFor(dump, threads[i], threads[(i + 1) % threads.Count].ManagedThreadId, lockType);
        }
    }

    /// <summary>The exceptions of <paramref name="type"/> on the heap that were thrown through <paramref name="method"/>.</summary>
    private static List<ClrException> ThrownIn(OpenDump dump, string type, string method) =>
        [.. dump.Objects(type).Select(o => o.AsException()!).Where(e => OpenDump.Frames(e.StackTrace).Contains(method))];

    private static Generation? GenerationOf(OpenDump dump, ulong address) => dump.Heap.GetSegmentByAddress(address)?.GetGeneration(address);

    private static bool OnWindows(CorpusCase corpusCase) => corpusCase.Labels["dump"]!["os"]!.GetValue<string>() == "windows";

    /// <summary>
    /// Asserts the value of a static field that is not a reference, where the dump holds it. Windows dumps of .NET 8 and
    /// .NET 10 leave out most of the runtime's loader heaps, which hold such values; the runtime keeps a type's static
    /// references on the heap.
    /// </summary>
    private static void AssertStaticValue<T>(CorpusCase corpusCase, T expected, T? value)
        where T : struct
    {
        if (value is not null || !(OnWindows(corpusCase) && corpusCase.RuntimeMajorVersion is 8 or 10))
        {
            Assert.Equal(expected, value);
        }
    }

    /// <summary>
    /// Asserts that a Linux core records <paramref name="signal"/> pending on <paramref name="thread"/>, with the signal's
    /// information: an abort, which the runtime raises itself, was sent, and a fault the kernel raised; the dumps the
    /// runtime writes on Windows record no crash.
    /// </summary>
    private static void AssertSignal(CorpusCase corpusCase, ClrThread thread, int signal)
    {
        if (corpusCase.Labels["dump"]!["os"]!.GetValue<string>() == "linux")
        {
            CrashRecord crash = CrashRecord.Read(corpusCase.DumpPath);
            Assert.Equal((CrashRecordKind.Signal, thread.OSThreadId, (uint)signal), (crash.Kind, crash.OSThreadId, crash.Code));
            Assert.NotNull(crash.SignalCode);
            Assert.Equal(signal != 6, crash.SignalCode > 0);
            Assert.Equal(signal != 6, crash.FaultAddress is not null);
        }
    }

    /// <summary>Asserts that an exception has the labelled type and that its stack trace contains the labelled thrower.</summary>
    private static ClrException AssertException(ClrException? exception, JsonObject facts)
    {
        Assert.NotNull(exception);
        Assert.Equal(facts["exceptionType"]!.GetValue<string>(), exception.Type.DisplayName);
        Assert.Contains(facts["throwingMethod"]!.GetValue<string>(), OpenDump.Frames(ExceptionStack.Frames(exception)));
        return exception;
    }

    /// <summary>
    /// Asserts that <paramref name="thread"/> waits for a lock of <paramref name="lockType"/> that only <paramref name="ownerId"/>
    /// owns. A <c>System.Threading.Lock</c> records its owner in itself. <c>lock</c> on any other object records it in a sync
    /// block up to .NET 10 and in a <c>System.Threading.Lock</c> from .NET 11; on Windows, ClrMD also reports the .NET 11
    /// object's sync block as held, so one lock can appear through both.
    /// </summary>
    private static void AssertWaitsFor(OpenDump dump, ClrThread thread, int ownerId, string lockType)
    {
        var waits = dump.LockWaits(thread);
        Assert.Equal([ownerId], waits.Select(w => w.OwnerManagedThreadId).Distinct());
        var mechanism = lockType == typeof(Lock).FullName || dump.RuntimeMajorVersion >= 11 ? LockMechanism.Lock : LockMechanism.SyncBlock;
        Assert.Contains(waits, w => w.Mechanism == mechanism);
        Assert.All(
            waits.Where(w => w.Mechanism == LockMechanism.SyncBlock),
            w => Assert.Equal(lockType, dump.Heap.GetObject(w.LockAddress).Type?.DisplayName));
    }

    /// <summary>Asserts that only delegates reference the objects of <paramref name="type"/>: an event is all that keeps them alive.</summary>
    private static void AssertOnlyDelegatesReference(OpenDump dump, string type) =>
        Assert.All(dump.ReferrerTypes(type), t => Assert.True(OpenDump.IsDelegate(t), $"{t.DisplayName} references a {type}"));

    /// <summary>The delegate of an event named <c>Namespace.Type.Field</c>: static, or of the type's only object.</summary>
    private static ClrObject EventDelegate(OpenDump dump, string fieldId)
    {
        var (type, field) = OpenDump.SplitMember(fieldId);
        return dump.Type(type)!.GetStaticFieldByName(field) is null
            ? Assert.Single(dump.Objects(type)).ReadObjectField(field)
            : dump.StaticObject(fieldId);
    }

    /// <summary>Every object that <paramref name="from"/> leads to without what only the objects in <paramref name="closed"/> reference.</summary>
    private static HashSet<ulong> Reached(OpenDump dump, IEnumerable<ClrObject> from, IEnumerable<ulong> closed)
    {
        HashSet<ulong> skipped = [.. closed];
        HashSet<ulong> reached = [];
        Stack<ClrObject> pending = new(from);
        while (pending.TryPop(out ClrObject obj))
        {
            if (!obj.IsNull && !skipped.Contains(obj.Address) && reached.Add(obj.Address))
            {
                foreach (ulong child in dump.Heap.GetObject(obj.Address).EnumerateReferenceAddresses())
                {
                    pending.Push(dump.Heap.GetObject(child));
                }
            }
        }

        return reached;
    }

    /// <summary>
    /// The single object of <paramref name="type"/>, checked to have survived a collection although no object and no GC
    /// handle references it: only a thread's stack can keep it alive. ClrMD's stack roots are not used for this, because
    /// on Windows they miss some locals of a waiting .NET 10 thread.
    /// </summary>
    private static ClrObject AssertOnlyStackHolds(OpenDump dump, string type)
    {
        ClrObject obj = Assert.Single(dump.Objects(type));
        Assert.Empty(dump.ReferrerTypes(type));
        Assert.DoesNotContain(dump.Runtime.EnumerateHandles(), h => h.Object.Address == obj.Address);
        Generation? generation = dump.Heap.GetSegmentByAddress(obj.Address)?.GetGeneration(obj.Address);
        Assert.True(generation is Generation.Generation1 or Generation.Generation2, $"the {type} is in {generation}, so no collection kept it");
        return obj;
    }

    private static int AssertQueuedForFinalization(OpenDump dump, string type, int minimum)
    {
        int queued = dump.Heap.EnumerateFinalizerRoots().Count(r => r.Object.Type?.DisplayName == type);
        Assert.True(queued >= minimum, $"only {queued} {type} objects are ready for finalization");
        return queued;
    }

    /// <summary>The arrays of the labelled type and size, each checked to be on the large object heap.</summary>
    private static List<ClrObject> LargeArrays(OpenDump dump, JsonObject facts)
    {
        long bytes = facts["arrayBytes"]!.GetValue<long>();
        var arrays = dump.Objects(facts["arrayType"]!.GetValue<string>()).Where(o => (long)o.AsArray().Length * o.Type!.ComponentSize == bytes).ToList();
        Assert.All(arrays, a => Assert.Equal(GCSegmentKind.Large, dump.Heap.GetSegmentByAddress(a.Address)?.Kind));
        return arrays;
    }
}

/// <summary>A connection pool: the pool, its handler's pool manager and settings, its kind, whether it is disposed, and its manager's generation.</summary>
internal readonly record struct HttpPoolFacts(ClrObject Pool, ClrObject Manager, ClrObject Settings, byte Kind, bool Disposed, Generation ManagerGeneration);

/// <summary>Records ClrMD's requests for files and finds none.</summary>
internal sealed class RecordingFileLocator : IFileLocator
{
    private readonly ConcurrentQueue<string> _requests = new();

    public IReadOnlyCollection<string> Requests => _requests;

    public string? FindPEImage(string fileName, int buildTimeStamp, int imageSize, bool checkProperties) => Record(fileName);

    public string? FindPEImage(string fileName, SymbolProperties archivedUnder, ImmutableArray<byte> buildIdOrUUID, OSPlatform originalPlatform, bool checkProperties) =>
        Record(fileName);

    private string? Record(string fileName)
    {
        _requests.Enqueue(fileName);
        return null;
    }
}
