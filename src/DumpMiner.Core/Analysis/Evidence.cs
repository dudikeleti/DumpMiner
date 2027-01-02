// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Serialization;
using DumpMiner.Serialization;

namespace DumpMiner.Analysis;

/// <summary>
/// Data from the dump that supports a finding, in a form a viewer can render. New kinds may be added; a consumer
/// that does not know a kind should show its title.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(ThreadGroupEvidence), "thread-group")]
[JsonDerivedType(typeof(ExceptionEvidence), "exception")]
[JsonDerivedType(typeof(LockTableEvidence), "lock-table")]
[JsonDerivedType(typeof(ObjectPathEvidence), "object-path")]
[JsonDerivedType(typeof(CounterEvidence), "counter")]
[JsonDerivedType(typeof(GcStateEvidence), "gc-state")]
[JsonDerivedType(typeof(CrashEvidence), "crash")]
[JsonDerivedType(typeof(ActivityEvidence), "activity")]
[JsonDerivedType(typeof(AsyncCallsEvidence), "async-calls")]
[JsonDerivedType(typeof(FatalErrorEvidence), "fatal-error")]
[JsonDerivedType(typeof(ILCheckEvidence), "il-check")]
[JsonDerivedType(typeof(ValueComparisonEvidence), "value-comparison")]
[JsonDerivedType(typeof(MemberUsageEvidence), "member-usage")]
public abstract record Evidence
{
    /// <summary>One line that describes the evidence, such as "2 threads blocked in Monitor.Enter".</summary>
    [JsonPropertyOrder(-1)]
    public required string Title { get; init; }
}

/// <summary>
/// Evidence of a kind added by a later version, read with <see cref="DumpMiner.Serialization.TolerantJson"/>. Only its
/// kind and title are kept; it is never written.
/// </summary>
public sealed record UnknownEvidence : Evidence
{
    /// <summary>The kind as the document spells it.</summary>
    public required string Kind { get; init; }
}

/// <summary>Threads whose stacks are identical, with that stack. A single thread's stack is a group of one.</summary>
public sealed record ThreadGroupEvidence : Evidence
{
    /// <summary>
    /// Hash of the stack's frame names, without addresses, so the same stack has the same signature in another
    /// dump of the same code.
    /// </summary>
    public required string StackSignature { get; init; }

    /// <summary>The threads in the group.</summary>
    public required IReadOnlyList<ThreadRef> Threads { get; init; }

    /// <summary>The shared stack, innermost frame first; at most the innermost 256 frames.</summary>
    public required IReadOnlyList<Frame> Frames { get; init; }

    /// <summary>Depth of the whole stack; larger than the number of frames when only the innermost ones are kept.</summary>
    public required int FrameCount { get; init; }

    /// <summary>
    /// True when reading stopped at 4096 frames, as in runaway recursion or a corrupt stack: the stack is deeper
    /// than <see cref="FrameCount"/>, and <see cref="StackSignature"/> covers only the frames read.
    /// </summary>
    public required bool FrameCountIsLowerBound { get; init; }
}

/// <summary>A managed exception and the thread it was thrown on.</summary>
public sealed record ExceptionEvidence : Evidence
{
    /// <summary>The thread the exception was thrown on; null when it is not known.</summary>
    public ThreadRef? Thread { get; init; }

    /// <summary>The exception.</summary>
    public required ExceptionDetail Exception { get; init; }

    /// <summary>
    /// The catch clause whose handler the thread runs for the exception, which shows it caught; null when the dump does
    /// not show the thread in such a handler.
    /// </summary>
    public CaughtBy? CaughtBy { get; init; }

    /// <summary>
    /// The finally block that the thread runs for the exception, before the catch block that takes it; null when the dump
    /// does not show the thread in one.
    /// </summary>
    public FinallyRun? RunsFinally { get; init; }

    /// <summary>
    /// The file with the code that would show whether the thread runs a catch block or a finally block for the exception,
    /// when neither the dump nor this machine has it; null when it was read, or when no frame stands where it would matter.
    /// </summary>
    internal string? HandlerFile { get; init; }
}

