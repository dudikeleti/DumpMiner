// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Engine;
using DumpMiner.Reproduce;
using DumpMiner.Serialization;

namespace DumpMiner.Analysis;

/// <summary>
/// The program's own frames of a dump's exception, each run again in a sandbox with the arguments, objects and static
/// fields the dump holds, and whether the rerun throws the dump's exception again, as <c>dumpminer reproduce --json</c>
/// writes it.
/// </summary>
public sealed record ReproduceReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the frames were run again and every runtime in the dump was opened; partial when they were run
    /// but another runtime could not be opened; failed when nothing was run, with <see cref="ReasonCode"/> saying why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>
    /// Why nothing was run: <c>no-runtime</c>; <c>heap-not-in-dump</c> when the dump lacks the objects the arguments
    /// are; <c>no-exception</c> when no thread has a managed exception; <c>sandbox-unavailable</c> when no sandbox could
    /// be made on this machine (<see cref="Sandbox"/> says why); null when frames were run.
    /// </summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>Whether the rerun of at least one frame threw the dump's exception again.</summary>
    public required bool Reproduced { get; init; }

    /// <summary>
    /// Whether the fixed build no longer throws the dump's exception, judged by the outermost frame that threw it again,
    /// which holds the most of the state that led to it; null when no fixed build was given or nothing reproduced.
    /// </summary>
    public bool? FixConfirmed { get; init; }

    /// <summary>The thread whose exception was run again; null when none was chosen.</summary>
    public required ThreadRef? Thread { get; init; }

    /// <summary>The exception; null when none was chosen.</summary>
    public required ExceptionInfo? Exception { get; init; }

    /// <summary>The program's own frames of the exception's stack trace, innermost first: those run again, and those that could not be.</summary>
    public required IReadOnlyList<ReproducedFrame> Frames { get; init; }

    /// <summary>Where the program's assemblies were loaded from.</summary>
    public required IReadOnlyList<ProgramAssembly> Program { get; init; }

    /// <summary>The runtimes: the one the dumped process ran, and the one the reruns ran on.</summary>
    public required RerunRuntimes Runtimes { get; init; }

    /// <summary>How the reruns were isolated, or why they could not be.</summary>
    public required SandboxInfo Sandbox { get; init; }

    /// <summary>What the reruns could not rebuild as the dump holds it, such as static fields that could not be set.</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>
    /// Reads the frames of a thread's exception and runs each of the program's own frames again in a sandbox, innermost
    /// first, until one throws the dump's exception again. Without a sandbox nothing runs, and the report says why.
    /// </summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="options">What to run and how.</param>
    /// <param name="cancellationToken">Cancels reading and running.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static ReproduceReport Read(DumpSession session, ReproduceOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(options);
        return Reproduction.Run(session, options, cancellationToken);
    }
}

/// <summary>What <see cref="ReproduceReport.Read"/> runs, and how.</summary>
public sealed record ReproduceOptions
{
    /// <summary>The default time each rerun may take.</summary>
    public static readonly TimeSpan DefaultTimeLimit = TimeSpan.FromSeconds(20);

    /// <summary>How to start a rerun process: the DumpMiner command-line tool's <c>rerun</c> command.</summary>
    public required EngineLaunch Worker { get; init; }

    /// <summary>The managed ID of the thread whose exception to run again; null for the crash's thread, else the first with an exception.</summary>
    public int? ThreadId { get; init; }

    /// <summary>A folder with the program's build to run; null for the dump's own build, from files of the same build or images in the dump.</summary>
    public string? ProgramFolder { get; init; }

    /// <summary>A folder with a fixed build, to run each frame that reproduces again with; null for none.</summary>
    public string? FixedFolder { get; init; }

    /// <summary>The only frame to run, by position in the exception's stack trace; null for every frame of the program, innermost first.</summary>
    public int? Frame { get; init; }

    /// <summary>The time each rerun may take.</summary>
    public TimeSpan TimeLimit { get; init; } = DefaultTimeLimit;

    /// <summary>At most this many frames are run.</summary>
    public int MaxFrames { get; init; } = 8;

    /// <summary>
    /// Why reruns could not read <paramref name="folder"/> as a program's build: the sandbox shows them no folder that
    /// holds more than one program's files, such as the root, a home or a temporary folder. Null when they can.
    /// </summary>
    public static string? Unreadable(string folder) =>
        Sandbox.IsShared(folder) ? $"{folder} holds more than the program's files, such as a home, temporary or system folder, so the sandbox does not show it to the reruns." : null;
}

/// <summary>An exception, as the dump holds it.</summary>
public sealed record ExceptionInfo
{
    /// <summary>The exception's class.</summary>
    public required string Type { get; init; }

    /// <summary>The message the exception stores; null when it stores none.</summary>
    public string? Message { get; init; }
}

