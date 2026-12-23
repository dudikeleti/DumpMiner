// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Text.Json.Serialization;
using DumpMiner.Analysis;
using DumpMiner.Diff;
using DumpMiner.Memory;

namespace DumpMiner.Engine;

/// <summary>
/// The engine host protocol: a host (the MCP server, a desktop app) runs one engine process per open dump and talks
/// to it with JSON-RPC 2.0, one UTF-8 JSON object per line, over the engine's standard input and output. The engine
/// writes logs to standard error. Results are DumpMiner's JSON documents, unredacted. See <c>docs/engine.md</c>.
/// </summary>
public static class EngineProtocol
{
    /// <summary>Version of this protocol; a host refuses an engine with another one.</summary>
    public const string Version = "5";

    /// <summary>First request: returns <see cref="EngineInfo"/>.</summary>
    public const string Initialize = "initialize";

    /// <summary>Opens a dump: <see cref="OpenRequest"/> in, <see cref="DumpInfo"/> out. An engine has one dump open at a time.</summary>
    public const string Open = "open";

    /// <summary>Analyses the open dump: <see cref="AnalyzeRequest"/> in, <see cref="AnalysisReport"/> out.</summary>
    public const string Analyze = "analyze";

    /// <summary>Lists the open dump's modules: <see cref="ModulesRequest"/> in, <see cref="Modules.ModuleReport"/> out.</summary>
    public const string Modules = "modules";

    /// <summary>
    /// Writes the open dump's modules as files, as <c>dumpminer modules --extract</c> does: <see cref="ExtractRequest"/>
    /// in, <see cref="Modules.ModuleReport"/> out with one extraction per module. The folder must be missing or empty,
    /// so no file is ever replaced. A module written with missing pages, or not written, is listed with its notes; only
    /// a folder that cannot be written to fails the request. A cancelled request leaves the files written so far.
    /// </summary>
    public const string Extract = "extract";

    /// <summary>Reads the open dump's live managed threads grouped by stack: no parameters, <see cref="ThreadReport"/> out.</summary>
    public const string Threads = "threads";

    /// <summary>
    /// Reads the locks that the open dump's threads wait for, who holds each and who waits for it: <see cref="LockOptions"/>
    /// in, <see cref="LockReport"/> out. The locks are read once per open dump; later requests list them with their own
    /// <see cref="LockOptions.Skip"/> and <see cref="LockOptions.Top"/>.
    /// </summary>
    public const string Locks = "locks";

    /// <summary>
    /// Counts the open dump's live objects by type: <see cref="TypeOptions"/> in, <see cref="TypeReport"/> out. The heap
    /// is walked once per open dump; later requests list the same census with their own options.
    /// </summary>
    public const string Types = "types";

    /// <summary>
    /// Lists the live objects of one type of the open dump, or of every type from a size on, largest first:
    /// <see cref="ObjectListOptions"/> in, <see cref="ObjectListReport"/> out. The heap is walked once per type and size;
    /// later requests for the same ones list the same objects with their own <see cref="ObjectListOptions.Skip"/> and
    /// <see cref="ObjectListOptions.Top"/>.
    /// </summary>
    public const string Objects = "objects";

    /// <summary>
    /// Counts the strings of the open dump by value: <see cref="StringOptions"/> in, <see cref="StringReport"/> out. The
    /// heap is walked once per liveness; later requests list the same count with their own options.
    /// </summary>
    public const string Strings = "strings";

    /// <summary>
    /// Finds the open dump's objects by the values of their fields, or counts them by those values:
    /// <see cref="QueryRequest"/> in, <see cref="HeapQueryReport"/> out. The engine keeps the answer to the last query, so
    /// its pages need no other walk. A query that asks for a value no object has, or compares a value with what it cannot
    /// be, fails with <see cref="ErrorCode.InvalidArguments"/>.
    /// </summary>
    public const string Query = "query";

    /// <summary>
    /// Lists what a query can read of the objects of a type of the open dump: <see cref="FieldListOptions"/> in,
    /// <see cref="FieldListReport"/> out. A path that names no field of the type fails with
    /// <see cref="ErrorCode.InvalidArguments"/>.
    /// </summary>
    public const string Fields = "fields";

    /// <summary>
    /// Reads the open dump's sync block table: <see cref="SyncBlockOptions"/> in, <see cref="SyncBlockReport"/> out. The
    /// table is read once per open dump.
    /// </summary>
    public const string SyncBlocks = "sync-blocks";