/// <summary>
/// The finally block, or the end of a <c>using</c> statement, that a thread runs for an exception: the exception passed
/// through the block's try block, and the runtime has already found the catch block that takes it, which runs next. Offsets
/// are IL offsets in <see cref="Method"/>.
/// </summary>
public sealed record FinallyRun
{
    /// <summary>The method that holds the finally block.</summary>
    public required string Method { get; init; }

    /// <summary>The runtime's descriptor of <see cref="Method"/>, in hex, which SOS's dumpil and ehinfo take.</summary>
    public required string MethodDesc { get; init; }

    /// <summary>The method whose catch block takes the exception, where the exception's stack trace ends.</summary>
    public required string CatchMethod { get; init; }

    /// <summary>Where the exception passed through the method, inside the try block, as <see cref="CaughtBy.PassedAt"/> says.</summary>
    public required int PassedAt { get; init; }

    /// <summary>Where the try block starts.</summary>
    public required int TryOffset { get; init; }

    /// <summary>The try block's length in bytes.</summary>
    public required int TryLength { get; init; }

    /// <summary>Where the finally block starts.</summary>
    public required int HandlerOffset { get; init; }

    /// <summary>The finally block's length in bytes.</summary>
    public required int HandlerLength { get; init; }

    /// <summary>The offset the thread runs, inside the finally block, as <see cref="CaughtBy.RunsAt"/> says.</summary>
    public required int RunsAt { get; init; }

    /// <summary>The source line the thread runs in the finally block; null when it is not known, and <see cref="SourceNote"/> says why.</summary>
    public required SourceLocation? Source { get; init; }

    /// <summary>Why <see cref="Source"/> is null; null when it is not.</summary>
    public required SourceNote? SourceNote { get; init; }
}

/// <summary>
/// The catch clause that caught an exception: the exception passed through the clause's try block, and the thread runs
/// the clause's handler. Offsets are IL offsets in <see cref="Method"/>.
/// </summary>
public sealed record CaughtBy
{
    /// <summary>The method that holds the clause.</summary>
    public required string Method { get; init; }

    /// <summary>The runtime's descriptor of <see cref="Method"/>, in hex, which SOS's dumpil and ehinfo take.</summary>
    public required string MethodDesc { get; init; }

    /// <summary>
    /// The full name of the type the clause catches: the exception's type or a base type of it. For a clause with a filter,
    /// the type that the filter checks first, and <c>System.Object</c> when it checks none.
    /// </summary>
    public required string CatchType { get; init; }

    /// <summary>
    /// Where the clause's filter starts, which C# writes as <c>when</c> and which accepted the exception; null for a clause
    /// without one.
    /// </summary>
    public required int? FilterOffset { get; init; }

    /// <summary>
    /// Where the exception passed through the method, inside the try block: the offset that the method's IL-to-native map
    /// gives the call it came out of. The map marks where each statement starts, so this can be an instruction before the
    /// call.
    /// </summary>
    public required int PassedAt { get; init; }

    /// <summary>Where the try block starts.</summary>
    public required int TryOffset { get; init; }

    /// <summary>The try block's length in bytes.</summary>
    public required int TryLength { get; init; }

    /// <summary>Where the handler starts.</summary>
    public required int HandlerOffset { get; init; }

    /// <summary>The handler's length in bytes.</summary>
    public required int HandlerLength { get; init; }

    /// <summary>
    /// The offset the thread runs, inside the handler: like <see cref="PassedAt"/>, where the IL-to-native map starts the
    /// statement the thread runs, which can be an instruction before it.
    /// </summary>
    public required int RunsAt { get; init; }

    /// <summary>The source line the thread runs, from the module's PDB; null when not known, and <see cref="SourceNote"/> says why.</summary>
    public required SourceLocation? Source { get; init; }

    /// <summary>Why <see cref="Source"/> is not known.</summary>
    public required SourceNote? SourceNote { get; init; }
}

/// <summary>A managed exception object.</summary>
public sealed record ExceptionDetail
{
    /// <summary>Address of the exception object.</summary>
    public required string Address { get; init; }

    /// <summary>Full name of the exception type.</summary>
    public required string Type { get; init; }

    /// <summary>The exception message; null when the dump does not contain it.</summary>
    public string? Message { get; init; }

