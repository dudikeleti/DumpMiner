// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Serialization;

namespace DumpMiner.Analysis;

/// <summary>How a native frame was found. New values may be added; treat an unknown one as "found some other way".</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<NativeFrameSource>))]
public enum NativeFrameSource
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The registers the dump saved for the thread: the frame the thread was stopped in.</summary>
    ThreadContext,

    /// <summary>
    /// The registers the runtime recorded where managed code was called from native code, or called into it, as its
    /// data access library reads them.
    /// </summary>
    RuntimeFrame,

    /// <summary>Unwound from the frame inside it with the unwind information of that frame's module.</summary>
    UnwindTable,

    /// <summary>
    /// Unwound from a frame that keeps nothing on the stack, so its return address is on top of the stack: a function
    /// whose module records no unwind information for it, which on x64 Windows marks a function that calls nothing,
    /// a precode of the runtime, the stub in no module that a call to a method goes through, or an address that holds no
    /// code, where a call through a bad function pointer went.
    /// </summary>
    LeafFunction,

    /// <summary>
    /// The registers the operating system saved when it interrupted the thread to run a signal handler or dispatch an
    /// exception: the frame stands at the instruction that was running, such as one that faulted, not after a call.
    /// </summary>
    InterruptedContext,
}

/// <summary>
/// Why frames past a frame were not found: no frame is guessed, so where unwinding cannot go on, the stack shown
/// ends there. New values may be added; treat an unknown one as "not found".
/// </summary>
[JsonConverter(typeof(KebabCaseEnumConverter<UnwindNote>))]
public enum UnwindNote
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>
    /// The frame's module is not in the dump, and no file of the same build was found on this machine, in the symbol
    /// cache or on a symbol server asked, so its unwind information could not be read. The dump's symbol notes say
    /// what was asked.
    /// </summary>
    ImageNotFound,

    /// <summary>The frame's module records no unwind information for the frame's function.</summary>
    NoUnwindInfo,

    /// <summary>The frame's module's unwind information for the frame's function could not be read, or is not valid.</summary>
    UnwindInfoUnreadable,

    /// <summary>
    /// The frame's instruction is in no module, as in code the runtime generated while the program ran, which records no
    /// unwind information outside the runtime.
    /// </summary>
    NotInModule,

    /// <summary>The dump lacks the stack memory the frame's caller's registers were saved in.</summary>
    StackUnreadable,

    /// <summary>Unwinding did not move up the stack: the stack is damaged, or the unwind information does not match the code.</summary>
    NotProgressing,

    /// <summary>
    /// Unwinding reached managed code where the runtime's walk of the thread lists no managed frame, so the frames past
    /// it are not shown.
    /// </summary>
    ManagedCodeNotListed,

    /// <summary>
    /// Unwinding went past a managed frame the runtime lists without reaching managed code, so it does not match the
    /// runtime's walk: the frames past it are not shown.
    /// </summary>
    PassedManagedFrame,

    /// <summary>
    /// A managed frame whose caller is native code: the runtime keeps no record of the caller's registers there, and
    /// DumpMiner unwinds managed code only where its module holds precompiled unwind information, so the native frames
    /// past it are not shown.
    /// </summary>
    NoCallerRegisters,

    /// <summary>
    /// The runtime's walk ended at a managed frame because the dump lacks memory that it needs to find the caller, so no
    /// frame past it is shown. A heap dump that .NET 10 writes on Windows lacks what the runtime keeps about some of the
    /// code compiled while the process ran, such as that of generic methods; one that .NET 8 writes there, about the code
    /// of a thread in cooperative mode.
    /// </summary>
    CallerMemoryMissing,

    /// <summary>The thread has more native frames than DumpMiner reads, as in runaway recursion.</summary>
    TooManyFrames,
}

/// <summary>Why a stack report has no native frames. New values may be added; treat an unknown one as "not read".</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<NativeFramesNote>))]
public enum NativeFramesNote
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>
    /// DumpMiner unwinds native frames of x64 Windows and x64 Linux dumps only; the report lists the frames the runtime
    /// knows.
    /// </summary>
    UnsupportedPlatform,
}

/// <summary>
/// Where the name of a native frame's function comes from. New values may be added; treat an unknown one as "named
/// some other way".
/// </summary>
[JsonConverter(typeof(KebabCaseEnumConverter<NativeSymbolSource>))]
public enum NativeSymbolSource
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The functions the module exports for other modules to call, which it keeps in memory.</summary>
    Exports,

    /// <summary>The full symbol table of the module's own file, which names its functions that are not exported too.</summary>
    SymbolTable,

    /// <summary>
    /// The separate debug file of the module's build, which keeps the symbol table that was stripped from the module's
    /// file: found by its GNU build ID or the name the module's file records, on this machine or in the symbol cache.
    /// </summary>
    DebugFile,

    /// <summary>
    /// The module's PDB, the file of debug information that its build wrote for it: the functions its compiler
    /// described, with their sizes, or in a PDB stripped of them, as symbol servers publish most, its public symbols.
    /// </summary>
    Pdb,
}
