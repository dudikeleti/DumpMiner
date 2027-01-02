// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;

namespace DumpMiner.Analysis;

/// <summary>
/// Why one object of a dump's managed heap is alive: each root that reaches it, with a shortest chain of references
/// from the root to it, as <c>dumpminer roots --json</c> writes it.
/// </summary>
public sealed record RootPathReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the roots were searched and every runtime in the dump was opened; partial when they were searched
    /// but another runtime could not be opened, or a damaged dump lost part of the heap, so roots can be missing; failed when a
    /// heap walk cannot see the dump's heap. <see cref="ReasonCode"/> says why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the roots were not searched, or <c>dump-damaged</c> when a damaged dump lost part of the heap they lead to; null when all were.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The object; null when the roots were not searched.</summary>
    public required HeapObject? Target { get; init; }

    /// <summary>
    /// Whether a root reaches the object. One that none reaches is garbage: a collection of its generation reclaims it,
    /// after running its finalizer if it has one, unless it is in a frozen segment, which is never collected. Null when
    /// the roots were not searched, and when none reaches it in what is left of a damaged dump.
    /// </summary>
    public required bool? Live { get; init; }

    /// <summary>
    /// Number of threads whose stacks could not be read: an object only their locals hold reads as not live. Null when
    /// the roots were not searched.
    /// </summary>
    public required int? UnscannedThreadStacks { get; init; }

    /// <summary>The roots that reach the object, nearest first; null when the roots were not searched.</summary>
    public required RootPaths? Roots { get; init; }
}

/// <summary>The roots that reach an object.</summary>
/// <param name="Total">
/// Number of roots that reach it. A thread's stack and the finalization queue count as one root each: the stack slots and
/// registers of a thread that reach it are in its path's <c>stackSlots</c>, as SOS's <c>gcroot</c> lists each of them.
/// </param>
/// <param name="Skip">Number of roots before the first of <see cref="Items"/>; at most <see cref="Total"/>.</param>
/// <param name="Truncated">Whether roots follow the last of <see cref="Items"/>.</param>
/// <param name="Items">
/// For each root listed, a shortest chain from it to the object: shortest first, then by root kind and name.
/// </param>
public sealed record RootPaths(int Total, int Skip, bool Truncated, IReadOnlyList<RootPath> Items);

/// <summary>A shortest chain of references from a root to an object.</summary>
public sealed record RootPath
{
    /// <summary>The root.</summary>
    public required PathRoot Root { get; init; }

    /// <summary>Number of objects on the chain, from the one the root references to the object itself.</summary>
    public required int Length { get; init; }

    /// <summary>
    /// The objects on the chain, each with the field of the one before that references it, as object-path evidence
    /// lists them. A chain longer than the steps asked for lists those nearest the root, then those nearest the object.
    /// </summary>
    public required IReadOnlyList<PathStep> Steps { get; init; }

    /// <summary>
    /// When steps were left out, how many of <see cref="Steps"/> come before them; null when every step is listed.
    /// </summary>
    public required int? OmittedAfter { get; init; }

    /// <summary>
    /// The chain's owner signature, computed from all of its steps as for object-path evidence: a finding's path from
    /// the same root through the same types has the same signature, in this dump and in another.
    /// </summary>
    public required string Signature { get; init; }

    /// <summary>The thread whose stack the root is; null for other roots.</summary>
    public required ThreadRef? Thread { get; init; }

    /// <summary>
    /// For a thread's stack, each reference that a frame holds in a stack slot or a register, as the garbage collector
    /// reports it, to an object from which the object can be reached, innermost frame first, as SOS's <c>gcroot</c> lists
    /// them; the chain in <see cref="Steps"/> starts at the nearest. Empty when no frame reports one: the scan of the stack
    /// found the reference in a word no frame reports, such as a value a frame no longer uses, and a garbage collection
    /// can free the object, unless a frame of <see cref="UnreportedFrames"/> holds it. Null for other roots, and when the
    /// frames' references were not read, as <see cref="StackSlotsNote"/> says. On a stack the runtime's walk stopped at
    /// 4096 frames, as one that overflowed, only the slots of the frames read.
    /// </summary>
    public required IReadOnlyList<StackRootSlot>? StackSlots { get; init; }

    /// <summary>Why <see cref="StackSlots"/> is null for a thread's stack; null otherwise.</summary>
    public required StackRootsNote? StackSlotsNote { get; init; }

    /// <summary>
    /// For a thread's stack, the frames the runtime reports nothing of, as neither the dump nor the module's file holds
    /// the GC information of their code, numbered as a stack report numbers them: any of them may hold a reference that
    /// reaches the object. Empty when the runtime reports every frame; null where <see cref="StackSlots"/> is.
    /// </summary>
    public required IReadOnlyList<int>? UnreportedFrames { get; init; }
}

/// <summary>A reference to an object that a frame of a thread's stack holds, and how far the object it searched for is from it.</summary>
public sealed record StackRootSlot
{
    /// <summary>Position of the frame on the thread's stack, from 0 for the innermost, as the thread's stack report numbers frames.</summary>
    public required int FrameIndex { get; init; }

    /// <summary>The frame's name, as stack reports name frames.</summary>
    public required string Frame { get; init; }

    /// <summary>The frame's method, with its signature and method descriptor; null for a runtime frame that stands for none.</summary>
    public required MethodRef? Method { get; init; }

    /// <summary>The frame's stack pointer.</summary>
    public required string StackPointer { get; init; }

    /// <summary>The frame's instruction pointer.</summary>
    public required string InstructionPointer { get; init; }

    /// <summary>The reference: its stack slot or register, the object it holds, and whether it points inside it or pins it.</summary>
    public required StackRoot Root { get; init; }

    /// <summary>Why the references the frame lists may not be exactly those it holds; null when they are.</summary>
    public required FrameRootsNote? RootsNote { get; init; }

    /// <summary>Number of objects on a shortest chain from the object the reference holds to the object searched for, both counted.</summary>
    public required int Length { get; init; }
}

/// <summary>How much of the roots of an object a <see cref="RootPathReport"/> lists.</summary>
public sealed record RootPathOptions
{
    /// <summary>Default <see cref="MaxPaths"/>.</summary>
    public const int DefaultMaxPaths = 10;

    /// <summary>Default <see cref="MaxSteps"/>.</summary>
    public const int DefaultMaxSteps = 30;

    /// <summary>Roots left out before those listed, the nearest.</summary>
    public int Skip { get; init; }

    /// <summary>Most roots listed, each with its chain; 0 for all.</summary>
    public int MaxPaths { get; init; } = DefaultMaxPaths;

    /// <summary>Most steps listed of each chain; 0 for all.</summary>
    public int MaxSteps { get; init; } = DefaultMaxSteps;

    internal static void Validate(RootPathOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Skip);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxPaths);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxSteps);
    }
}