    /// <summary>The exception's HRESULT.</summary>
    public required int HResult { get; init; }

    /// <summary>The stack the exception was thrown through, innermost frame first; at most the innermost 256 frames.</summary>
    public required IReadOnlyList<Frame> Frames { get; init; }

    /// <summary>Depth of the whole stack; larger than the number of frames when only the innermost ones are kept.</summary>
    public required int FrameCount { get; init; }

    /// <summary>True when reading stopped at 4096 frames: the stack is deeper than <see cref="FrameCount"/>.</summary>
    public required bool FrameCountIsLowerBound { get; init; }

    /// <summary>
    /// The value that was null or zero where the exception was thrown, and where it came from; null when the exception is
    /// not about one, or the dump does not show which it was.
    /// </summary>
    public FaultingValue? FaultingValue { get; init; }

    /// <summary>
    /// The part of its stack that it has as text, which comes before <see cref="Frames"/>; null when there is none. .NET 11
    /// keeps all of the stack of a static constructor's exception there, since it throws that one again each time the type
    /// is used.
    /// </summary>
    public KeptStackText? KeptStack { get; init; }

    /// <summary>The inner exception; null when there is none. A chain is cut after 8 inner exceptions.</summary>
    public ExceptionDetail? InnerException { get; init; }

    /// <summary>
    /// How many exceptions an <c>AggregateException</c> holds when it is more than one; <see cref="InnerException"/> is the
    /// first of them. Null otherwise.
    /// </summary>
    public int? InnerExceptionCount { get; init; }

    /// <summary>This exception and those inside it, the innermost last.</summary>
    internal IEnumerable<ExceptionDetail> Chain()
    {
        for (ExceptionDetail? exception = this; exception is not null; exception = exception.InnerException)
        {
            yield return exception;
        }
    }
}

/// <summary>A stack that .NET kept as text in the exception object, when the exception was thrown again or came from another process.</summary>
public sealed record KeptStackText
{
    /// <summary>Its lines, as <c>Exception.StackTrace</c> has them, innermost frame first; at most the innermost 256.</summary>
    public required IReadOnlyList<string> Lines { get; init; }

    /// <summary>The number of lines of the whole text.</summary>
    public required int LineCount { get; init; }

    /// <summary>True when the text was too long to be read whole: it has more lines than <see cref="LineCount"/>.</summary>
    public required bool LineCountIsLowerBound { get; init; }

    /// <summary>
    /// The method that threw, as the text names it: the innermost one outside the .NET core library, or the innermost one
    /// when all are in it. Null when no line names a method.
    /// </summary>
    public required string? ThrownIn { get; init; }
}

/// <summary>Locks, who owns them and who waits for them.</summary>
public sealed record LockTableEvidence : Evidence
{
    /// <summary>The locks.</summary>
    public required IReadOnlyList<LockEntry> Locks { get; init; }
}

/// <summary>One lock in a lock table.</summary>
public sealed record LockEntry
{
    /// <summary>The object that is locked, or the lock object itself.</summary>
    public required ObjectRef LockObject { get; init; }

    /// <summary>How the lock is implemented.</summary>
    public required LockKind Kind { get; init; }

    /// <summary>The thread that holds the lock; null when it is free or the owner is unknown.</summary>
    public ThreadRef? Owner { get; init; }

    /// <summary>Threads waiting to acquire the lock.</summary>
    public required IReadOnlyList<ThreadRef> Waiters { get; init; }

    /// <summary>
    /// Where and how the runtime keeps the lock's state, as SOS's <c>syncblk</c> shows it; read by the lock report, null in
    /// an analysis report's evidence and when the dump does not say.
    /// </summary>
    public LockState? State { get; init; }
}

/// <summary>How a lock is implemented. New kinds may be added; treat an unknown kind as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<LockKind>))]
public enum LockKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>A monitor (<c>lock</c> statement) inflated to a sync block, as on .NET 10 and earlier.</summary>
    SyncBlock,

    /// <summary>
    /// A <c>System.Threading.Lock</c>, used directly or, from .NET 11, behind <c>Monitor</c> and the <c>lock</c>
    /// statement.
    /// </summary>
    ThreadingLock,
}

