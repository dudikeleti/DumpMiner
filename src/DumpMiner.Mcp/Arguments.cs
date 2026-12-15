// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel;
using System.Text.Json.Serialization;
using DumpMiner.Analysis;
using DumpMiner.Diff;
using DumpMiner.Serialization;

namespace DumpMiner.Mcp;

/// <summary>Arguments of <c>open_dump</c>.</summary>
internal sealed record OpenDumpArguments
{
    [Description("Absolute path of the dump file on this machine (.dmp, a Linux core dump, or a macOS dump).")]
    public required string Path { get; init; }
}

/// <summary>Arguments of the tools that take only a handle.</summary>
internal sealed record HandleArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }
}

/// <summary>Arguments of <c>analyze_dump</c>.</summary>
internal sealed record AnalyzeDumpArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("Run only these rules, such as DM0003; see list_rules. Omit to run every rule, which is usually right.")]
    public IReadOnlyList<string>? Rules { get; init; }

    [Description("stacks runs only the rules that read thread stacks (seconds on any dump); heap, the default, also walks the managed heap.")]
    public RuleCost MaxCost { get; init; } = RuleCost.Heap;
}

/// <summary>Arguments of <c>get_finding</c>.</summary>
internal sealed record GetFindingArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("ID of a finding from analyze_dump, such as F1.")]
    public required string FindingId { get; init; }

    [Description("Most stack frames to return per stack, innermost first (1-200, default 30).")]
    public int MaxFrames { get; init; } = Limits.DefaultFrames;
}

/// <summary>Arguments of <c>get_evidence</c>.</summary>
internal sealed record GetEvidenceArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("IDs of evidence items from analyze_dump or get_finding, such as E1 (1-50 IDs).")]
    public required IReadOnlyList<string> EvidenceIds { get; init; }

    [Description("Most stack frames to return per stack, innermost first (1-200, default 30).")]
    public int MaxFrames { get; init; } = Limits.DefaultFrames;
}

/// <summary>Arguments of <c>list_modules</c>.</summary>
internal sealed record ListModulesArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("Only modules whose file name contains this text, ignoring case.")]
    public string? NameContains { get; init; }

    [Description("Most modules to return (1-200, default 20).")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>extract_modules</c>.</summary>
internal sealed record ExtractModulesArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("Extract the modules whose file name contains one of these texts, ignoring case, such as MyApp.dll (1-20 texts); list_modules lists the names.")]
    public required IReadOnlyList<string> Names { get; init; }

    [Description("Most modules one call writes (1-200, default 20). When names match more, the call is refused before anything is written.")]
    public int MaxModules { get; init; } = Limits.DefaultItems;
}

/// <summary>Arguments of <c>list_threads</c>.</summary>
internal sealed record ListThreadsArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("groups, the default, lists the live managed threads grouped by identical stack; table lists every thread in a row, as SOS's clrthreads does: running and ended threads the runtime knows, then OS threads it does not, with OS ID, roles, state, GC mode and current exception.")]
    public ThreadsView View { get; init; } = ThreadsView.Groups;

    [Description("Most groups of threads, or rows of the table, to return (1-200, default 20).")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("Most stack frames to return per group, innermost first (1-200, default 30); the table lists no frames.")]
    public int MaxFrames { get; init; } = Limits.DefaultFrames;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>What <c>list_threads</c> returns.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<ThreadsView>))]
internal enum ThreadsView
{
    /// <summary>The live managed threads grouped by identical stack.</summary>
    Groups,

    /// <summary>Every thread in a row of a table.</summary>
    Table,
}