    /// <summary>
    /// Checks the open dump's heap for corruption: <see cref="HeapVerificationOptions"/> in,
    /// <see cref="HeapVerificationReport"/> out. The heap is checked once per open dump; later requests page through the
    /// same corruptions.
    /// </summary>
    public const string VerifyHeap = "verify-heap";

    /// <summary>Reads the out-of-memory failures the open dump's GC heaps recorded: no parameters, <see cref="OutOfMemoryReport"/> out.</summary>
    public const string OutOfMemory = "out-of-memory";

    /// <summary>
    /// Lists the open dump's GC handles: <see cref="HandleOptions"/> in, <see cref="HandleReport"/> out. The handle table
    /// is read once per open dump; later requests list it with their own options.
    /// </summary>
    public const string Handles = "handles";

    /// <summary>
    /// Lists the open dump's finalizable objects, those queued for the finalizer thread first:
    /// <see cref="FinalizerQueueOptions"/> in, <see cref="FinalizerQueueReport"/> out. The queues are read once per open
    /// dump; later requests list them with their own options.
    /// </summary>
    public const string Finalizer = "finalizer";

    /// <summary>
    /// The open dump's GC heaps and their segments or regions: <see cref="SegmentOptions"/> in, <see cref="SegmentReport"/>
    /// out. The segments are read once per open dump; later requests list them with their own
    /// <see cref="SegmentOptions.Skip"/> and <see cref="SegmentOptions.Top"/>.
    /// </summary>
    public const string Segments = "segments";

    /// <summary>
    /// Lists the exception objects on the open dump's heap: <see cref="ExceptionListOptions"/> in,
    /// <see cref="ExceptionListReport"/> out. The heap is walked once per open dump; later requests list the same
    /// exceptions with their own options.
    /// </summary>
    public const string Exceptions = "exceptions";

    /// <summary>
    /// Reads the open dump's thread pool: its counters, threads and the work items in its queues:
    /// <see cref="ThreadPoolOptions"/> in, <see cref="ThreadPoolReport"/> out.
    /// </summary>
    public const string ThreadPool = "threadpool";

    /// <summary>
    /// Lists the timers in the open dump's timer queues: <see cref="TimerOptions"/> in, <see cref="TimerReport"/> out.
    /// </summary>
    public const string Timers = "timers";

    /// <summary>
    /// Lists the chains of async calls on the open dump's heap: <see cref="AsyncOptions"/> in, <see cref="AsyncReport"/>
    /// out. An address that is not 0x and hexadecimal digits fails with invalid parameters.
    /// </summary>
    public const string Async = "async";

    /// <summary>
    /// Reads one object of the open dump's heap: <see cref="ObjectRequest"/> in, <see cref="ObjectReport"/> out. An
    /// address where no object starts fails with <see cref="ErrorCode.UnknownObject"/>.
    /// </summary>
    public const string ReadObject = "object";

    /// <summary>
    /// Compares two objects of the open dump's heap: <see cref="CompareObjectsRequest"/> in, <see cref="ObjectComparison"/>
    /// out. An address where no object starts fails with <see cref="ErrorCode.UnknownObject"/>.
    /// </summary>
    public const string CompareObjects = "compare-objects";

    /// <summary>
    /// Reads one thread's stack, by its managed or operating system ID: <see cref="StackRequest"/> in,
    /// <see cref="StackReport"/> out. A thread the dump does not have fails with <see cref="ErrorCode.UnknownThread"/>.
    /// </summary>
    public const string Stack = "stack";

    /// <summary>
    /// Reads one method of the open dump: <see cref="MethodRequest"/> in, <see cref="MethodReport"/> out. An address
    /// that is neither a method descriptor nor in a method's native code fails with <see cref="ErrorCode.UnknownMethod"/>.
    /// </summary>
    public const string ReadMethod = "method";

    /// <summary>
    /// Decompiles a method or a type of the open dump into C#: <see cref="DecompileRequest"/> in,
    /// <see cref="DecompileReport"/> out. An address that is no method fails with <see cref="ErrorCode.UnknownMethod"/>,
    /// a name that is no type with <see cref="ErrorCode.UnknownType"/>.
    /// </summary>
    public const string Decompile = "decompile";

    /// <summary>
    /// Reads the metadata of a module or a type of the open dump: <see cref="MetadataRequest"/> in,
    /// <see cref="MetadataReport"/> out. A name that is no module or type fails with <see cref="ErrorCode.UnknownType"/>.
    /// </summary>
    public const string Metadata = "metadata";