/// <summary>A chain of references from a GC root to an object, which shows why the object is alive.</summary>
public sealed record ObjectPathEvidence : Evidence
{
    /// <summary>The root the chain starts at.</summary>
    public required PathRoot Root { get; init; }

    /// <summary>The objects on the chain, from the root to the target.</summary>
    public required IReadOnlyList<PathStep> Steps { get; init; }

    /// <summary>
    /// Hash of the root and of the types and fields on the chain, without addresses. It is the same for the same
    /// ownership in another dump, which makes it the key for comparing dumps.
    /// </summary>
    public required string Signature { get; init; }
}

/// <summary>A GC root.</summary>
public sealed record PathRoot
{
    /// <summary>What kind of root it is.</summary>
    public required RootKind Kind { get; init; }

    /// <summary>The root in words, such as a static field name or "local in thread 4".</summary>
    public required string Name { get; init; }
}

/// <summary>Kinds of GC root. New kinds may be added; treat an unknown kind as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<RootKind>))]
public enum RootKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>A local variable or argument on a thread's stack.</summary>
    Stack,

    /// <summary>A static field.</summary>
    StaticField,

    /// <summary>A GC handle, such as a strong or pinned handle.</summary>
    Handle,

    /// <summary>The finalization queue.</summary>
    FinalizerQueue,

    /// <summary>Any other root.</summary>
    Other,

    /// <summary>
    /// More than one root, none of which alone keeps the object alive. Only the root of an owner, in a retained, what-if
    /// or diff report, is of this kind.
    /// </summary>
    Multiple,

    /// <summary>A <c>[ThreadStatic]</c> field, which holds one value per thread; the name does not say which thread.</summary>
    ThreadStatic,
}

/// <summary>One object on a reference chain.</summary>
public sealed record PathStep
{
    /// <summary>The object's address.</summary>
    public required string Address { get; init; }

    /// <summary>Full name of the object's type.</summary>
    public required string Type { get; init; }

    /// <summary>The field of the previous object (or of the root) that references this object; null when not known.</summary>
    public string? Field { get; init; }
}

/// <summary>A single measured value, such as the length of the finalization queue.</summary>
public sealed record CounterEvidence : Evidence
{
    /// <summary>Machine-readable name of the counter, in kebab case.</summary>
    public required string Name { get; init; }

    /// <summary>The value.</summary>
    public required double Value { get; init; }

    /// <summary>The unit of <see cref="Value"/>.</summary>
    public required CounterUnit Unit { get; init; }

    /// <summary>
    /// The title with each size it states to the byte, as SOS prints sizes, for a viewer that shows sizes so; null when
    /// the title states no size.
    /// </summary>
    public string? ExactTitle { get; init; }

    /// <summary>
    /// The objects the counter counts, the first 20 by address; null when it counts no objects or the
    /// rule keeps none.
    /// </summary>
    public IReadOnlyList<ObjectRef>? Objects { get; init; }

    /// <summary>The most objects a counter lists.</summary>
    public const int MaxObjects = 20;

    /// <summary>The <see cref="Name"/> of the exceptions whose search for what was null or zero ended with an error in DumpMiner itself.</summary>
    public const string FailedSearches = "failed-searches";

    /// <summary>
    /// The allocations of native memory the counter counts, the first 20 by address; null when it counts no
    /// allocations.
    /// </summary>
    public IReadOnlyList<NativeAllocationRef>? Allocations { get; init; }

    /// <summary>The most allocations a counter lists.</summary>
    public const int MaxAllocations = 20;
}

/// <summary>An allocation of native memory, as the allocator that made it laid it out.</summary>
public sealed record NativeAllocationRef
{
    /// <summary>Where the allocation starts, with the allocator's header for it, such as glibc's chunk header.</summary>
    public required string Start { get; init; }

    /// <summary>
    /// The address the allocator handed out to the program, past its header: what the program got from <c>malloc</c> or
    /// <c>HeapAlloc</c> and frees it with. The same as <see cref="Start"/> for address space with no header.
    /// </summary>
    public required string Address { get; init; }

    /// <summary>The bytes the allocation spans from <see cref="Start"/>, as the allocator mapped or committed them.</summary>
    public required long SizeBytes { get; init; }
}