/// <summary>Arguments of <c>list_locks</c>.</summary>
internal sealed record ListLocksArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("Most locks to return (1-200, default 20).")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>list_types</c>.</summary>
internal sealed record ListTypesArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("Only types whose full name contains this text, ignoring case.")]
    public string? NameContains { get; init; }

    [Description("Only types whose objects counted take at least this many bytes (default 0).")]
    public long MinBytes { get; init; }

    [Description("Which objects to count: live (the default: a root reaches them), dead (none does; the next collection of their generation frees them) or all, as SOS dumpheap -stat without -live. all also gives every row's live and dead counts, and the free space between objects.")]
    public Liveness Liveness { get; init; }

    [Description("Count only the objects in this part of the heap, as SOS dumpgen: gen0, gen1, gen2, large, pinned or frozen; omit for the whole heap.")]
    public ObjectGeneration? Generation { get; init; }

    [Description("List each type once per method table, with its module, as SOS dumpheap -stat does, rather than adding up types of the same name from several load contexts.")]
    public bool ByMethodTable { get; init; }

    [Description("Most types to return (1-200, default 20).")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>list_objects</c>.</summary>
internal sealed record ListObjectsArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("The full name of the type, exactly as list_types gives it, such as System.Byte[] or (unknown type). Omit it, with minBytes, to list the largest objects of every type.")]
    public string? Type { get; init; }

    [Description("A method table (0x...), as list_types with byMethodTable gives it, instead of a type name: the objects of that one type, as SOS dumpheap -mt.")]
    public string? MethodTable { get; init; }

    [Description("Only objects of at least this many bytes, with their headers (default 0). Needed above 0 when type and methodTable are omitted.")]
    public long MinBytes { get; init; }

    [Description("Only objects of at most this many bytes, with their headers; at least minBytes. Omit for no limit.")]
    public long? MaxBytes { get; init; }

    [Description("Which objects to list: live (the default), dead (no root reaches them) or all; with all each object says whether it is live.")]
    public Liveness Liveness { get; init; }

    [Description("List only the objects in this part of the heap: gen0, gen1, gen2, large, pinned or frozen; omit for the whole heap.")]
    public ObjectGeneration? Generation { get; init; }

    [Description("Most objects to return (1-200, default 20).")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>list_strings</c>.</summary>
internal sealed record ListStringsArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("Which strings to count: live (the default), dead (no root reaches them) or all, as SOS dumpheap -strings.")]
    public Liveness Liveness { get; init; }

    [Description("Only values kept at least this many times (1 or more, default 2: values kept more than once).")]
    public int MinCount { get; init; } = StringOptions.DefaultMinCount;

    [Description("Most characters of each value to return, 0-4096 (default 100); the text is withheld unless the user started the server with --include-object-contents.")]
    public int MaxLength { get; init; } = StringOptions.DefaultMaxLength;

    [Description("Most values to return (1-200, default 20).")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>list_sync_blocks</c>.</summary>
internal sealed record ListSyncBlocksArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("Only the entries whose monitor a thread holds, as SOS syncblk without -all.")]
    public bool HeldOnly { get; init; }

    [Description("Most entries to return (1-200, default 20).")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>verify_heap</c>.</summary>
internal sealed record VerifyHeapArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("Most corruptions to return (1-200, default 20).")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>list_handles</c>.</summary>
internal sealed record ListHandlesArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("Only GC handles of these kinds; omit for every kind.")]
    public IReadOnlyList<GCHandleKind>? Kinds { get; init; }

    [Description("Only GC handles whose object has this full type name, exactly as list_types gives it.")]
    public string? Type { get; init; }

    [Description("Most handles to return (1-200, default 20).")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>get_finalizer_queue</c>.</summary>
internal sealed record GetFinalizerQueueArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("types, the default, counts the objects by type; objects lists them, those queued for the finalizer thread first.")]
    public FinalizerList List { get; init; } = FinalizerList.Types;

    [Description("Only objects queued for the finalizer thread, not those only registered for finalization.")]
    public bool ReadyOnly { get; init; }

    [Description("With list=objects, only objects of this full type name, exactly as the types list gives it.")]
    public string? Type { get; init; }

    [Description("Most types or objects to return (1-200, default 20).")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>The list that <c>get_finalizer_queue</c> returns.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<FinalizerList>))]
internal enum FinalizerList
{
    /// <summary>The finalizable objects counted by type.</summary>
    Types,

    /// <summary>The finalizable objects themselves.</summary>
    Objects,
}

/// <summary>Arguments of <c>list_segments</c>.</summary>
internal sealed record ListSegmentsArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("Most segments or regions to return (1-200, default 20).")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>get_runtime</c>.</summary>
internal sealed record GetRuntimeArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("A type's method table (0x...), as list_types, list_objects, get_object and get_metadata give it, or a loaded type's full name; leave it out for the application domains and their loader heaps.")]
    public string? Type { get; init; }

    [Description("Most slots of the type's method table to return (1-200, default 20).")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>what_is</c>.</summary>
internal sealed record WhatIsArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("An address (0x...), such as one from a log, a native debugger or another tool's result; a metadata token (0x02... type, 0x04... field, 0x06... method), looked up in every module; or a module's file name, ! and a token, as App.dll!0x06000002.")]
    public required string Value { get; init; }
}