    /// <summary>
    /// Finds the code of the open dump's modules that sets a member, and uses it without a check: <see cref="UsagesRequest"/>
    /// in, <see cref="MemberUsageReport"/> out. The answer to the last member is kept, so its pages need no other search. A
    /// type that no module defines fails with <see cref="ErrorCode.UnknownType"/>, an address that is no method's with
    /// <see cref="ErrorCode.UnknownMethod"/>, and a member that the type lacks with <see cref="ErrorCode.InvalidArguments"/>.
    /// </summary>
    public const string Usages = "usages";

    /// <summary>
    /// Finds the roots that keep one object of the open dump alive: <see cref="RootsRequest"/> in,
    /// <see cref="RootPathReport"/> out. The first request walks the heap; later ones reuse the walk until
    /// <see cref="Close"/>. An address where no object starts fails with <see cref="ErrorCode.UnknownObject"/>.
    /// </summary>
    public const string Roots = "roots";

    /// <summary>
    /// Lists what references one object of the open dump: <see cref="ReferrersRequest"/> in, <see cref="ReferrerReport"/>
    /// out. It shares the walk of <see cref="Roots"/>: the first of either request walks the heap, and later ones reuse
    /// the walk until <see cref="Close"/>. An address where no object starts fails with <see cref="ErrorCode.UnknownObject"/>.
    /// </summary>
    public const string Referrers = "referrers";

    /// <summary>
    /// Measures what keeps the open dump's live objects alive: <see cref="RetainedOptions"/> in,
    /// <see cref="RetainedReport"/> out. The first request measures the heap; a later one with the same or a larger
    /// minimum reuses that measurement until <see cref="Close"/>.
    /// </summary>
    public const string Retained = "retained";

    /// <summary>
    /// Measures the open dump's heap without some references: <see cref="WhatIfRequest"/> in, <see cref="WhatIfReport"/>
    /// out. A cut that matches no reference fails with <see cref="ErrorCode.InvalidArguments"/>.
    /// </summary>
    public const string WhatIf = "whatif";

    /// <summary>
    /// Measures where the memory of the open dump's process goes: <see cref="MemoryOptions"/> in,
    /// <see cref="MemoryReport"/> out.
    /// </summary>
    public const string Memory = "memory";

    /// <summary>
    /// Runs the program's own frames of an exception of the open dump again in a sandbox, as <c>dumpminer reproduce</c>
    /// does: <see cref="ReproduceRequest"/> in, <see cref="ReproduceReport"/> out. Runs code from the dump, so only a
    /// host the user let do that sends it, with the command that starts each rerun.
    /// </summary>
    public const string Reproduce = "reproduce";

    /// <summary>
    /// Reads what the open dump's runtime keeps of the code it loaded: its domains with their loader heaps and the JIT
    /// compiler's code heaps, or one type's method table, slots, interface map and static fields with their values:
    /// <see cref="RuntimeRequest"/> in, <see cref="RuntimeReport"/> out. A type that is not loaded fails with
    /// <see cref="ErrorCode.UnknownType"/>.
    /// </summary>
    public const string Runtime = "runtime";

    /// <summary>
    /// Looks up what an address or a metadata token is in the open dump: <see cref="WhatIsRequest"/> in,
    /// <see cref="WhatIsReport"/> out. A value that is neither fails with invalid parameters.
    /// </summary>
    public const string WhatIs = "whatis";

    /// <summary>
    /// Reads a range of the open dump's memory, as a debugger's db, dw, dd, dq and dps print it: <see cref="MemoryReadRequest"/>
    /// in, <see cref="MemoryReadReport"/> out. A length out of range fails with invalid parameters. With
    /// <see cref="MemoryReadRequest.Save"/>, a range the dump does not hold whole fails with
    /// <see cref="ErrorCode.InvalidArguments"/> unless filling is asked for, and a file that exists or cannot be written
    /// with <see cref="ErrorCode.OutputNotWritable"/>; nothing is written then.
    /// </summary>
    public const string ReadMemory = "read-memory";

    /// <summary>
    /// Counts the open dump's live objects by type, and by owner, for a host to compare with other dumps:
    /// <see cref="CensusRequest"/> in, <see cref="HeapCensus"/> out. Its JSON passes only between processes of one build.
    /// The first request walks the heap, and so does the first one with owners after one without; every other request
    /// reuses that census until <see cref="Close"/>.
    /// </summary>
    public const string Census = "census";

    /// <summary>Closes the open dump, if any, so that the engine can open another: no parameters, an empty result.</summary>
    public const string Close = "close";