/// <summary>Units of a counter.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<CounterUnit>))]
public enum CounterUnit
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>A number of items.</summary>
    Count,

    /// <summary>Bytes.</summary>
    Bytes,

    /// <summary>Milliseconds.</summary>
    Milliseconds,

    /// <summary>A percentage from 0 to 100.</summary>
    Percent,
}

/// <summary>The state of the garbage-collected heap.</summary>
public sealed record GcStateEvidence : Evidence
{
    /// <summary>Whether the process used server GC.</summary>
    public required bool IsServerGC { get; init; }

    /// <summary>Number of GC heaps: one for workstation GC, usually one per core for server GC.</summary>
    public required int HeapCount { get; init; }

    /// <summary>Size of each generation, summed over all heaps.</summary>
    public required IReadOnlyList<GenerationSize> Generations { get; init; }
}

/// <summary>The size of one generation of the GC heap.</summary>
public sealed record GenerationSize
{
    /// <summary>The generation.</summary>
    public required GcGeneration Generation { get; init; }

    /// <summary>Bytes occupied by objects in the generation.</summary>
    public required long SizeBytes { get; init; }
}

/// <summary>Generations and special heaps of the GC.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<GcGeneration>))]
public enum GcGeneration
{
    /// <summary>Generation 0.</summary>
    Gen0,

    /// <summary>Generation 1.</summary>
    Gen1,

    /// <summary>Generation 2.</summary>
    Gen2,

    /// <summary>The large object heap.</summary>
    [JsonStringEnumMemberName("loh")]
    LargeObjectHeap,

    /// <summary>The pinned object heap.</summary>
    [JsonStringEnumMemberName("poh")]
    PinnedObjectHeap,

    /// <summary>Frozen segments, such as string literals that are never collected.</summary>
    Frozen,
}

/// <summary>The crash the dump was written for, from the dump file's crash record or the runtime's own exception state.</summary>
public sealed record CrashEvidence : Evidence
{
    /// <summary>OS ID of the thread the dump was written for.</summary>
    public required uint OSThreadId { get; init; }

    /// <summary>The signal that ended the process, from an ELF core; null for a minidump.</summary>
    public int? Signal { get; init; }

    /// <summary>
    /// The exception code in hex, such as "0xe0434352": from the minidump's exception record, or else from the
    /// runtime's record of the thread's exception; null when neither has one.
    /// </summary>
    public string? ExceptionCode { get; init; }

    /// <summary>
    /// Whether the runtime marked the thread's exception unhandled, which it does when dispatch finds no handler;
    /// null when the runtime does not publish the mark (before .NET 11), or the dump does not show the thread dispatching
    /// an exception.
    /// </summary>
    public bool? Unhandled { get; init; }

    /// <summary>
    /// For a signal, why the kernel raised it (si_code), from an ELF core: above 0 for a fault, such as 1
    /// (<c>SEGV_MAPERR</c>: no memory is mapped at the address) or 2 (<c>SEGV_ACCERR</c>: the memory may not be accessed
    /// that way); 0 or below when a process sent the signal, as <c>abort</c> does. Null for a minidump, or when the core
    /// does not record it.
    /// </summary>
    public int? SignalCode { get; init; }

    /// <summary>
    /// The address of the memory that the faulting instruction accessed, in hex: from an ELF core, for a
    /// <c>SIGSEGV</c> or <c>SIGBUS</c> that the kernel raised; from a minidump, for an access violation or an in-page
    /// error. Null when the record does not give one.
    /// </summary>
    public string? FaultAddress { get; init; }

    /// <summary>
    /// How the faulting instruction accessed <c>faultAddress</c>: a Windows access violation or in-page error records it,
    /// and so does the page fault error code that a Linux signal frame saves; null otherwise.
    /// </summary>
    public FaultAccess? FaultAccess { get; init; }

    /// <summary>
    /// The address of the instruction that raised the exception or the signal, in hex: a minidump's exception address,
    /// or for a <c>SIGILL</c> or <c>SIGFPE</c> that the kernel raised, the instruction an ELF core records. Null when the
    /// record does not give one, as for a <c>SIGSEGV</c>.
    /// </summary>
    public string? InstructionAddress { get; init; }