/// <summary>Arguments of <c>read_memory</c>.</summary>
internal sealed record ReadMemoryArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("The first address to read (0x...), such as an object's address, a frame's stackPointer or instructionPointer, or a value what_is or another tool gives.")]
    public required string Address { get; init; }

    [Description("Bytes to read, from 1 to 65536 (64 KiB), default 128; rounded up to whole values of unit.")]
    public int Length { get; init; } = MemoryReadReport.DefaultLength;

    [Description("How to show the bytes: bytes (as db, 16 a row), words (dw), dwords (dd), qwords (dq), or pointers, one a row with what each points to (dps). Default bytes.")]
    public MemoryUnit Unit { get; init; } = MemoryUnit.Bytes;

    [Description("Most rows to return (1-200, default 20).")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>save_memory</c>.</summary>
internal sealed record SaveMemoryArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("The first address to save (0x...).")]
    public required string Address { get; init; }

    [Description("Bytes to save, from 1 to 65536 (64 KiB).")]
    public required int Length { get; init; }

    [Description("Write zeros for the bytes the dump does not hold, and count them, instead of refusing to save a range the dump does not hold whole (default false).")]
    public bool FillUnreadable { get; init; }
}

/// <summary>Arguments of <c>list_exceptions</c>.</summary>
internal sealed record ListExceptionsArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("Only exceptions of this full type name, such as System.InvalidOperationException.")]
    public string? Type { get; init; }

    [Description("Only exceptions that are still in use; by default garbage ones are listed too, after them.")]
    public bool LiveOnly { get; init; }

    [Description("Most exceptions to return (1-200, default 20).")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>get_threadpool</c>.</summary>
internal sealed record GetThreadPoolArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("Only the work items of this queue: high-priority, global, low-priority, assignable or local; omit for every queue.")]
    public WorkQueueKind? Queue { get; init; }

    [Description("Only the work items that will run this method, as Namespace.Type.Method, as callbacks names it.")]
    public string? Callback { get; init; }

    [Description("Most work items to return (1-200, default 20).")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>list_timers</c>.</summary>
internal sealed record ListTimersArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("Only timers of this kind: timer, timers-timer, periodic-timer, task-delay or cancel-after; omit for every kind.")]
    public TimerKind? Kind { get; init; }

    [Description("Only the timers that call this method, as Namespace.Type.Method, as callbacks names it.")]
    public string? Callback { get; init; }

    [Description("Most timers to return (1-200, default 20).")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>list_async</c>.</summary>
internal sealed record ListAsyncArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("Only chains with a call of this async method, as Namespace.Type.Method, as methods names it.")]
    public string? Method { get; init; }

    [Description("Only the chain with the task or state machine box at this address (0x...).")]
    public string? Address { get; init; }

    [Description("Also chains of tasks with no async method call, as SOS's dumpasync --tasks lists them.")]
    public bool IncludeTaskOnlyChains { get; init; }

    [Description("Only chains that no root reaches, which nothing can resume.")]
    public bool GarbageOnly { get; init; }

    [Description("Most chains to return (1-200, default 20).")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("Most frames of each chain (1-200, default 30); frameCount says how many it has.")]
    public int MaxFrames { get; init; } = Limits.DefaultFrames;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>get_object</c>.</summary>
internal sealed record GetObjectArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("Where the object starts, such as 0x7f3a2c01d2e8, as findings, evidence and other objects' fields give it.")]
    public required string Address { get; init; }

    [Description("Most elements of an array to return (1-200, default 20).")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("Most characters of a string to return (1-65536, default 1024), when the server includes object contents.")]
    public int MaxTextLength { get; init; } = ObjectOptions.DefaultMaxTextLength;

    [Description("Most frames of an exception object's stack to return, innermost first (1-200, default 30).")]
    public int MaxFrames { get; init; } = Limits.DefaultFrames;

    [Description("Also measure what the object keeps alive (bytes and objects) and the object or root that keeps it alive (default false). The first such call on a dump walks the whole heap.")]
    public bool Retained { get; init; }

    [Description("nextCursor of the previous page of an array's elements, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>save_object</c>.</summary>
internal sealed record SaveObjectArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("Where the object starts, such as 0x7f3a2c01d2e8, as findings, evidence and other objects' fields give it.")]
    public required string Address { get; init; }

    [Description("Write the object as the heap stores it (header word, method table pointer and the rest of it) also for a string or an array, instead of a string's text as UTF-8 or the elements of an array of numbers, characters or Booleans (default false).")]
    public bool Raw { get; init; }
}