/// <summary>A frame of the program's own code in the exception's stack trace, and its rerun.</summary>
public sealed record ReproducedFrame
{
    /// <summary>Position in the exception's stack trace, 0 for the innermost frame.</summary>
    public required int Index { get; init; }

    /// <summary>The method.</summary>
    public required MethodRef Method { get; init; }

    /// <summary>The IL offset the frame stands at; null when the runtime does not map its instruction to one.</summary>
    public int? IlOffset { get; init; }

    /// <summary>The tier of the native code the frame runs; null when the runtime could not say.</summary>
    public CodeTier? Tier { get; init; }

    /// <summary>
    /// Whether that code is optimized. The JIT compiler records the location of few arguments in optimized code, and may
    /// have inlined callees into it, so its arguments often cannot be read; null when it is not known.
    /// </summary>
    public bool? Optimized { get; init; }

    /// <summary>
    /// The arguments, <c>this</c> first; null when the frame is not on the thread's stack any more, or the stack could
    /// not be walked (<see cref="Outcome"/> says which).
    /// </summary>
    public IReadOnlyList<ReproducedArgument>? Arguments { get; init; }

    /// <summary>What the rerun did.</summary>
    public required RerunOutcome Outcome { get; init; }

    /// <summary>Why the rerun did not throw the dump's exception, or why the frame was not run; null when it did.</summary>
    public string? Reason { get; init; }

    /// <summary>The exception the rerun threw; null when it threw none.</summary>
    public RerunThrow? Thrown { get; init; }

    /// <summary>The rerun with the fixed build; null when no fixed build was given or the frame did not reproduce.</summary>
    public FixedRerun? Fixed { get; init; }

    /// <summary>
    /// How many choices of candidate objects for the arguments the dump does not hold were run, nearest to the frame
    /// first, until one threw the dump's exception again; null when every argument was held.
    /// </summary>
    public int? Tried { get; init; }
}

/// <summary>An argument of a frame.</summary>
public sealed record ReproducedArgument
{
    /// <summary>The parameter's name, or <c>this</c>; empty when the runtime does not know it.</summary>
    public required string Name { get; init; }

    /// <summary>
    /// Whether the argument's value was read from the dump. Unoptimized code keeps every argument on the stack; in
    /// optimized code only one whose location the JIT compiler recorded can be read.
    /// </summary>
    public required bool Available { get; init; }

    /// <summary>
    /// Where the dump does not hold the value: how many objects of the parameter's class may be it, found on the thread's
    /// stack near the frame or, where the heap has few objects of the class, on the heap; null when the value is held or
    /// none was searched for.
    /// </summary>
    public int? Candidates { get; init; }

    /// <summary>
    /// The address of the candidate object the rerun that threw the dump's exception again passed; null when the value is
    /// held or no candidate did. A guess: another object may have thrown the same.
    /// </summary>
    public string? Guessed { get; init; }
}

/// <summary>An exception a rerun threw.</summary>
public sealed record RerunThrow
{
    /// <summary>The exception's class.</summary>
    public required string Type { get; init; }

    /// <summary>The message the exception stores; null when it stores none.</summary>
    public string? Message { get; init; }

    /// <summary>The frames from where it was thrown to the rerun frame, as <c>Namespace.Type.Method</c>.</summary>
    public required IReadOnlyList<string> Frames { get; init; }

    /// <summary>The IL offset in the rerun frame; null when it is not known.</summary>
    public int? IlOffset { get; init; }
}

/// <summary>A rerun of a frame with the fixed build.</summary>
public sealed record FixedRerun
{
    /// <summary>What the rerun did: <c>reproduced</c> means the fixed build still throws the dump's exception.</summary>
    public required RerunOutcome Outcome { get; init; }

    /// <summary>The exception it threw; null when it threw none.</summary>
    public RerunThrow? Thrown { get; init; }

    /// <summary>Why it was not run, or failed to run; null otherwise.</summary>
    public string? Reason { get; init; }
}

/// <summary>What a rerun of a frame did.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<RerunOutcome>))]
public enum RerunOutcome
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>It threw the dump's exception, with the same message, from the same frames and the same IL offset.</summary>
    Reproduced,

    /// <summary>It threw another exception, or the same exception from elsewhere.</summary>
    OtherException,

    /// <summary>It returned without throwing.</summary>
    Returned,

    /// <summary>It ran past the time limit and was stopped.</summary>
    TimedOut,

    /// <summary>
    /// An argument could not be read, as the JIT compiler records the location of few in optimized code, or the stack
    /// could not be walked to read them; the frame was not run.
    /// </summary>
    ArgumentsUnavailable,

    /// <summary>The frame is not on the thread's stack any more, as for an exception rethrown from an earlier stack; it was not run.</summary>
    NotOnStack,

    /// <summary>The method or the state it needs could not be rebuilt in the rerun process; it was not run.</summary>
    SetupFailed,

    /// <summary>The rerun process ended without a result, as a crash of the rerun code ends it.</summary>
    Crashed,

    /// <summary>An inner frame already reproduced the exception, so this one was not run.</summary>
    NotRun,
}