    /// <summary>
    /// Where the record of a crash in native code was read: the dump file's own crash record, or the record the
    /// operating system saved on the thread's stack when it dispatched the exception or the signal, which a dump without
    /// a crash record, as the .NET runtime writes on Windows, still holds. Null for the record of any other crash, and
    /// in reports of earlier versions.
    /// </summary>
    public CrashRecordSource? RecordedIn { get; init; }
}

/// <summary>Where a crash record was read. New values may be added.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<CrashRecordSource>))]
public enum CrashRecordSource
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The dump file's crash record: a minidump's exception stream, or an ELF core's signal notes.</summary>
    DumpFile,

    /// <summary>The exception record or signal information the operating system saved on the thread's stack when it interrupted it.</summary>
    ThreadStack,
}

/// <summary>How a faulting instruction accessed memory, as a Windows access violation records it. New values may be added.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<FaultAccess>))]
public enum FaultAccess
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>It read the memory.</summary>
    Read,

    /// <summary>It wrote the memory.</summary>
    Write,

    /// <summary>It ran code there, which the memory does not allow (data execution prevention).</summary>
    Execute,
}

/// <summary>An instruction in native code, named as a native debugger names it.</summary>
public sealed record NativeCodeLocation
{
    /// <summary>The instruction's address, in hex.</summary>
    public required string Address { get; init; }

    /// <summary>The file name of the module that holds it; null when no module does, as for code made while the process ran.</summary>
    public string? Module { get; init; }

    /// <summary>
    /// The function that holds it, from the module's symbol table, debug file, PDB or exports; null when none of them
    /// names a function that holds the instruction, or no file of the module was read.
    /// </summary>
    public string? Function { get; init; }

    /// <summary>Where <c>function</c>'s name comes from, as a stack frame's <c>symbolFrom</c> says it; null when <c>function</c> is, and in reports of an earlier version.</summary>
    public NativeSymbolSource? SymbolFrom { get; init; }

    /// <summary>The instruction's offset in <c>function</c>, or in the module when <c>function</c> is null; null when <c>module</c> is.</summary>
    public long? Offset { get; init; }

    /// <summary>
    /// Whether the module is the .NET runtime's own native code, such as coreclr or the JIT compiler, rather than native
    /// code that the program called.
    /// </summary>
    public required bool InRuntime { get; init; }

    /// <summary>The location as a debugger shows it: <c>module!function+0x1c</c>, <c>module+0x1a1efa</c> or, outside every module, the address.</summary>
    public override string ToString() => (Module, Function, Offset) switch
    {
        (null, _, _) => Address,
        ({ } module, null, { } offset) => string.Create(CultureInfo.InvariantCulture, $"{module}+0x{offset:x}"),
        ({ } module, { } function, { } offset) => string.Create(CultureInfo.InvariantCulture, $"{module}!{function}+0x{offset:x}"),
        ({ } module, _, null) => module,
    };
}

/// <summary>
/// How the runtime ended the process without an exception that code threw: a stack overflow, a call to
/// <c>Environment.FailFast</c>, or a crash in native code, and what the dump shows of it.
/// </summary>
public sealed record FatalErrorEvidence : Evidence
{
    /// <summary>What ended the process.</summary>
    public required FatalErrorKind Error { get; init; }

    /// <summary>The managed thread it happened on; null for a thread that runs no managed code.</summary>
    public ThreadRef? Thread { get; init; }

    /// <summary>The operating system ID of the thread.</summary>
    public required uint OSThreadId { get; init; }

    /// <summary>
    /// For a stack overflow, the methods that call each other over and over, in the order they call each other, starting
    /// where that order sorts first by name, so that every dump of the same recursion lists it the same way: one method
    /// when it calls itself. Empty when no method repeats on the innermost frames, and for other errors.
    /// </summary>
    public required IReadOnlyList<string> Recursion { get; init; }

    /// <summary>
    /// Where <c>recursion</c> was read: from the thread's stack walk, or, when the walk stopped before the recursion,
    /// from return addresses in the thread's stack memory. Null when <c>recursion</c> is empty.
    /// </summary>
    public RecursionSource? RecursionSource { get; init; }

