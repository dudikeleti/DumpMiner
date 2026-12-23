// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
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

    [Description("Absolute path of a folder on this machine with the program's files, such as its publish folder or build output, searched with its subfolders. A dump leaves most code to the files, which only the computer that wrote it has: give the folder when the result's programFiles lists files not found, and ask the user where it is if you do not know. Only files of the builds the dump records are used. A dump open without this folder is opened again with it, under a new handle.")]
    public string? ProgramFolder { get; init; }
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

    [Range(1, Limits.MaxFrames)]
    [Description("Most stack frames to return per stack, innermost first.")]
    public int MaxFrames { get; init; } = Limits.DefaultFrames;
}

/// <summary>Arguments of <c>get_evidence</c>.</summary>
internal sealed record GetEvidenceArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Length(1, Limits.MaxEvidenceIds)]
    [Description("IDs of evidence items from analyze_dump or get_finding, such as E1.")]
    public required IReadOnlyList<string> EvidenceIds { get; init; }

    [Range(1, Limits.MaxFrames)]
    [Description("Most stack frames to return per stack, innermost first.")]
    public int MaxFrames { get; init; } = Limits.DefaultFrames;
}

/// <summary>Arguments of <c>list_modules</c>.</summary>
internal sealed record ListModulesArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("Only modules whose file name contains this text, ignoring case.")]
    public string? NameContains { get; init; }

    [Description("Also read what each module's PE file says about itself: headers, CLI and ReadyToRun headers, assembly attributes, PDB, signature, imports, exports, version resource.")]
    public bool Image { get; init; }

    [Range(1, Limits.MaxItems)]
    [Description("Most modules to return.")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>extract_modules</c>.</summary>
internal sealed record ExtractModulesArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Length(1, Limits.MaxExtractNames)]
    [Description("Extract the modules whose file name contains one of these texts, ignoring case, such as MyApp.dll; list_modules lists the names.")]
    public required IReadOnlyList<string> Names { get; init; }

    [Range(1, Limits.MaxItems)]
    [Description("Most modules one call writes. When names match more, the call is refused before anything is written.")]
    public int MaxModules { get; init; } = Limits.DefaultItems;
}

/// <summary>Arguments of <c>list_threads</c>.</summary>
internal sealed record ListThreadsArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("groups, the default, lists the live managed threads grouped by identical stack; table lists every thread in a row, as SOS's clrthreads does: running and ended threads the runtime knows, then OS threads it does not, with OS ID, roles, state, GC mode and current exception.")]
    public ThreadsView View { get; init; } = ThreadsView.Groups;

    [Range(1, Limits.MaxItems)]
    [Description("Most groups of threads, or rows of the table, to return.")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Range(1, Limits.MaxFrames)]
    [Description("Most stack frames to return per group, innermost first; the table lists no frames.")]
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

    [Range(1, Limits.MaxItems)]
    [Description("Most locks to return.")]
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

    [Range(0, double.PositiveInfinity)]
    [Description("Only types whose objects counted take at least this many bytes.")]
    public long MinBytes { get; init; }

    [Description("Which objects to count: live (the default: a root reaches them), dead (none does; the next collection of their generation frees them) or all, as SOS dumpheap -stat without -live. all also gives every row's live and dead counts, and the free space between objects.")]
    public Liveness Liveness { get; init; }

    [Description("Count only the objects in this part of the heap, as SOS dumpgen: gen0, gen1, gen2, large, pinned or frozen; omit for the whole heap.")]
    public ObjectGeneration? Generation { get; init; }

    [Description("List each type once per method table, with its module, as SOS dumpheap -stat does, rather than adding up types of the same name from several load contexts.")]
    public bool ByMethodTable { get; init; }

    [Range(1, Limits.MaxItems)]
    [Description("Most types to return.")]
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

    [Range(0, double.PositiveInfinity)]
    [Description("Only objects of at least this many bytes, with their headers. Needed above 0 when type and methodTable are omitted.")]
    public long MinBytes { get; init; }

    [Range(0, double.PositiveInfinity)]
    [Description("Only objects of at most this many bytes, with their headers; at least minBytes. Omit for no limit.")]
    public long? MaxBytes { get; init; }

    [Description("Which objects to list: live (the default), dead (no root reaches them) or all; with all each object says whether it is live.")]
    public Liveness Liveness { get; init; }

    [Description("List only the objects in this part of the heap: gen0, gen1, gen2, large, pinned or frozen; omit for the whole heap.")]
    public ObjectGeneration? Generation { get; init; }

    [Range(1, Limits.MaxItems)]
    [Description("Most objects to return.")]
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

    [Range(1, int.MaxValue)]
    [Description("Only values kept at least this many times; 2 lists the values kept more than once.")]
    public int MinCount { get; init; } = StringOptions.DefaultMinCount;

    [Range(0, StringOptions.MaxMaxLength)]
    [Description("Most characters of each value to return; the text is withheld unless the user started the server with --include-object-contents.")]
    public int MaxLength { get; init; } = StringOptions.DefaultMaxLength;

    [Range(1, Limits.MaxItems)]
    [Description("Most values to return.")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>list_fields</c>.</summary>
internal sealed record ListFieldsArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("Full type name, exactly as list_types gives it.")]
    public required string Type { get; init; }

    [Description("A field that references objects, such as Customer, to list the fields of those.")]
    public string? Path { get; init; }

    [Description("Also list the fields of types that derive from it.")]
    public bool Derived { get; init; } = true;

    [Description("Only fields whose name contains this text.")]
    public string? NameContains { get; init; }

    [Range(1, Limits.MaxItems)]
    [Description("Most fields to return.")]
    public int MaxItems { get; init; } = Limits.DefaultFields;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>query_heap</c>: a ready-made query, or one written out as the options of <c>dumpminer query</c> do.</summary>