    /// <summary>
    /// The methods that every engine of a dump answers alike without walking its heap: <see cref="ReadObject"/> only
    /// without <c>retained</c>. A host may send them to a second engine of the dump while the first runs a long request
    /// (<see cref="DumpRegistry.UseAnyAsync{T}"/>).
    /// </summary>
    public static FrozenSet<string> QuickMethods { get; } = FrozenSet.Create(
        StringComparer.Ordinal, Modules, Threads, Locks, SyncBlocks, OutOfMemory, Stack, Handles, Finalizer, Segments, ThreadPool, Timers, ReadObject, CompareObjects, ReadMethod, Decompile, Metadata, Usages, Runtime, WhatIs, ReadMemory);

    /// <summary>Notification from the engine while an analysis runs, with <see cref="AnalyzeProgress"/>.</summary>
    public const string AnalyzeProgressNotification = "analyze/progress";

    /// <summary>Notification from the host that cancels a request: <c>{"id": ...}</c>.</summary>
    public const string CancelRequest = "$/cancelRequest";

    /// <summary>JSON-RPC error code of a request that failed; its <c>data</c> is an <see cref="ErrorDetail"/>.</summary>
    public const int RequestFailed = -32000;

    /// <summary>
    /// Environment variable that names a method on which the engine fails fast, so that hosts can test how they
    /// handle an engine that dies, as it does when the runtime's DAC crashes on a damaged dump. A rule ID instead makes
    /// the engine fail right after it reports that rule's outcome, as if the next rule crashed it.
    /// </summary>
    public const string CrashOnVariable = "DUMPMINER_ENGINE_CRASH_ON";

    /// <summary>
    /// Environment variable that names a method on which the engine stops responding and ignores cancellation, so that
    /// hosts can test how they handle an engine that hangs, as native code can on a damaged dump. A rule ID instead makes
    /// the engine hang right after it reports that rule's outcome. The engine first writes a line that starts with the
    /// variable's name, and names the engine's process ID as <c>(process 1234)</c>, to standard error.
    /// </summary>
    public const string HangOnVariable = "DUMPMINER_ENGINE_HANG_ON";

    /// <summary>
    /// Environment variable that names a method on which the engine throws <see cref="InsufficientMemoryException"/>, a
    /// kind of <see cref="OutOfMemoryException"/>, when it starts to serve it; a command that the command-line tool runs in
    /// its own process, such as <c>retained</c>, does the same. Tests use it to check that running out of memory is
    /// reported as a resource limit, not as a bug.
    /// </summary>
    public const string OutOfMemoryOnVariable = "DUMPMINER_OUT_OF_MEMORY_ON";

    /// <summary>The request methods an engine of this version serves.</summary>
    public static IReadOnlyList<string> Methods { get; } = [Initialize, Open, Analyze, Modules, Extract, Threads, Locks, Types, Objects, Strings, Query, Fields, SyncBlocks, VerifyHeap, OutOfMemory, Handles, Finalizer, Segments, Exceptions, ThreadPool, Timers, Async, ReadObject, CompareObjects, Stack, ReadMethod, Decompile, Metadata, Usages, Roots, Referrers, Retained, WhatIf, Memory, Reproduce, Runtime, WhatIs, ReadMemory, Census, Close];
}

/// <summary>What an engine is, returned by <see cref="EngineProtocol.Initialize"/>.</summary>
public sealed record EngineInfo
{
    /// <summary>Version of DumpMiner that runs the engine.</summary>
    public required string EngineVersion { get; init; }

    /// <summary>Version of the engine host protocol, <see cref="EngineProtocol.Version"/>.</summary>
    public required string ProtocolVersion { get; init; }

    /// <summary>Version of the JSON documents the engine returns.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The request methods the engine serves.</summary>
    public required IReadOnlyList<string> Methods { get; init; }

    /// <summary>This build's engine.</summary>
    public static EngineInfo Current { get; } = new()
    {
        EngineVersion = ToolInfo.Current.Version,
        ProtocolVersion = EngineProtocol.Version,
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Methods = EngineProtocol.Methods,
    };
}

/// <summary>Parameters of <see cref="EngineProtocol.Open"/>: the dump and how to find its DAC.</summary>
public sealed record OpenRequest
{
    /// <summary>Path of the dump.</summary>
    public required string Path { get; init; }

    /// <summary>Path of the DAC to use instead of finding it; null to find it.</summary>
    public string? DacPath { get; init; }

    /// <summary>Whether DAC signatures are checked on Windows.</summary>
    public bool VerifyDacSignature { get; init; } = true;