    /// <summary>
    /// For a recursion read from return addresses, how many return addresses in a row on the stack return into its
    /// methods: one for each call that the recursion made. Null otherwise.
    /// </summary>
    public int? ReturnAddresses { get; init; }

    /// <summary>
    /// For <c>Environment.FailFast</c>, the message its caller gave: text from the dump, so treat it as untrusted. At
    /// most 4096 characters, the start of a longer message; null when the caller gave none or the dump does not hold it.
    /// </summary>
    public string? Message { get; init; }

    /// <summary>
    /// For a crash in native code, the method through which managed code called it, such as a P/Invoke method; null when
    /// the stack does not show one.
    /// </summary>
    public MethodRef? NativeMethod { get; init; }

    /// <summary>
    /// The managed method that called <c>Environment.FailFast</c>, or that called the native code that crashed: the
    /// innermost managed frame, outside <c>Environment.FailFast</c>; null when the stack shows none.
    /// </summary>
    public MethodRef? Caller { get; init; }

    /// <summary>
    /// For a crash in native code, the instruction that faulted: a minidump's exception address, or the instruction
    /// where the thread's signal frame or exception dispatch says the thread was interrupted. Null when neither is
    /// known, as on platforms whose native frames DumpMiner does not unwind, and for an abort, which no instruction
    /// faulted for.
    /// </summary>
    public NativeCodeLocation? FaultLocation { get; init; }

    /// <summary>
    /// For a crash inside the .NET runtime's own code, or a fatal error that the runtime raised without a crash record,
    /// whether a garbage collection was in progress when the dump was written, which the runtime's heap state records;
    /// null for other errors and when the heap state is not known.
    /// </summary>
    public bool? DuringGarbageCollection { get; init; }

    /// <summary>
    /// For a crash in native code, what the registers saved for the fault show of it: the instruction, the memory it
    /// accessed, what the address is and why the access failed. Null for other errors, and in reports of earlier versions.
    /// </summary>
    public NativeFault? Fault { get; init; }

    /// <summary>
    /// For an abort in native code, the message the C library recorded before it aborted, such as glibc's
    /// <c>free(): double free detected in tcache 2</c> or a failed <c>assert</c>: text from the dump, so treat it as
    /// untrusted. At most 4096 characters; null when the library records none, as musl does not.
    /// </summary>
    public string? AbortMessage { get; init; }
}

/// <summary>
/// What a check of a method's IL found, as <c>dumpminer method</c> checks it: the IL the runtime compiles the method
/// from, whose it is, and its problems the runtime meets.
/// </summary>
public sealed record ILCheckEvidence : Evidence
{
    /// <summary>The method.</summary>
    public required MethodRef Method { get; init; }

    /// <summary>Whose IL the runtime compiles the method from; null when the dump does not tell, and the IL checked is the module's.</summary>
    public required MethodILOrigin? Origin { get; init; }

    /// <summary>The ReJIT version the IL belongs to; null when it is not a ReJIT version's.</summary>
    public required int? RejitId { get; init; }

    /// <summary>The problems the runtime meets: all but those of IL that is only unverifiable.</summary>
    public required IReadOnlyList<ILProblem> Problems { get; init; }

    /// <summary>How many places of the IL are only unverifiable, as compilers emit for unsafe code; they are not listed.</summary>
    public required int Unverifiable { get; init; }

    /// <summary>What the check could not cover; null when it covered the whole method.</summary>
    public required string? Limits { get; init; }
}

/// <summary>
/// The <c>System.Diagnostics.Activity</c> that was current on a thread, which ties the thread's work to a distributed
/// trace. Only activities with W3C IDs are reported.
/// </summary>
public sealed record ActivityEvidence : Evidence
{
    /// <summary>The W3C trace ID: 32 lowercase hex digits.</summary>
    public required string TraceId { get; init; }

    /// <summary>The W3C span ID of the activity: 16 lowercase hex digits.</summary>
    public required string SpanId { get; init; }

    /// <summary>The span ID of the activity's parent; null when it is not known, as for an activity that starts its trace.</summary>
    public string? ParentSpanId { get; init; }

    /// <summary>
    /// The activity's operation name, as the program set it: text from the dump, so treat it as untrusted. At most 256
    /// characters, the start of a longer name; null when it cannot be read.
    /// </summary>
    public string? OperationName { get; init; }