internal sealed record QueryHeapArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("A ready-made query instead of a written one.")]
    public string? Ready { get; init; }

    [Description("Its parameters, as items=5000.")]
    public IReadOnlyList<string>? Set { get; init; }

    [Description("Full type name from list_types; omit for every type.")]
    public string? Type { get; init; }

    [Description("Derived types too.")]
    public bool Derived { get; init; }

    [Description("What an object must match, all of it: \"Status = Paid\", \"Customer.Name contains van\", \"Lines.count() >= 9\". Operators: = != < <= > >= contains starts-with ends-with same-as (as the object at an address has).")]
    public IReadOnlyList<string>? Where { get; init; }

    [Description("Text in any case.")]
    public bool IgnoreCase { get; init; }

    [Description("Up to 4 fields to count by.")]
    public IReadOnlyList<string>? GroupBy { get; init; }

    [Range(1, double.PositiveInfinity)]
    [Description("Smallest group to list.")]
    public long? MinCount { get; init; }

    [Description("A number to add up.")]
    public string? Sum { get; init; }

    [Description("A field (default size()); for groups count (default), bytes or sum.")]
    public string? OrderBy { get; init; }

    [Description("Smallest first.")]
    public bool Ascending { get; init; }

    [Description("Fields to give of each object.")]
    public IReadOnlyList<string>? Show { get; init; }

    [Description("Say what holds the objects.")]
    public bool Holders { get; init; }

    [Description("dead: no root reaches them.")]
    public Liveness Liveness { get; init; }

    [Range(1, Limits.MaxItems)]
    [Description("Most to return.")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("nextCursor of the previous page.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>list_sync_blocks</c>.</summary>
internal sealed record ListSyncBlocksArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("Only the entries whose monitor a thread holds, as SOS syncblk without -all.")]
    public bool HeldOnly { get; init; }

    [Range(1, Limits.MaxItems)]
    [Description("Most entries to return.")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>verify_heap</c>.</summary>
internal sealed record VerifyHeapArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Range(1, Limits.MaxItems)]
    [Description("Most corruptions to return.")]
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

    [Range(1, Limits.MaxItems)]
    [Description("Most handles to return.")]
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

    [Range(1, Limits.MaxItems)]
    [Description("Most types or objects to return.")]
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

    [Range(1, Limits.MaxItems)]
    [Description("Most segments or regions to return.")]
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

    [Range(1, Limits.MaxItems)]
    [Description("Most slots of the type's method table to return.")]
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

    [Range(1, MemoryReadReport.MaxLength)]
    [Description("Bytes to read, rounded up to whole values of unit.")]
    public int Length { get; init; } = MemoryReadReport.DefaultLength;

    [Description("How to show the bytes: bytes (as db, 16 a row), words (dw), dwords (dd), qwords (dq), or pointers, one a row with what each points to (dps).")]
    public MemoryUnit Unit { get; init; } = MemoryUnit.Bytes;

    [Range(1, Limits.MaxItems)]
    [Description("Most rows to return.")]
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

    [Range(1, MemoryReadReport.MaxLength)]
    [Description("Bytes to save.")]
    public required int Length { get; init; }

    [Description("Write zeros for the bytes the dump does not hold, and count them, instead of refusing to save a range the dump does not hold whole.")]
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

    [Range(1, Limits.MaxItems)]
    [Description("Most exceptions to return.")]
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

    [Range(1, Limits.MaxItems)]
    [Description("Most work items to return.")]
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

    [Range(1, Limits.MaxItems)]
    [Description("Most timers to return.")]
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

    [Description("Only the chain with the task, state machine box or suspended runtime-async method at this address (0x...).")]
    public string? Address { get; init; }

    [Description("Also chains of tasks with no async method call, as SOS's dumpasync --tasks lists them.")]
    public bool IncludeTaskOnlyChains { get; init; }

    [Description("Only chains that no root reaches, which nothing can resume.")]
    public bool GarbageOnly { get; init; }

    [Description("Only chains with a call whose wait has this verdict: hung, unheld-lock, only-static-fields, not-checked or can-end; omit for any.")]
    public AsyncWaitVerdict? Wait { get; init; }

    [Range(1, Limits.MaxItems)]
    [Description("Most chains to return.")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Range(1, Limits.MaxFrames)]
    [Description("Most frames of each chain; frameCount says how many it has.")]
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

    [Range(1, Limits.MaxItems)]
    [Description("Most elements of an array to return.")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Range(1, Limits.MaxTextLength)]
    [Description("Most characters of a string to return, when the server includes object contents.")]
    public int MaxTextLength { get; init; } = ObjectOptions.DefaultMaxTextLength;

    [Range(1, Limits.MaxFrames)]
    [Description("Most frames of an exception object's stack to return, innermost first.")]
    public int MaxFrames { get; init; } = Limits.DefaultFrames;

    [Description("Also measure what the object keeps alive (bytes and objects) and the object or root that keeps it alive. The first such call on a dump walks the whole heap.")]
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

    [Description("Write the object as the heap stores it (header word, method table pointer and the rest of it) also for a string or an array, instead of a string's text as UTF-8 or the elements of an array of numbers, characters or Booleans.")]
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

    [Range(1, Limits.MaxItems)]
    [Description("Most differing elements of two arrays to return. Every element is compared.")]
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

    [Range(1, Limits.MaxItems)]
    [Description("Most frames to return, innermost first.")]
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

    [Range(0, double.PositiveInfinity)]
    [Description("Only this frame, by its position in the exception's stack trace (0 is the innermost). By default, the program's own frames, innermost first, until one throws the exception again.")]
    public int? Frame { get; init; }

    [Description("Full path of a folder with a build of the program to run instead of the dump's own build.")]
    public string? Program { get; init; }

    [Description("Full path of a folder with a fixed build of the program: each frame that throws the dump's exception again also runs with it, to tell whether the fix stops the exception.")]
    public string? Fixed { get; init; }

    [Range(1, Limits.MaxRerunSeconds)]
    [Description("Seconds each rerun may take.")]
    public int TimeLimitSeconds { get; init; } = Limits.DefaultRerunSeconds;
}