    /// <summary>Symbol servers to download DACs and missing module images from; null for the default.</summary>
    public IReadOnlyList<Uri>? SymbolServers { get; init; }

    /// <summary>Directory for downloaded symbol files; null for the default.</summary>
    public string? SymbolCache { get; init; }

    /// <summary>Whether to use only this machine and the symbol cache.</summary>
    public bool Offline { get; init; }

    /// <summary>Full path of the folder with the program's files, for the code the dump leaves to them; null when none is given.</summary>
    public string? ProgramFolder { get; init; }
}

/// <summary>Parameters of <see cref="EngineProtocol.Analyze"/>.</summary>
public sealed record AnalyzeRequest
{
    /// <summary>IDs of the rules to run; null runs every rule.</summary>
    public IReadOnlyList<string>? Rules { get; init; }

    /// <summary>The most expensive rules to run.</summary>
    public RuleCost MaxCost { get; init; } = RuleCost.Heap;

    /// <summary>
    /// The most seconds the analysis may take; null for no limit. Rules it stops are reported as cancelled with
    /// <see cref="OutcomeReason.TimeLimit"/>. A rule stuck in native code does not stop, so a host also stops the
    /// request a little after the limit, and builds the report from the progress it received (see
    /// <see cref="EngineAnalysis"/>).
    /// </summary>
    public double? TimeLimitSeconds { get; init; }

    /// <summary>
    /// The time limit as the caller set it, in seconds, which the verdict names when checks ran past it; absent names
    /// <see cref="TimeLimitSeconds"/>, which can be the part of it left when the analysis started.
    /// </summary>
    public double? StatedTimeLimitSeconds { get; init; }
}

/// <summary>Parameters of <see cref="EngineProtocol.Modules"/>.</summary>
public sealed record ModulesRequest
{
    /// <summary>Only modules whose file name contains one of these, ignoring case; empty for all.</summary>
    public IReadOnlyList<string> Names { get; init; } = [];

    /// <summary>
    /// Only the modules loaded at these addresses, as <see cref="ExtractRequest.ImageBases"/> gives them; empty to choose
    /// by <see cref="Names"/>. Not given together with <see cref="Names"/>.
    /// </summary>
    public IReadOnlyList<string> ImageBases { get; init; } = [];

    /// <summary>Whether to read what each listed module's file says about itself into <see cref="Modules.ModuleReport.Images"/>.</summary>
    public bool Image { get; init; }
}

/// <summary>Parameters of <see cref="EngineProtocol.Extract"/>.</summary>
public sealed record ExtractRequest
{
    /// <summary>Only modules whose file name contains one of these, ignoring case; empty for all.</summary>
    public IReadOnlyList<string> Names { get; init; } = [];

    /// <summary>
    /// Only the modules loaded at these addresses (<c>0x</c> and hexadecimal digits, as the module report gives each
    /// module's <c>imageBase</c>); empty to choose by <see cref="Names"/>. Not given together with <see cref="Names"/>.
    /// </summary>
    public IReadOnlyList<string> ImageBases { get; init; } = [];

    /// <summary>Full path of the folder to write the modules into: missing, which creates it, or empty.</summary>
    public required string Folder { get; init; }
}

/// <summary>Parameters of <see cref="EngineProtocol.Roots"/>.</summary>
public sealed record RootsRequest
{
    /// <summary>Where the object starts: <c>0x</c> and up to 16 hexadecimal digits.</summary>
    public required string Address { get; init; }

    /// <summary>Roots left out before those listed, the nearest.</summary>
    public int Skip { get; init; }

    /// <summary>Most roots listed, each with its chain; 0 for all.</summary>
    public int MaxPaths { get; init; } = RootPathOptions.DefaultMaxPaths;

    /// <summary>Most steps listed of each chain; 0 for all.</summary>
    public int MaxSteps { get; init; } = RootPathOptions.DefaultMaxSteps;
}

/// <summary>Parameters of <see cref="EngineProtocol.Referrers"/>.</summary>
public sealed record ReferrersRequest
{
    /// <summary>Where the object starts: <c>0x</c> and up to 16 hexadecimal digits.</summary>
    public required string Address { get; init; }

    /// <summary>Only referrers of this type, by its full name; null for every type.</summary>
    public string? Type { get; init; }

    /// <summary>Number of matching referrers to skip.</summary>
    public int Skip { get; init; }

    /// <summary>Most referrers listed; 0 for all.</summary>
    public int Top { get; init; } = ReferrerOptions.DefaultTop;
}