    /// <summary>When the activity started, in UTC; null when it is not known.</summary>
    public DateTimeOffset? StartTime { get; init; }

    /// <summary>The thread the activity was current on.</summary>
    public required ThreadRef Thread { get; init; }
}

/// <summary>Calls of an async method that wait for a task, each named by the object that holds it and the task it awaits.</summary>
public sealed record AsyncCallsEvidence : Evidence
{
    /// <summary>The most calls listed; <see cref="Count"/> counts them all.</summary>
    public const int MaxCalls = 100;

    /// <summary><c>Namespace.Type.Method</c> of the async method, the same name frames use.</summary>
    public required string Method { get; init; }

    /// <summary>How many calls wait, which can be more than the calls listed.</summary>
    public required int Count { get; init; }

    /// <summary>The calls by address, at most the first 100.</summary>
    public required IReadOnlyList<AsyncCall> Calls { get; init; }
}

/// <summary>One call of an async method that waits for a task.</summary>
public sealed record AsyncCall
{
    /// <summary>
    /// The object that holds the call: the runtime's box of its state machine, the state machine itself, or, for a call
    /// that runtime async runs, the object that keeps the locals of its suspended method.
    /// </summary>
    public required ObjectRef Call { get; init; }

    /// <summary>The task the call awaits, or the source of the <c>ValueTask</c> it awaits.</summary>
    public required ObjectRef Awaits { get; init; }

    /// <summary>
    /// The await the call waits at, with its source line; null when its state cannot be read.
    /// </summary>
    public required AwaitPoint? WaitsAt { get; init; }
}

/// <summary>A reference to a managed thread.</summary>
public sealed record ThreadRef
{
    /// <summary>The managed thread ID (<c>Environment.CurrentManagedThreadId</c>).</summary>
    public required int ManagedThreadId { get; init; }

    /// <summary>The operating system thread ID; 0 when the thread has none.</summary>
    public required uint OSThreadId { get; init; }
}

/// <summary>A reference to a heap object.</summary>
public sealed record ObjectRef
{
    /// <summary>The object's address.</summary>
    public required string Address { get; init; }

    /// <summary>Full name of the object's type.</summary>
    public required string Type { get; init; }
}

/// <summary>One frame of a stack.</summary>
public sealed record Frame
{
    /// <summary>What kind of frame it is.</summary>
    public required FrameKind Kind { get; init; }

    /// <summary><c>Namespace.Type.Method</c> for a managed frame; the runtime's name for a runtime frame.</summary>
    public required string Name { get; init; }

    /// <summary>File name of the module that contains the method; null for runtime frames.</summary>
    public string? Module { get; init; }

    /// <summary>Address of the next instruction to run in the frame.</summary>
    public required string InstructionPointer { get; init; }

    /// <summary>Whether the compiler made the class of a method that the dump gives no name; the name of any other method tells.</summary>
    internal bool IsMadeByCompiler { get; init; }
}

/// <summary>A reference to a managed method, enough to find it again in the same dump or in another dump of the same build.</summary>
public sealed record MethodRef
{
    /// <summary><c>Namespace.Type.Method</c>, the same name frames use.</summary>
    public required string Name { get; init; }

    /// <summary>The method's signature with parameter types; null when the runtime cannot name it.</summary>
    public string? Signature { get; init; }

    /// <summary>File name of the module that defines the method; null when it is not known.</summary>
    public string? Module { get; init; }

    /// <summary>The method's metadata token in its module (<c>0x06xxxxxx</c>), stable across dumps of the same build; null when it is not known.</summary>
    public string? MetadataToken { get; init; }

    /// <summary>Address of the runtime's method descriptor, unique to this dump; null when it is not known.</summary>
    public string? MethodDesc { get; init; }
}

/// <summary>Kinds of stack frame.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<FrameKind>))]
public enum FrameKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>A managed method.</summary>
    Managed,

    /// <summary>A transition frame of the runtime, such as a call into native code.</summary>
    Runtime,

    /// <summary>A native frame: a function of a native module, such as the runtime's or the C library's, or of the program's own native code.</summary>
    Native,
}