/// <summary>Arguments of <c>get_method</c>.</summary>
internal sealed record GetMethodArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("The method's descriptor (methodDesc of a method reference), or an address in its native code such as a frame's instructionPointer, as 0x and hexadecimal digits.")]
    public required string Address { get; init; }

    [Description("il, the default, returns the IL the runtime compiles the method from, with exception clauses and locals; native returns its native instructions with what each call reaches; module-il returns the IL the method's module defines, when a profiler gave the method other IL.")]
    public MethodList List { get; init; } = MethodList.IL;

    [Range(1, Limits.MaxInstructions)]
    [Description("Most instructions to return.")]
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

    /// <summary>The IL the method's module defines, when a profiler gave the method other IL.</summary>
    ModuleIL,
}

/// <summary>Arguments of <c>decompile</c>.</summary>
internal sealed record DecompileArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("A method, by its descriptor (methodDesc of a method reference) or an address in its native code such as a frame's instructionPointer, as 0x and hexadecimal digits; or a type, by its full name such as Namespace.Type, Namespace.Outer+Inner for a nested type or Namespace.List`1 for a generic one, optionally after its module's file name and !, such as App.dll!Namespace.Type; or a method or a type by its metadata token after its module's file name and !, such as App.dll!0x06000123 for a method or App.dll!0x02000011 for a type.")]
    public required string Target { get; init; }

    [Range(1, Limits.MaxLines)]
    [Description("Most lines of C# to return.")]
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

    [Range(1, Limits.MaxItems)]
    [Description("Most items to return: a module's types, or a type's members.")]
    public int MaxItems { get; init; } = Limits.DefaultItems;

    [Description("nextCursor of the previous page, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>find_usages</c>.</summary>
internal sealed record FindUsagesArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("A field, a property or a method, as Namespace.Type.Member such as Shop.Order.Customer, with Namespace.Outer+Inner for a nested type and List`1 or List<T> for a generic one, optionally after its module's file name and !, such as App.dll!Shop.Order.Customer; a field or a method by its metadata token, such as App.dll!0x04000012; or a method by its descriptor (methodDesc of a method reference) or an address in its native code, as 0x and hexadecimal digits.")]
    public required string Target { get; init; }

    [Range(1, Limits.MaxItems)]
    [Description("Most places of each kind to return: those that set the field, those that leave it without a value, and those that use it without a check.")]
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

    [Range(1, Limits.MaxItems)]
    [Description("Most roots to return, each with its shortest chain.")]
    public int MaxItems { get; init; } = RootPathOptions.DefaultMaxPaths;

    [Range(1, Limits.MaxSteps)]
    [Description("Most steps of each chain to return, a third nearest the root and the rest nearest the object.")]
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

    [Range(1, Limits.MaxItems)]
    [Description("Most referrers to return.")]
    public int MaxItems { get; init; } = ReferrerOptions.DefaultTop;

    [Description("nextCursor of the previous page of referrers, to get the next one.")]
    public string? Cursor { get; init; }
}