/// <summary>Tiers of native code, as the runtime records them.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<CodeTier>))]
public enum CodeTier
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>
    /// The method is not compiled in tiers: tiered compilation is off or the method asks to be optimized at once, and
    /// its code is optimized; or its module was built for debugging, and its code is not.
    /// </summary>
    Untiered,

    /// <summary>Compiled with minimal optimization.</summary>
    MinOpts,

    /// <summary>Compiled once, fully optimized.</summary>
    Optimized,

    /// <summary>Tier 0: compiled quickly, unoptimized, to be replaced if the method is called often.</summary>
    QuickJitted,

    /// <summary>Tier 0 with instrumentation for the tier-1 compilation.</summary>
    QuickJittedInstrumented,

    /// <summary>Tier 1: recompiled optimized after many calls.</summary>
    Tier1,

    /// <summary>Tier 1 with instrumentation.</summary>
    Tier1Instrumented,

    /// <summary>Optimized code that replaced a long-running loop's tier-0 code while it ran (on-stack replacement).</summary>
    Tier1Osr,

    /// <summary>Precompiled, optimized code from a ReadyToRun image.</summary>
    ReadyToRun,
}

/// <summary>An assembly of the program, and where the reruns loaded it from.</summary>
public sealed record ProgramAssembly
{
    /// <summary>The assembly's simple name.</summary>
    public required string Name { get; init; }

    /// <summary>Where it came from.</summary>
    public required ProgramAssemblySource Source { get; init; }

    /// <summary>The file loaded; null for an image read from the dump.</summary>
    public string? Path { get; init; }
}

/// <summary>Where an assembly of the program came from.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<ProgramAssemblySource>))]
public enum ProgramAssemblySource
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The folder the caller gave.</summary>
    Folder,

    /// <summary>The same build of the module's file, found on this machine.</summary>
    File,

    /// <summary>The module's image, rebuilt from the dump.</summary>
    Dump,
}

/// <summary>The runtimes of the dumped process and of the reruns.</summary>
public sealed record RerunRuntimes
{
    /// <summary>Version of the runtime the dumped process ran; null when it is not known.</summary>
    public string? Dump { get; init; }

    /// <summary>
    /// Version of the runtime the reruns ran on. The reruns load the program's assemblies but this runtime's own
    /// libraries, which can throw differently where they differ from the dump's.
    /// </summary>
    public required string Rerun { get; init; }
}

/// <summary>How reruns are isolated from the machine, or why they could not be.</summary>
public sealed record SandboxInfo
{
    /// <summary>The kind of sandbox; null when none could be made.</summary>
    public SandboxKind? Kind { get; init; }

    /// <summary>Why no sandbox could be made; null when one was.</summary>
    public string? Unavailable { get; init; }

    /// <summary>Whether the reruns could reach a network.</summary>
    public required bool Network { get; init; }

    /// <summary>
    /// Whether the reruns could read files other than the system's programs, libraries and settings, the .NET runtime,
    /// DumpMiner's and the program's build.
    /// </summary>
    public required bool FileReads { get; init; }

    /// <summary>Whether the reruns could write files other than in an empty temporary folder, which is deleted after.</summary>
    public required bool FileWrites { get; init; }

    /// <summary>Whether the reruns could see or signal the machine's other processes.</summary>
    public required bool OtherProcesses { get; init; }

    /// <summary>Whether the reruns saw the real clock, not the dump's time.</summary>
    public required bool RealClock { get; init; }

    /// <summary>The time each rerun may take, in seconds.</summary>
    public required int TimeLimitSeconds { get; init; }

    /// <summary>The managed heap each rerun may use, in bytes.</summary>
    public required long HeapLimitBytes { get; init; }
}

/// <summary>Kinds of sandbox.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<SandboxKind>))]
public enum SandboxKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>
    /// Linux namespaces: an unprivileged user namespace with its own network (none), processes, IPC and host name, a
    /// file system of only the system's files, the .NET runtime and the program's build, all read-only, and the
    /// temporary folder; no capabilities, and an environment of only what the runtime needs.
    /// </summary>
    LinuxNamespaces,

    /// <summary>
    /// A Windows app container with no capabilities, so no network, in a job object that ends it, allows it no other
    /// process and limits its memory: it reads what every app container may, such as the Windows and program files
    /// folders, and the .NET runtime, DumpMiner's and the program's files, and writes only the temporary folder.
    /// </summary>
    WindowsAppContainer,
}