/// <summary>Parameters of <see cref="EngineProtocol.Query"/>.</summary>
public sealed record QueryRequest
{
    /// <summary>The query, as a file of <c>dumpminer query --file</c> has it.</summary>
    public required HeapQuery Query { get; init; }

    /// <summary>Number of objects or groups to leave out first.</summary>
    public int Skip { get; init; }

    /// <summary>Most objects or groups listed; 0 for all.</summary>
    public int Top { get; init; } = HeapQueryOptions.DefaultTop;

    /// <summary>Most characters of a text given; 0 for all.</summary>
    public int MaxTextLength { get; init; } = HeapQueryOptions.DefaultMaxTextLength;

    /// <summary>Whether to leave out what is in strings, and to refuse a query whose answer would tell it.</summary>
    public bool WithholdText { get; init; }
}

/// <summary>Parameters of <see cref="EngineProtocol.WhatIf"/>.</summary>
public sealed record WhatIfRequest
{
    /// <summary>The references to remove: <c>root:</c>, <c>field:</c> or <c>owner:</c> text, as <see cref="HeapCut"/> parses it.</summary>
    public required IReadOnlyList<string> Cuts { get; init; }

    /// <summary>Freed types and owners left out before those listed, the largest; as many of each.</summary>
    public int Skip { get; init; }

    /// <summary>Most freed types and most owners listed; 0 for all.</summary>
    public int Top { get; init; } = RetainedOptions.DefaultTop;

    /// <summary>Fewest freed bytes for a type, or retained bytes for an owner, to be listed.</summary>
    public long MinBytes { get; init; } = RetainedOptions.DefaultMinBytes;
}

/// <summary>Parameters of <see cref="EngineProtocol.Reproduce"/>.</summary>
public sealed record ReproduceRequest
{
    /// <summary>How to start a rerun process: the DumpMiner command-line tool's <c>rerun</c> command.</summary>
    public required EngineLaunch Worker { get; init; }

    /// <summary>The managed ID of the thread whose exception to run again; null for the crash's thread, else the first with an exception.</summary>
    public int? Thread { get; init; }

    /// <summary>Full path of a folder with the program's build to run; null for the dump's own build.</summary>
    public string? Program { get; init; }

    /// <summary>Full path of a folder with a fixed build, to run each frame that reproduces again with; null for none.</summary>
    public string? Fixed { get; init; }

    /// <summary>The only frame to run, by position in the exception's stack trace; null for every frame of the program.</summary>
    public int? Frame { get; init; }

    /// <summary>Seconds each rerun may take.</summary>
    public int TimeLimitSeconds { get; init; } = (int)ReproduceOptions.DefaultTimeLimit.TotalSeconds;
}

/// <summary>Parameters of <see cref="EngineProtocol.Census"/>.</summary>
public sealed record CensusRequest
{
    /// <summary>Whether to measure owners too, which takes a second pass over the heap.</summary>
    public bool Owners { get; init; } = true;
}

/// <summary>Parameters of <see cref="EngineProtocol.ReadMethod"/>.</summary>
public sealed record MethodRequest
{
    /// <summary>The method's descriptor, or an address in its native code: <c>0x</c> and up to 16 hexadecimal digits.</summary>
    public required string Address { get; init; }
}

/// <summary>Parameters of <see cref="EngineProtocol.Decompile"/>.</summary>
public sealed record DecompileRequest
{
    /// <summary>
    /// The method or type to decompile, as <see cref="DecompileReport.Read"/> takes it. A module is refused: its project
    /// is files, and the engine writes none.
    /// </summary>
    public required string Target { get; init; }

    /// <summary>Whether to replace string literals with <see cref="DecompileReport.WithheldString"/>.</summary>
    public bool WithholdStrings { get; init; }
}

/// <summary>Parameters of <see cref="EngineProtocol.Usages"/>.</summary>
public sealed record UsagesRequest
{
    /// <summary>The member, as <see cref="MemberUsageReport.Read"/> takes it.</summary>
    public required string Target { get; init; }

    /// <summary>Number of places of each kind to leave out first.</summary>
    public int Skip { get; init; }

    /// <summary>Most places of each kind listed; 0 for all.</summary>
    public int Top { get; init; } = MemberUsageOptions.DefaultTop;
}

/// <summary>Parameters of <see cref="EngineProtocol.Runtime"/>.</summary>
public sealed record RuntimeRequest
{
    /// <summary>A type's method table as <c>0x…</c>, or its full name; null for the domains and their loader heaps.</summary>
    public string? Type { get; init; }
}