/// <summary>Arguments of <c>compare_objects</c>.</summary>
internal sealed record CompareObjectsArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("Where the first object starts, such as 0x7f3a2c01d2e8, as findings, evidence and other objects' fields give it.")]
    public required string Left { get; init; }

    [Description("Where the second object starts, in the same dump.")]
    public required string Right { get; init; }

    [Description("Most differing elements of two arrays to return (1-200, default 20). Every element is compared.")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("nextCursor of the previous page of differing elements, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>get_stack</c>.</summary>
internal sealed record GetStackArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("The thread's managed ID, as list_threads, list_locks and findings give it. Give it or osThread.")]
    public int? Thread { get; init; }

    [Description("Instead of thread, the thread's operating system ID: 0x followed by hexadecimal digits, as native debuggers and crash reports print it, or decimal digits, as osThreadId in list_threads. An OS thread the runtime has no record of returns its row and no frames.")]
    public string? OsThread { get; init; }

    [Description("Most frames to return, innermost first (1-200, default 20).")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("nextCursor of the previous page of frames, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>reproduce_exception</c>.</summary>
internal sealed record ReproduceExceptionArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("Managed ID of the thread whose exception to run again, as list_threads and findings give it. By default, the thread the crash record names, else the first thread with an exception.")]
    public int? Thread { get; init; }

    [Description("Only this frame, by its position in the exception's stack trace (0 is the innermost). By default, the program's own frames, innermost first, until one throws the exception again.")]
    public int? Frame { get; init; }

    [Description("Full path of a folder with a build of the program to run instead of the dump's own build.")]
    public string? Program { get; init; }

    [Description("Full path of a folder with a fixed build of the program: each frame that throws the dump's exception again also runs with it, to tell whether the fix stops the exception.")]
    public string? Fixed { get; init; }

    [Description("Seconds each rerun may take (1-300, default 20).")]
    public int TimeLimitSeconds { get; init; } = 20;
}

/// <summary>Arguments of <c>get_method</c>.</summary>
internal sealed record GetMethodArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("The method's descriptor (methodDesc of a method reference), or an address in its native code such as a frame's instructionPointer, as 0x and hexadecimal digits.")]
    public required string Address { get; init; }

    [Description("il, the default, returns the method's IL with exception clauses and locals; native returns its native instructions with what each call reaches.")]
    public MethodList List { get; init; } = MethodList.IL;

    [Description("Most instructions to return (1-1000, default 200).")]
    public int MaxItems { get; init; } = Limits.DefaultInstructions;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>The instructions that <c>get_method</c> returns.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<MethodList>))]
internal enum MethodList
{
    /// <summary>The IL, with its exception clauses and local variables.</summary>
    IL,

    /// <summary>The native instructions, with what each call or jump out of the method reaches.</summary>
    Native,
}

/// <summary>Arguments of <c>decompile</c>.</summary>
internal sealed record DecompileArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("A method, by its descriptor (methodDesc of a method reference) or an address in its native code such as a frame's instructionPointer, as 0x and hexadecimal digits; or a type, by its full name such as Namespace.Type, Namespace.Outer+Inner for a nested type or Namespace.List`1 for a generic one, optionally after its module's file name and !, such as App.dll!Namespace.Type.")]
    public required string Target { get; init; }

    [Description("Most lines of C# to return (1-2000, default 400).")]
    public int MaxLines { get; init; } = Limits.DefaultLines;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>get_metadata</c>.</summary>
internal sealed record GetMetadataArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("A module, by its file name such as App.dll; or a type, by its full name such as Namespace.Type, Namespace.Outer+Inner for a nested type or Namespace.List`1 for a generic one, or by its metadata token (0x02...), optionally after its module's file name and !, such as App.dll!Namespace.Type.")]
    public required string Target { get; init; }

    [Description("For a module: only types whose full name contains this text, ignoring case.")]
    public string? Name { get; init; }

    [Description("Most items to return (1-200, default 20): a module's types, or a type's members.")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>find_roots</c>.</summary>
internal sealed record FindRootsArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("Where the object starts, such as 0x7f3a2c01d2e8, as findings, evidence and other objects' fields give it.")]
    public required string Address { get; init; }

    [Description("Most roots to return, each with its shortest chain (1-200, default 10).")]
    public int MaxItems { get; init; } = RootPathOptions.DefaultMaxPaths;

    [Description("Most steps of each chain to return, a third nearest the root and the rest nearest the object (1-200, default 30).")]
    public int MaxSteps { get; init; } = RootPathOptions.DefaultMaxSteps;

    [Description("nextCursor of the previous page of roots, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>find_referrers</c>.</summary>
internal sealed record FindReferrersArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("Where the object starts, such as 0x7f3a2c01d2e8, as findings, evidence and other objects' fields give it.")]
    public required string Address { get; init; }

    [Description("List only the referrers of this type, by its full name as byType gives it.")]
    public string? Type { get; init; }

    [Description("Most referrers to return (1-200, default 50).")]
    public int MaxItems { get; init; } = ReferrerOptions.DefaultTop;

    [Description("nextCursor of the previous page of referrers, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>get_memory</c>.</summary>
internal sealed record GetMemoryArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("Whether to walk the managed heap to measure the free space between objects (default true). The walk takes seconds on a large heap; false skips it and leaves free space unknown.")]
    public bool FreeSpace { get; init; } = true;
}

/// <summary>Arguments of <c>get_retained</c>.</summary>
internal sealed record GetRetainedArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("owners, the default, lists who keeps memory alive: a root and the chain of types below it; roots lists the roots themselves.")]
    public RetainedList List { get; init; } = RetainedList.Owners;

    [Description("Only owners or roots that retain at least this many bytes (default 1048576, 1 MiB).")]
    public long MinBytes { get; init; } = RetainedOptions.DefaultMinBytes;

    [Description("Most owners or roots to return (1-200, default 20).")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>The list that <c>get_retained</c> returns.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<RetainedList>))]