/// <summary>Arguments of <c>get_memory</c>.</summary>
internal sealed record GetMemoryArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("Whether to walk the managed heap to measure the free space between objects. The walk takes seconds on a large heap; false skips it and leaves free space unknown.")]
    public bool FreeSpace { get; init; } = true;
}

/// <summary>Arguments of <c>get_retained</c>.</summary>
internal sealed record GetRetainedArguments
{
    [Description("Handle returned by open_dump.")]
    public required string Handle { get; init; }

    [Description("owners, the default, lists who keeps memory alive: a root and the chain of types below it; roots lists the roots themselves.")]
    public RetainedList List { get; init; } = RetainedList.Owners;

    [Range(0, double.PositiveInfinity)]
    [Description("Only owners or roots that retain at least this many bytes.")]
    public long MinBytes { get; init; } = RetainedOptions.DefaultMinBytes;

    [Range(1, Limits.MaxItems)]
    [Description("Most owners or roots to return.")]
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

    [Length(1, Limits.MaxCuts)]
    [Description("References to remove together: owner:<signature>, root:<name> or field:<Type>.<field>, as get_retained names them; for a field, a step's field with the type of the step before it.")]
    public required IReadOnlyList<string> Cuts { get; init; }

    [Range(0, double.PositiveInfinity)]
    [Description("Only freed types, and owners after the cut, of at least this many bytes.")]
    public long MinBytes { get; init; } = RetainedOptions.DefaultMinBytes;

    [Range(1, Limits.MaxItems)]
    [Description("Most freed types, and most owners after the cut, to return.")]
    public int MaxItems { get; init; } = Limits.DefaultItems;
}

/// <summary>Arguments of <c>diff_dumps</c>.</summary>
internal sealed record DiffDumpsArguments
{
    [Length(2, Limits.MaxDiffDumps)]
    [Description("Handles returned by open_dump for the dumps of one process, in the order they were written; each must still be open.")]
    public required IReadOnlyList<string> Handles { get; init; }

    [Description("types, the default, lists how the live objects of each type changed; owners lists how what keeps them alive changed.")]
    public DiffList List { get; init; } = DiffList.Types;

    [Description("Whether to compare owners, what keeps the objects alive, as well as types. Measuring them takes a second pass over each heap.")]
    public bool Owners { get; init; } = true;

    [Range(0, double.PositiveInfinity)]
    [Description("Bytes a type or an owner must gain over the dumps, its share in every interval, to count as growing.")]
    public long MinBytes { get; init; } = DiffOptions.DefaultMinBytes;

    [Range(0, double.PositiveInfinity)]
    [Description("Objects a type or an owner must gain over the dumps, its share in every interval, to count as growing.")]
    public long MinCount { get; init; } = DiffOptions.DefaultMinCount;

    [Range(1, Limits.MaxItems)]
    [Description("Most types or owners to return, growing ones first.")]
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

    /// <summary>Fields <c>list_fields</c> returns by default: most types have fewer, so one call lists them all.</summary>
    public const int DefaultFields = 100;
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

    /// <summary>Seconds each rerun of <c>reproduce_exception</c> may take by default, and at most; a frame runs up to 32 of them.</summary>
    public const int DefaultRerunSeconds = 20;

    /// <inheritdoc cref="DefaultRerunSeconds"/>
    public const int MaxRerunSeconds = 300;
}