/// <summary>Parameters of <see cref="EngineProtocol.WhatIs"/>.</summary>
public sealed record WhatIsRequest
{
    /// <summary>An address or a metadata token as <c>0x…</c>, or a module's file name, <c>!</c> and a token.</summary>
    public required string Value { get; init; }
}

/// <summary>Parameters of <see cref="EngineProtocol.ReadMemory"/>.</summary>
public sealed record MemoryReadRequest
{
    /// <summary>The first address to read: <c>0x</c> and up to 16 hexadecimal digits.</summary>
    public required string Address { get; init; }

    /// <summary>Bytes to read, from 1 to <see cref="MemoryReadReport.MaxLength"/>; rounded up to whole values of <see cref="Unit"/>.</summary>
    public int Length { get; init; } = MemoryReadReport.DefaultLength;

    /// <summary>How to show the bytes.</summary>
    public MemoryUnit Unit { get; init; } = MemoryUnit.Bytes;

    /// <summary>Where to save the bytes read, a full path to a file that does not exist; null to save nothing.</summary>
    public MemorySave? Save { get; init; }
}

/// <summary>Parameters of <see cref="EngineProtocol.Metadata"/>.</summary>
public sealed record MetadataRequest
{
    /// <summary>A module's file name, or a type, as <see cref="MetadataReport.Read"/> takes it.</summary>
    public required string Target { get; init; }

    /// <summary>Only a module's types whose full name contains this text, ignoring case; null for all.</summary>
    public string? Name { get; init; }

    /// <summary>Matching types of a module to leave out before the first one listed.</summary>
    public int Skip { get; init; }

    /// <summary>Most types of a module listed; 0 for all.</summary>
    public int Top { get; init; } = MetadataReport.DefaultTop;

    /// <summary>Members of a type to leave out before the first one listed, as <see cref="MetadataOptions.MemberSkip"/> counts them.</summary>
    public int MemberSkip { get; init; }

    /// <summary>Most members of a type listed; 0 for all.</summary>
    public int MemberTop { get; init; }

    /// <summary>Whether to replace string constants and string arguments of attributes with <see cref="DecompileReport.WithheldString"/>.</summary>
    public bool WithholdStrings { get; init; }
}

/// <summary>Parameters of <see cref="EngineProtocol.ReadObject"/>.</summary>
public sealed record ObjectRequest
{
    /// <summary>Where the object starts: <c>0x</c> and up to 16 hexadecimal digits.</summary>
    public required string Address { get; init; }

    /// <summary>The first array element read.</summary>
    public int ElementOffset { get; init; }

    /// <summary>Most array elements read; 0 for all.</summary>
    public int MaxElements { get; init; } = ObjectOptions.DefaultMaxElements;

    /// <summary>Most characters of a string read; 0 for all.</summary>
    public int MaxTextLength { get; init; } = ObjectOptions.DefaultMaxTextLength;

    /// <summary>
    /// Whether to measure what the object keeps alive. The first such request measures the whole heap; the engine keeps
    /// the result until the dump closes, so later objects and retained reports cost little.
    /// </summary>
    public bool Retained { get; init; }

    /// <summary>
    /// Where to save the object, and how: a full path to a file that does not exist. A file that exists or cannot be
    /// written fails the request with <c>output-not-writable</c>, and nothing is written.
    /// </summary>
    public ObjectSave? Save { get; init; }
}

/// <summary>Parameters of <see cref="EngineProtocol.CompareObjects"/>.</summary>
public sealed record CompareObjectsRequest
{
    /// <summary>Where the first object starts: <c>0x</c> and up to 16 hexadecimal digits.</summary>
    public required string Left { get; init; }

    /// <summary>Where the second object starts, as <see cref="Left"/>; it can be the same object.</summary>
    public required string Right { get; init; }

    /// <summary>The index from which differing elements of two arrays are listed.</summary>
    public int ElementOffset { get; init; }

    /// <summary>Most differing elements listed; 0 for all. Every element is compared.</summary>
    public int MaxElements { get; init; } = ComparisonOptions.DefaultMaxElements;
}

/// <summary>Parameters of <see cref="EngineProtocol.Stack"/>.</summary>
public sealed record StackRequest
{
    /// <summary>The thread's managed ID; null when <see cref="OSThread"/> names the thread.</summary>
    public int? Thread { get; init; }

    /// <summary>Instead of <see cref="Thread"/>, the thread's operating system ID.</summary>
    public uint? OSThread { get; init; }

    /// <summary>Number of frames to leave out first, from the innermost.</summary>
    public int Skip { get; init; }