internal enum RetainedList
{
    /// <summary>Owners: a root and a chain of types by which it keeps objects alive.</summary>
    Owners,

    /// <summary>Roots and the bytes each alone keeps alive.</summary>
    Roots,
}

/// <summary>Arguments of <c>what_if</c>.</summary>
internal sealed record WhatIfArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("References to remove together (1-16): owner:<signature>, root:<name> or field:<Type>.<field>, as get_retained names them; for a field, a step's field with the type of the step before it.")]
    public required IReadOnlyList<string> Cuts { get; init; }

    [Description("Only freed types, and owners after the cut, of at least this many bytes (default 1048576, 1 MiB).")]
    public long MinBytes { get; init; } = RetainedOptions.DefaultMinBytes;

    [Description("Most freed types, and most owners after the cut, to return (1-200, default 20).")]
    public int MaxItems { get; init; } = Limits.DefaultItems;
}

/// <summary>Arguments of <c>diff_dumps</c>.</summary>
internal sealed record DiffDumpsArguments
{
    [Description("Handles returned by open_dump for 2 to 8 dumps of one process, in the order they were written; each must still be open.")]
    public required IReadOnlyList<string> Handles { get; init; }

    [Description("types, the default, lists how the live objects of each type changed; owners lists how what keeps them alive changed.")]
    public DiffList List { get; init; } = DiffList.Types;

    [Description("Whether to compare owners, what keeps the objects alive, as well as types (default true). Measuring them takes a second pass over each heap.")]
    public bool Owners { get; init; } = true;

    [Description("Bytes a type or an owner must gain over the dumps, its share in every interval, to count as growing (default 1048576, 1 MiB).")]
    public long MinBytes { get; init; } = DiffOptions.DefaultMinBytes;

    [Description("Objects a type or an owner must gain over the dumps, its share in every interval, to count as growing (default 1000).")]
    public long MinCount { get; init; } = DiffOptions.DefaultMinCount;

    [Description("Most types or owners to return, growing ones first (1-200, default 20).")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>The list that <c>diff_dumps</c> returns.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<DiffList>))]
internal enum DiffList
{
    /// <summary>How the live objects of each type changed.</summary>
    Types,

    /// <summary>How each owner, a root and a chain of types that keeps objects alive, changed.</summary>
    Owners,
}

/// <summary>Arguments of the tools that take none.</summary>
internal sealed record NoArguments;

/// <summary>Bounds of the arguments that size a result.</summary>
internal static class Limits
{
    public const int DefaultItems = 20;
    public const int MaxItems = 200;
    public const int DefaultInstructions = 200;
    public const int MaxInstructions = 1000;
    public const int DefaultLines = 400;
    public const int MaxLines = 2000;
    public const int DefaultFrames = 30;
    public const int MaxFrames = 200;
    public const int MaxEvidenceIds = 50;

    /// <summary>Most name texts of one <c>extract_modules</c> call.</summary>
    public const int MaxExtractNames = 20;
    public const int MaxTextLength = 65_536;

    /// <summary>Most steps of a chain that <c>find_roots</c> returns.</summary>
    public const int MaxSteps = 200;

    /// <summary>Most cuts of one <c>what_if</c> call.</summary>
    public const int MaxCuts = 16;

    /// <summary>Most dumps one <c>diff_dumps</c> call compares.</summary>
    public const int MaxDiffDumps = 8;
}