    /// <summary>Most frames listed; 0 for all.</summary>
    public int Top { get; init; } = StackOptions.DefaultTop;
}

/// <summary>
/// Progress of an analysis, sent as <see cref="EngineProtocol.AnalyzeProgressNotification"/>: either a rule's
/// outcome, or the verdict at the end of a stage of rules of one cost.
/// </summary>
public sealed record AnalyzeProgress
{
    /// <summary>ID of the analyze request this progress belongs to.</summary>
    public required long RequestId { get; init; }

    /// <summary>The outcome of a rule that completed; null for a stage.</summary>
    public RuleRun? Run { get; init; }

    /// <summary>The cost of the stage that completed; null for a rule.</summary>
    public RuleCost? StageCost { get; init; }

    /// <summary>The verdict at the end of the stage; null for a rule.</summary>
    public Verdict? Verdict { get; init; }

    /// <summary>The findings the rule reported; empty for a stage.</summary>
    public IReadOnlyList<Finding> Findings { get; init; } = [];

    /// <summary>The evidence the rule added, keyed by ID, in the order it was added; empty for a stage.</summary>
    public IReadOnlyDictionary<string, Evidence> Evidence { get; init; } = new Dictionary<string, Evidence>();

    /// <summary>The causal links the rule reported; empty for a stage.</summary>
    public IReadOnlyList<CausalLink> Links { get; init; } = [];

    /// <summary>How long the rule ran, in milliseconds; null for a stage and for a rule that did not run.</summary>
    public double? Ms { get; init; }

    /// <summary>The rule's outcome as the runner reported it; null for a stage.</summary>
    public RuleCompleted? ToRuleCompleted() =>
        Run is null ? null : new RuleCompleted(Run, Findings, Evidence) { Links = Links, Ms = Ms };
}

/// <summary>
/// Serializes the engine protocol's own messages, and the <see cref="HeapCensus"/>, which passes only between processes
/// of one build; other results use <see cref="AnalysisJsonContext"/>.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(EngineInfo))]
[JsonSerializable(typeof(OpenRequest))]
[JsonSerializable(typeof(AnalyzeRequest))]
[JsonSerializable(typeof(ModulesRequest))]
[JsonSerializable(typeof(ExtractRequest))]
[JsonSerializable(typeof(LockOptions))]
[JsonSerializable(typeof(TypeOptions))]
[JsonSerializable(typeof(ObjectListOptions))]
[JsonSerializable(typeof(HandleOptions))]
[JsonSerializable(typeof(StringOptions))]
[JsonSerializable(typeof(QueryRequest))]
[JsonSerializable(typeof(FieldListOptions))]
[JsonSerializable(typeof(SyncBlockOptions))]
[JsonSerializable(typeof(HeapVerificationOptions))]
[JsonSerializable(typeof(FinalizerQueueOptions))]
[JsonSerializable(typeof(SegmentOptions))]
[JsonSerializable(typeof(ExceptionListOptions))]
[JsonSerializable(typeof(ThreadPoolOptions))]
[JsonSerializable(typeof(TimerOptions))]
[JsonSerializable(typeof(AsyncOptions))]
[JsonSerializable(typeof(ObjectRequest))]
[JsonSerializable(typeof(CompareObjectsRequest))]
[JsonSerializable(typeof(StackRequest))]
[JsonSerializable(typeof(MethodRequest))]
[JsonSerializable(typeof(DecompileRequest))]
[JsonSerializable(typeof(UsagesRequest))]
[JsonSerializable(typeof(MetadataRequest))]
[JsonSerializable(typeof(RuntimeRequest))]
[JsonSerializable(typeof(WhatIsRequest))]
[JsonSerializable(typeof(MemoryReadRequest))]
[JsonSerializable(typeof(RootsRequest))]
[JsonSerializable(typeof(ReferrersRequest))]
[JsonSerializable(typeof(RetainedOptions))]
[JsonSerializable(typeof(WhatIfRequest))]
[JsonSerializable(typeof(MemoryOptions))]
[JsonSerializable(typeof(ReproduceRequest))]
[JsonSerializable(typeof(CensusRequest))]
[JsonSerializable(typeof(HeapCensus))]
[JsonSerializable(typeof(AnalyzeProgress))]
[JsonSerializable(typeof(ErrorDetail))]
[JsonSerializable(typeof(Empty))]
public sealed partial class EngineJsonContext : JsonSerializerContext;

/// <summary>The parameters of a method that takes none, or the result of one that returns nothing.</summary>
public sealed record Empty;
